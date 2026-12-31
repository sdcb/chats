"""Protocol, identity, reservations and recovery checks with loopback upstreams."""
import contextlib
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import threading
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from smoke import Gateway, SECRET


class Mock(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        request = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        self.server.seen.append((self.path, self.headers, request))
        if request['model'] == 'busy':
            self.send_response(503)
            self.end_headers()
            return
        if request.get('pause'):
            self.server.busy.set()
            self.server.release.wait(6)
        stream = request.get('stream')
        self.send_response(200)
        self.send_header('Content-Type','text/event-stream' if stream else 'application/json')
        self.end_headers()
        if request.get('missing'):
            self.wfile.write(b'{}')
        elif request.get('broken'):
            self.wfile.write(b'data: {"type":"error","error":{"message":"broken"}}\n\n')
        elif 'count_tokens'  in self.path:
            self.wfile.write(b'{"input_tokens":9}')
        elif 'messages' in self.path:
            self.wfile.write(b'data: {"type":"message_start","message":{"usage":{"input_tokens":5,"cache_read_input_tokens":50,"cache_creation_input_tokens":2,"output_tokens":1}}}\n\ndata: {"type":"content_block_delta"}\n\ndata: {"type":"message_delta","usage":{"output_tokens":3}}\n\n')
        elif stream:
            self.wfile.write(b'data: {"type":"response.output_text.delta","delta":"OK"}\n\ndata: {"type":"response.completed",\r\ndata: "response":{"usage":{"input_tokens":55,"input_tokens_details":{"cached_tokens":50},"output_tokens":3}}}\n\n')
        else:
            self.wfile.write(b'{"usage":{"input_tokens":55,"input_tokens_details":{"cached_tokens":50},"output_tokens":3}}')


def check(g, mock):
    user=g.change('users',name='Eve',password='example-only-123')['id']
    other=g.change('users',name='Other',unlimited=True)['id']
    key=g.change('keys',userId=user,name='Test')['key']
    denied=g.change('keys',userId=other,name='Test')['key']
    g.change('keys',userId=user,name='Old',expires=1,status=400)
    g.change('credit',userId=user,amount=100)
    model=g.change('models',name='Pro',inputPrice=1000000,outputPrice=2000000,
                   rates=dict(read=20000,write=3000000,hold=50,expenseInput=1000000),grants=[user])['id']
    for i,up in enumerate(['busy','real']):
        c=g.change('channels',name=up,protocols='chat,messages,responses',baseUrl=f'http://127.0.0.1:{mock.server_port}/v1',secret=SECRET,retry=True)['id']
        g.change('bindings',modelId=model,channelId=c,upstream=up,priority=100-i)
    req=dict(model='Pro',input='hello',vendor=dict(custom=True))
    g.call('/v1/responses',denied,req,404)
    assert not g.call('/v1/models',denied)['data']
    def call(**x):
        return g.call('/v1/responses',key,dict(req,**x),raw=True)
    data,h=call(stream=True)
    assert b'response.completed' in data and h['X-Request-Id']
    assert mock.seen[-1][2]['vendor']==req['vendor']
    assert g.overview()['logs'][0]['cost']==12
    g.call('/v1/messages',key,dict(req,stream=True),raw=True)
    assert mock.seen[-1][1]['x-api-key']==SECRET and not mock.seen[-1][1]['Authorization']
    assert g.overview()['logs'][0]['cost']==18
    g.call('/v1/messages/count_tokens',key,req)
    assert g.overview()['logs'][0]['cost']==0
    with ThreadPoolExecutor() as pool:
        first=pool.submit(call,pause=True)
        assert mock.busy.wait(4)
        try:
            g.call('/v1/responses',key,req,402)
        finally:
            mock.release.set()
        first.result()
    call(missing=True)
    g.call('/v1/responses',key,req,402)
    def cli(*args):
        return subprocess.run([g.exe,'billing',*args],env=dict(os.environ,CHATS_DATA=str(g.root/'data')),capture_output=True,timeout=12)
    item,=json.loads(cli('pending').stdout)
    assert item['reserved']==50 and item['state']=='pending'
    assert cli('settle',item['request'],'7').returncode==0
    assert cli('settle',item['request'],'7').returncode!=0
    assert not json.loads(cli('pending').stdout)
    assert json.loads(cli('reconcile').stdout)['healthy']
    assert g.overview()['users'][1]['balance']==51
    with contextlib.closing(sqlite3.connect(g.root/'data'/'gateway.db')) as db:
        assert db.execute('select sum(cost) from daily').fetchone()==(49,)
        assert db.execute('select sum(retries) from requests').fetchone()==(3,)
    g.change('credit',userId=user,amount=500)
    for mode in ('shadow','enforce'):
        g.change('policy',scope='model',target=model,capacity=1,mode=mode,fair=True)
        mock.busy.clear()
        mock.release.clear()
        with ThreadPoolExecutor() as pool:
            first=pool.submit(call,pause=True)
            assert mock.busy.wait(4)
            try:
                assert len(g.call('/api/monitor',g.admin)['active'])==1
                _,h=g.call('/v1/responses',key,req,429 if mode=='enforce' else 200,True)
                if mode=='enforce': assert h['Retry-After']=='1'
                assert g.call('/api/monitor',g.admin)['decisions'][0]['mode']==mode
            finally:
                mock.release.set()
            first.result()
    call(stream=True,broken=True)
    pending,=g.call('/api/monitor',g.admin)['pending']
    path='/api/settle/'+pending['request']
    g.call(path,g.admin,{},400)
    g.call(path,g.admin,dict(amount=-1),400)
    g.call(path,g.admin,dict(amount=0),204,True)
    g.call(path,g.admin,dict(amount=1),400)
    assert not g.call('/api/monitor',g.admin)['pending']
    assert g.call('/api/monitor',g.admin)['audit'][0]['action']=='settle:'+pending['request']
    # A recent second caller retains a share even after their request has finished.
    g.change('policy',scope='model',target=model,capacity=2,mode='enforce',fair=True)
    g.change('models',id=model,name='Pro',inputPrice=1000000,outputPrice=2000000,grants=[user,other])
    mock.busy.clear()
    mock.release.clear()
    with ThreadPoolExecutor() as pool:
        first=pool.submit(call,pause=True)
        assert mock.busy.wait(4)
        try:
            g.call('/v1/responses',denied,req)
            g.call('/v1/responses',key,req,429)
            assert g.call('/api/monitor',g.admin)['decisions'][0]['capacity']==1
        finally:
            mock.release.set()
        first.result()
    g.change('policy',scope='model',target=model,capacity=2,mode='off',fair=False)
    g.change('credit',userId=user,amount=10000)
    with ThreadPoolExecutor(max_workers=8) as pool:
        futures=[pool.submit(call,stream=True) for _ in range(48)]
        assert all(b'response.completed' in f.result()[0] for f in futures)
    assert json.loads(cli('reconcile').stdout)['healthy']
    assert not g.call('/api/monitor',g.admin)['active']
    print('PASS two-user fairness and 48 streamed requests across 8 workers')
    print('PASS admission shadow / enforce and Retry-After')
    print('PASS native protocols, cache pricing, grants, failover, holds and idempotent settlement')


if __name__=='__main__':
    with tempfile.TemporaryDirectory() as tmp, ThreadingHTTPServer(('127.0.0.1',0),Mock) as mock:
        mock.seen=[]
        mock.busy=threading.Event()
        mock.release=threading.Event()
        threading.Thread(target=mock.serve_forever,daemon=True).start()
        try:
            with Gateway(Path(sys.argv[1]).resolve(),Path(tmp),True).run() as g:
                check(g,mock)
        finally:
            mock.shutdown()
