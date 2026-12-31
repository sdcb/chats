"""Local end-to-end tests. Uses only the Python standard library."""
import argparse
import concurrent.futures
import contextlib
import http.client
import http.server
import json
import os
from pathlib import Path
import re
import shutil
import socket
import sqlite3
import subprocess
import tempfile
import threading
import time

SECRET = 'fixture-upstream-only'
OK = b'{"choices":[{"message":{"content":"Hello from Chats"}}],"usage":{"prompt_tokens":10,"completion_tokens":5},"vendor":true}'
STREAM = ('data: {"choices":[{"delta":{"content":"你好"}}]}\r\n\r\n'
          'data: {"choices":[],"usage":{"prompt_tokens":2,"completion_tokens":4}}\n\n'
          'data: [DONE]\n\n').encode()
ERROR = b'{"error":{"message":"try later"}}'


class Upstream(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        if self.path!='/v1/models':
            self.send_error(405)
            return
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b'{"data":[{"id":"draft-model"}]}')

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        self.server.requests.append((self.path, self.headers.get('Authorization'), body))
        if body.get('model')=='draft-model' and (body.get('stream') or body.get('tools')):
            time.sleep(1.5)
            return
        mode = body.get('mode')
        if mode == 'busy':
            self.send_response(429)
            self.send_header('Retry-After', '2')
            self.end_headers()
            self.wfile.write(ERROR)
            return
        self.send_response(200)
        self.send_header('Content-Type', 'text/event-stream' if body.get('stream') else 'application/json')
        self.end_headers()
        if self.path=='/v1/responses':
            self.wfile.write(b'data: {"type":"response.output_text.delta","delta":"Responded"}\n\ndata: {"type":"response.completed","response":{"usage":{"input_tokens":10,"output_tokens":4}}}\n\n')
            return
        if self.path=='/v1/messages':
            self.wfile.write(b'{"content":[{"type":"text","text":"Message"}],"usage":{"input_tokens":10,"output_tokens":5}}')
            return
        if mode == 'cancel':
            try:
                for _ in range(200):
                    self.wfile.write(b': alive\n\n')
                    time.sleep(.025)
            except OSError:
                self.server.cancelled.set()
            return
        if body.get('stream'):
            cut = STREAM.index('你'.encode())+1
            self.wfile.write(STREAM[:cut])
            if mode == 'pause':
                self.server.resume.wait(5)
            self.wfile.write(STREAM[cut:])
        elif mode == 'large':
            self.wfile.write(b' ' * 1100000 + OK)
        else:
            self.wfile.write(OK)


@contextlib.contextmanager
def upstream():
    with http.server.ThreadingHTTPServer(('127.0.0.1', 0), Upstream) as server:
        server.requests = []
        server.resume = threading.Event()
        server.cancelled = threading.Event()
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            yield server
        finally:
            server.shutdown()


def free_port():
    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        return s.getsockname()[1]


