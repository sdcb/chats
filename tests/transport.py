"""Isolated protocol and scheduling exercises. Requires websockets 15 and zstandard."""
import gzip, os, subprocess
from http.client import HTTPConnection
import json
from pathlib import Path
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from http.server import ThreadingHTTPServer
import zstandard
from websockets.sync.client import connect
from websockets.sync.server import serve
from smoke import Gateway, SECRET
from gateway import Mock

seen = []

def handle(ws):
    assert ws.request.headers['Authorization']=='Bearer '+SECRET
    for message in ws:
        frame=json.loads(message)
        seen.append(frame)
        if frame['type']=='response.cancel':
            ws.send('{"type":"response.cancelled","response":{"usage":{"input_tokens":2,"output_tokens":1}}}')
            continue
        assert frame.get('response',frame)['model']=='actual'
        ws.send('{"type":"response.output_text.delta","delta":"OK"}')
        if frame.get('pause'): continue
        ws.send('{"type":"response.completed","response":{"id":"r1","usage":{"input_tokens":10,"output_tokens":3}}}')

def verify(g,ws,http):
    who=g.change('users',name='tester',unlimited=True)['id']
    key=g.change('keys',userId=who,name='session',allowedModels=['Alpha'])['key']
    model=g.change('models',name='Alpha',inputPrice=1000000,outputPrice=2000000)['id']
    channels=[]
    for port,proto in [(ws.socket.getsockname()[1],'ws'),(http.server_port,'compact,responses')]:
        cid=g.change('channels',name=proto,baseUrl=f'http://127.0.0.1:{port}/v1',secret=SECRET,protocols=proto)['id']
        channels.append(cid)
        g.change('bindings',modelId=model,channelId=cid,upstream='actual')
    def monitor():return g.call('/api/monitor',g.admin)
    def policy(rpm):
        g.call('/api/pools',g.admin,dict(name='shared',models=[],channels=channels,mode='enforce',
               target=1,limit=1,reserve=0,perUser=1,maxQueue=3,waitSeconds=2,rpm=rpm),204,True)
    policy(0)
    uri=g.url.replace('http:','ws:')+'/v1/responses'
    with connect(uri,additional_headers={'Authorization':'Bearer '+key},proxy=None,close_timeout=2) as client:
        for frame in [dict(model='Alpha',input='hello'),dict(response=dict(model='Alpha',previous_response_id='r1'))]:
            client.send(json.dumps(dict(type='response.create',**frame)))
            assert json.loads(client.recv(5))['delta']=='OK'
            assert json.loads(client.recv(5))['type']=='response.completed'
            assert not monitor()['active']
        assert seen[1]['response']['previous_response_id']=='r1'
        assert [r['cost'] for r in g.overview()['logs']]==[16,16]
        client.send('{"type":"response.create","model":"Alpha","pause":true}')
        client.recv(5)
        with ThreadPoolExecutor() as workers:
            job=workers.submit(g.call,'/v1/responses/compact',key,dict(model='Alpha'))
            for _ in range(50):
                if monitor()['waiting']: break
                time.sleep(.02)
            assert monitor()['waiting']
            client.send('{"type":"response.cancel"}')
            assert json.loads(client.recv(5))['type']=='response.cancelled'
            assert job.result()['usage']['output_tokens']==3
        assert not monitor()['active'] and not monitor()['waiting']
    print('PASS WS continuation, per-turn billing, idle release, cross-channel queue, cancellation')
    payload=json.dumps(dict(model='Alpha',vendor='retained')).encode()
    for encoding,body in [('gzip',gzip.compress(payload)),('zstd',zstandard.ZstdCompressor().compress(payload))]:
        conn=HTTPConnection('127.0.0.1',g.port,timeout=6)
        conn.request('POST','/v1/responses/compact',body,{'Content-Encoding':encoding,'Authorization':'Bearer '+key,'Content-Type':'application/json'})
        res=conn.getresponse()
        assert res.status==200,(res.status,res.read())
        res.read()
        conn.close()
        assert http.seen[-1][2]['vendor']=='retained'
    def cli(*args):
        r=subprocess.run([str(g.exe),*args],env=dict(os.environ,CHATS_DATA=str(g.root/'data')),capture_output=True,text=True,timeout=12)
        assert SECRET not in r.stdout+r.stderr
        assert r.returncode==0,(r.stdout,r.stderr)
        return r.stdout
    result=g.call('/api/probe',g.admin,dict(channel=channels[1],suite='full'))
    assert len(result)==3 and all(a['status']==200 for a in result),result
    assert json.loads(cli('probe','channel',str(channels[0]),'--suite','full'))[0]['status']==200
    assert len(monitor()['probes'])==4
    assert json.loads(cli('stats'))['samples']>=1
    entry=json.loads(cli('logs'))[0]
    assert json.loads(cli('logs',entry['request']))==g.call('/api/attempts/'+entry['request'],g.admin)
    assert not g.call('/api/overview?model=Unknown',g.admin)['logs']
    backup=g.root/'backup'
    cli('db','snapshot',str(backup))
    assert sorted(x.name for x in backup.glob('*/*.db'))==['chats.db','gateway.db']
    limited=g.change('keys',userId=who,name='quota',budget=61)['key']
    g.call('/v1/responses',limited,dict(model='Alpha'))
    g.call('/v1/responses',limited,dict(model='Alpha'),402)
    print('PASS native protocol probes, CLI, snapshots, filtering and key budgets')
    policy(1)
    g.call('/v1/responses',key,dict(model='Alpha'))
    g.call('/v1/responses',key,dict(model='Alpha'),429)
    assert monitor()['decisions'][0]['scope']=='rpm:shared'
    print('PASS compressed requests, compact and per-user RPM')

with tempfile.TemporaryDirectory() as tmp, serve(handle,'127.0.0.1',0) as ws, ThreadingHTTPServer(('127.0.0.1',0),Mock) as http:
    http.seen=[]
    for srv in (ws,http):threading.Thread(target=srv.serve_forever,daemon=True).start()
    try:
        with Gateway(Path(sys.argv[1]).resolve(),Path(tmp),True).run() as g:verify(g,ws,http)
    finally:
        ws.shutdown()
        http.shutdown()
