"""Exercise isolated diagnostics with a loopback provider, no production data."""
import contextlib
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import time
from smoke import Gateway, upstream, SECRET, OK

exe=Path(sys.argv[1]).resolve()
embedded='--external' not in sys.argv

def eventually(fn,timeout=10):
    until=time.monotonic()+timeout
    while time.monotonic()<until:
        value=fn()
        if value:return value
        time.sleep(.1)
    raise AssertionError('timed out waiting for journal')

def cli(*args):
    return subprocess.check_output([g.exe,'logs',*args],cwd=root,env=env,timeout=15).decode()

def call():
    result=g.call('/v1/chat/completions?private=query-canary',key,dict(model='Coding',messages=[dict(role='user',content='body-canary')]),raw=True)
    assert result[0]==OK
    return result[1]['X-Request-Id']

with tempfile.TemporaryDirectory() as tmp, upstream() as mock:
    root=Path(tmp)
    data=root/'data'
    journal=data/'logs.db'
    env=dict(os.environ,CHATS_DATA=str(data))
    env.pop('CHATS_ADMIN_KEY',None)
    test=Gateway(exe,root,embedded)
    with test.run() as g:
        cid=g.change('channels',name='Local',baseUrl=f'http://127.0.0.1:{mock.server_port}/v1',secret=SECRET)['id']
        mid=g.change('models',name='Coding',inputPrice=1000000,outputPrice=2000000)['id']
        who=g.change('users',name='Viewer',unlimited=True)['id']
        key=g.change('keys',name='Local',userId=who)['key']
        g.change('bindings',modelId=mid,channelId=cid,upstream='actual-model')
        g.call('/api/diagnostics',status=401)
        g.call('/api/overview',status=401)
        request=call()
        report=lambda:g.call('/api/diagnostics?request-id='+request,g.admin)
        eventually(lambda:len(report()['rows'])==2)
        rows=report()['rows']
        assert [r['kind'] for r in rows]==['inference','attempt']
        assert rows[0]['cost']==20 and rows[0]['user']=='Viewer'
        assert g.call('/api/attempts/'+request,g.admin)[0]['status']==200
        assert json.loads(cli('--user','Viewer','--model','Coding','--channel',str(cid),'--status','200','--kind','inference','--since','1h','--json'))==rows[:1]
        assert json.loads(cli('export','--json','--limit','1'))[0]['id']>0
        assert json.loads(cli('latency','--group-by','user','--json'))[0]['count']==1
        assert json.loads(cli('concurrency','--json'))[0]['peak']==1
        assert json.loads(cli('top','errors','--json'))[0]['label']=='401'
        assert not json.loads(cli('--slow','1h','--json'))
        assert 'inference POST' in cli('--request-id',request)
        output=cli('export','--format','jsonl')
        assert all(x not in output for x in [SECRET,key,g.admin,'body-canary','query-canary'])
        assert len([json.loads(row) for row in output.splitlines()])>=4
        assert report()['dropped']==0
        with contextlib.closing(sqlite3.connect(data/'gateway.db')) as db:
            assert db.execute('select count(*) from attempts').fetchone()==(0,)
            assert db.execute('select count(*) from usage_logs').fetchone()==(1,)
        with contextlib.closing(sqlite3.connect(journal)) as db:
            assert db.execute('pragma journal_mode').fetchone()==('wal',)
            db.execute('update events set created=0 where kind=?',('system',))
            db.commit()
    with test.run() as g:
        eventually(lambda:g.call('/api/diagnostics',g.admin)['available'])
        assert len(g.call('/api/attempts/'+request,g.admin))==1
        with contextlib.closing(sqlite3.connect(journal)) as db:
            assert db.execute('select count(*) from events where created=0').fetchone()==(0,)
    print('PASS separated events, metadata filters, export, stats, restart, retention and redaction')
    # Keep all SQLite sidecars together, then block the path to simulate failed storage.
    archived=root/'archive'
    archived.mkdir()
    for file in data.glob('logs.db*'):file.rename(archived/file.name)
    journal.mkdir()
    (root/'chats.json').write_text('{"logQueueCapacity":1}')
    with test.run() as g:
        diagnostics=lambda:g.call('/api/diagnostics',g.admin)
        eventually(lambda:diagnostics()['failures']>0)
        call()
        eventually(lambda:diagnostics()['dropped']>0)
        assert not diagnostics()['available']
        assert [x['cost'] for x in g.overview()['logs']]==[20,20]
        journal.rmdir()
        eventually(lambda:diagnostics()['available'])
        g.call('/api/overview',g.admin)
        eventually(lambda:len(diagnostics()['rows'])>0)
    print('PASS log outage, bounded queue, uninterrupted accounting and automatic recovery')
    (root/'chats.json').write_text('{"logDetailed":true}')
    with open(root/'console','wb') as capture:
        with subprocess.Popen([g.exe,'--urls',g.url],env=env,cwd=root,stdout=capture,stderr=subprocess.STDOUT) as app:
            try:
                eventually(lambda:b'Now listening' in (root/'console').read_bytes())
                req=call()
                eventually(lambda:req.encode() in (root/'console').read_bytes() and b'cost_micro=20' in (root/'console').read_bytes())
                text=(root/'console').read_bytes()
                assert all(x.encode() not in text for x in [SECRET,key,g.admin,'body-canary','query-canary'])
                assert b'POST /v1/chat/completions' in text
            finally:
                app.terminate()
                app.wait(timeout=10)
    print('PASS console summaries and sensitive value exclusion')
    with contextlib.closing(sqlite3.connect(journal)) as db:
        assert db.execute('pragma auto_vacuum').fetchone()==(2,)
        db.execute("""with recursive nums(x) as (values(1) union all select x+1 from nums where x<3000)
          insert into events(created,kind,status,ms,request,user,model,channel,channel_id,data)
          select created,kind,status,ms,request,user,model,channel,channel_id,data from nums,
          (select * from events order by id desc limit 1)""")
        db.commit()
        assert db.execute('pragma page_count').fetchone()[0]>256
    (root/'chats.json').write_text('{"logMaxMiB":1,"logFormat":"json"}')
    with test.run() as g:
        def trimmed():
            with contextlib.closing(sqlite3.connect(journal)) as db:
                return db.execute('pragma page_count').fetchone()[0]<=256
        eventually(trimmed,20)
        with open(root/'follow','wb') as out:
            with subprocess.Popen([g.exe,'logs','-f','--json','--limit','1'],cwd=root,env=env,stdout=out) as follow:
                try:
                    eventually(lambda:(root/'follow').stat().st_size>0)
                    new_request=call()
                    eventually(lambda:new_request.encode() in (root/'follow').read_bytes())
                finally:
                    follow.terminate()
                    follow.wait(timeout=10)
        assert any(json.loads(line)['request']==new_request for line in (root/'follow').read_bytes().splitlines())
    print('PASS journal size pruning, incremental vacuum and live JSON follow')
    with open(root/'json-console','wb') as capture:
        with subprocess.Popen([g.exe,'--urls',g.url],env=env,cwd=root,stdout=capture,stderr=subprocess.STDOUT) as app:
            try:
                eventually(lambda:b'Now listening' in (root/'json-console').read_bytes())
                req=call()
                eventually(lambda:req.encode() in (root/'json-console').read_bytes())
                records=[json.loads(line) for line in (root/'json-console').read_bytes().splitlines()]
                entry=next(x['State'] for x in records if x.get('State',{}).get('Request')==req and x['State']['Kind']=='inference')
                assert entry['Status']==200 and entry['Cost']==20
            finally:
                app.terminate()
                app.wait(timeout=10)
    print('PASS structured console fields')