class Gateway:
    def __init__(self, exe, root, embedded):
        self.port = free_port()
        self.root = root
        self.exe = root / exe.name
        self.embedded = embedded
        shutil.copy2(exe, self.exe)
        if not embedded:
            shutil.copytree(exe.parent/'wwwroot', root/'wwwroot')
        self.url = 'http://127.0.0.1:' + str(self.port)

    def open(self, path, key='', body=None):
        conn = http.client.HTTPConnection('127.0.0.1', self.port, timeout=8)
        headers = {'Content-Type':'application/json'}
        if key:
            headers['Authorization'] = 'Bearer ' + key
        data = body if isinstance(body,bytes) else json.dumps(body).encode() if body is not None else None
        conn.request('GET' if body is None else 'POST', path, data, headers)
        return conn, conn.getresponse()

    def call(self, path, key='', body=None, status=200, raw=False):
        conn, resp = self.open(path, key, body)
        try:
            data = resp.read()
            assert resp.status == status, (path, resp.status, status)
            if raw:
                return data, resp.headers
            return json.loads(data)
        finally:
            conn.close()

    def overview(self):
        return self.call('/api/overview', self.admin)

    def change(self, resource, status=200, **data):
        return self.call('/api/manage/'+resource, self.admin, dict({'enabled':True}, **data), status)

    @contextlib.contextmanager
    def run(self):
        env = dict(os.environ, CHATS_DATA=str(self.root/'data'), ASPNETCORE_URLS=self.url)
        env.pop('CHATS_ADMIN_KEY', None)
        start = time.perf_counter()
        with subprocess.Popen([str(self.exe)], cwd=self.root, env=env, stdout=subprocess.PIPE) as process:
            try:
                ready=threading.Event()
                def drain():
                    for line in process.stdout:
                        if b'Now listening' in line:
                            ready.set()
                threading.Thread(target=drain, daemon=True).start()
                assert ready.wait(15), 'gateway failed to start'
                bound=time.perf_counter()
                health=self.call('/health')
                print(f"Listen {1000*(bound-start):.0f} ms, health {1000*(time.perf_counter()-start):.0f} ms, embedded={health['embedded']}")
                assert health['status']=='ok' and health['embedded']==self.embedded
                self.admin=(self.root/'data'/'admin.key').read_text().strip()
                yield self
            finally:
                process.terminate()
                process.wait(timeout=10)


def check(g, mock):
    html, head = g.call('/', raw=True)
    assert head['Cache-Control']=='no-cache'
    assert html == g.call('/playground', raw=True)[0]
    for url in re.findall(rb'"/assets/([^"]+)"', html):
        asset, headers=g.call('/assets/'+url.decode(), raw=True)
        assert len(asset)>1000 and 'immutable' in headers['Cache-Control']
    for bad in ('/v1/missing','/api/nope','/assets/missing.js','/admin.key','/data/chats.db'):
        g.call(bad,status=404,raw=True)
    site=g.call('/api/site')
    assert site['brand']=='Chats'
    g.call('/api/site',body=site,status=401)
    g.call('/api/site',g.admin,dict(site,baseUrl='javascript:alert(1)'),400)
    g.call('/api/site',g.admin,dict(site,accent='invalid'),400)
    assert g.call('/api/site',g.admin,site)['revision']==1
    g.call('/api/site',g.admin,site,400)
    g.call('/api/overview',status=401)
    g.call('/v1/models',g.admin,status=401)
    assert not g.overview()['logs']
    assert len(re.findall(rb'"/assets/([^"]+)"', html))>=2
    url=f'http://127.0.0.1:{mock.server_port}/v1'
    g.change('channels',name='broken',baseUrl='file:///invalid',status=400)
    channel=g.change('channels',name='Local',baseUrl=url,secret=SECRET)['id']
    g.change('channels',id=channel,name='Local',baseUrl=url)
    g.change('channels',name='Local',baseUrl=url,status=409)
    model=g.change('models',name='Coding',inputPrice=1000000,outputPrice=2000000)['id']
    user=g.change('users',name='Developer')['id']
    k=g.change('keys',name='Test',userId=user)
    key=k['key']
    assert key not in json.dumps(g.overview()) and SECRET not in json.dumps(g.overview())
    g.call('/api/overview',key,status=401)
    assert g.call('/v1/models',key)['data']==[]
    g.change('bindings',modelId=model,channelId=channel,upstream='actual-model',priority=100)
    assert g.call('/v1/models',key)['data'][0]['id']=='Coding'
    chat='/v1/chat/completions'
    req={'model':'Coding','messages':[{'role':'user','content':'Hi'}],'vendor':{'new_field':[1,False]}}
    g.call(chat,key,req,402)
    g.change('credit',userId=user,amount=1000000)
    g.call(chat,key,{'model':'unknown'},404)
    g.call(chat,key,b'{"model":"a","model":"b"}',400)
    g.call(chat,key,b'{',400)
    assert g.call(chat,key,req,raw=True)[0]==OK
    assert mock.requests[-1]==('/v1/chat/completions','Bearer '+SECRET,dict(req,model='actual-model'))
    err,h=g.call(chat,key,dict(req,mode='busy'),429,True)
    assert err==ERROR and h['Retry-After']=='2'
    conn,resp=g.open(chat,key,dict(req,stream=True,mode='pause'))
    started=time.monotonic()
    first=resp.read(6)
    assert first==b'data: ' and time.monotonic()-started<3, 'stream buffered'
    mock.resume.set()
    assert first+resp.read()==STREAM
    conn.close()
    state=g.overview()
    assert state['logs'][0]['ttftMs'] is not None
    assert [r['cost'] for r in state['logs']]==[10,0,20]
    assert state['users'][1]['balance']==999970
    assert sum(r['delta'] for r in state['ledger'])==999970
    assert sum(r['requests'] for r in state['hours'])==3
    assert sum(r['errors'] for r in state['hours'])==1
    assert g.call(chat,key,dict(req,stream=True),raw=True)[0]==STREAM
    assert g.call(chat,key,dict(req,mode='large'),raw=True)[0]==b' '*1100000+OK
    conn,resp=g.open(chat,key,dict(req,mode='cancel',stream=True))
    assert resp.read(1)==b':'
    resp.close()
    conn.close()
    assert mock.cancelled.wait(4), 'upstream not cancelled'
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        results=list(pool.map(lambda _:g.call(chat,key,req,raw=True)[0],range(24)))
    assert all(x==OK for x in results)
    state=g.overview()
    assert state['users'][1]['balance']==999960-24*20
    assert len(state['logs'])==30
    assert any(l['status']==499 for l in state['logs'])
    g.change('channels',id=channel,name='Local',enabled=False,baseUrl=url)
    g.call(chat,key,req,404)
    g.change('revoke',id=k['id'])
    g.call('/v1/models',key,status=401)
    print('PASS assets, auth, route, JSON, SSE, cancellation, errors, billing and concurrent writes')


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('binary',type=Path)
    parser.add_argument('--external',action='store_true')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory() as folder, upstream() as mock:
        g=Gateway(args.binary.resolve(),Path(folder),not args.external)
        with g.run():
            check(g,mock)
            admin=g.admin
            env=dict(os.environ,CHATS_DATA=str(g.root/'data'))
            def cli(*args,ok=True):
                result=subprocess.run([g.exe,*args],env=env,cwd=g.root,capture_output=True,timeout=12)
                assert (result.returncode==0)==ok,(args,result.stderr)
                return result.stdout
            report=json.loads(cli('doctor'))
            assert report['healthy'] and report['balanceMismatches']==0
            assert report['missingUsage']==1
            cli('db','backup','copy.db')
            cli('db','backup','copy.db',ok=False)
            with contextlib.closing(sqlite3.connect(g.root/'copy.db')) as backup:
                assert backup.execute('select count(*) from usage_logs').fetchone()==(30,)
                assert backup.execute('pragma integrity_check').fetchone()==('ok',)
            print('PASS online backup, no overwrite, ledger reconciliation')
        cli('db','migrate')
        with g.run():
            assert admin==g.admin and len(g.overview()['logs'])==30
        with contextlib.closing(sqlite3.connect(g.root/'data'/'gateway.db')) as db:
            assert db.execute('SELECT count(*) FROM schema_migrations').fetchone()==(1,)
            assert db.execute('PRAGMA integrity_check').fetchone()==('ok',)
            assert not db.execute('PRAGMA foreign_key_check').fetchall()
        print('PASS restart, migration, SQLite integrity')
        other=g.root/'other'
        other.mkdir()
        with contextlib.closing(sqlite3.connect(other/'chats.db')) as db:
            db.execute('CREATE TABLE legacy(id INTEGER PRIMARY KEY)')
            db.commit()
        env['CHATS_DATA']=str(other)
        cli('db','migrate',ok=False)
        with contextlib.closing(sqlite3.connect(other/'chats.db')) as db:
            assert db.execute('select name from sqlite_master').fetchall()==[('legacy',)]
        print('PASS unrelated database left unchanged')


if __name__=='__main__':
    main()
