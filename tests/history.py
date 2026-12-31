"""Account isolation, sync, branch integrity, backup and lifecycle checks."""
from pathlib import Path
import sys
import os
import subprocess
import contextlib
import json
import sqlite3
import http.client
import tempfile
from smoke import Gateway

class Session:
    def __init__(self,g):
        self.g=g
        self.cookie=''

    def call(self,path,body=None,method=None,status=200):
        conn=http.client.HTTPConnection('127.0.0.1',self.g.port,timeout=10)
        headers={'Content-Type':'application/json','X-Chats':'1','Cookie':self.cookie}
        conn.request(method or ('POST' if body is not None else 'GET'),'/api/'+path,
                     None if body is None else json.dumps(body).encode(),headers)
        response=conn.getresponse()
        data=response.read()
        conn.close()
        assert response.status==status,(path,response.status,status)
        if cookie:=response.getheader('Set-Cookie'):
            assert 'httponly' in cookie.lower() or path in ['logout','password']
            self.cookie=cookie.split(';')[0]
        if data:return json.loads(data)

    def login(self,name,password,status=204):
        self.call('login',dict(name=name,password=password),status=status)


def main():
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp)
        gateway=Gateway(Path(sys.argv[1]).resolve(),root,True)
        def cli(*args,ok=True):
            result=subprocess.run([gateway.exe,*args],env=dict(os.environ,CHATS_DATA=str(root/'data')),
                                  cwd=root,capture_output=True,timeout=12)
            assert (result.returncode==0)==ok,(result.returncode,args)
            return result.stdout
        with gateway.run() as g:
            a,b,c,admin=[Session(g) for _ in range(4)]
            user=g.change('users',name='Client',password='example-only-123')['id']
            g.change('users',name='Other',password='example-only-456')
            g.change('channels',name='private-channel',baseUrl='http://localhost:5000/v1',secret='canary')
            g.call('/api/login',body=dict(name='Admin',password=g.admin),status=403)
            admin.login('Admin',g.admin)
            admin.call('password',dict(current=g.admin,password='updated-password'),status=204)
            admin.login('Admin',g.admin,401)
            g.call('/api/overview',g.admin,status=401)
            admin.login('Admin','updated-password')
            a.login('Client','example-only-123')
            b.login('Client','example-only-123')
            c.login('Other','example-only-456')
            state=a.call('overview')
            assert not state['channels'] and len(state['users'])==1 and not state['me']['admin']
            a.call('site',{},status=403)
            a.call('diagnostics',status=403)
            a.call('monitor',status=403)
            a.call('probe',dict(channel=1),status=403)
            a.call('capabilities',dict(action='discover',channel=1),status=403)
            a.call('channels/discover',{},status=403)
            a.call('channels/probe',{},status=403)
            a.call('pools',dict(name='denied'),status=403)
            a.call('attempts/example',status=403)
            a.call('settle/example',dict(amount=0),status=403)
            a.call('manage/credit',dict(userId=user,amount=1),status=403)
            a.call('manage/keys',dict(name='key',userId=1),status=403)
            key=a.call('manage/keys',dict(name='key',userId=user))
            c.call('manage/revoke',dict(id=key['id']),status=403)
            g.call('/v1/models',key['key'])
            a.call('manage/revoke',dict(id=key['id']))
            g.call('/v1/models',key['key'],status=401)
            thread=a.call('conversations',dict(title='First',settings={'model':'test'}))
            path='conversations/'+thread['id']
            assert b.call('conversations')[0]['id']==thread['id']
            assert c.call('conversations')==[]
            c.call(path,status=404)
            c.call(path,dict(title='No'),'PATCH',404)
            parts=[dict(type='text',text='hi')]
            question=a.call(path+'/messages',dict(role='user',parts=parts,complete=True))
            def draft(parent):
                return dict(parent=parent,role='assistant',parts=parts,complete=False)
            c.call(path+'/messages',draft(question['id']),status=404)
            other=b.call('conversations',dict(title='Another'))
            b.call('conversations/'+other['id']+'/messages',draft(question['id']),status=400)
            first=a.call(path+'/messages',draft(question['id']))
            reply=path+'/messages/'+first['id']
            a.call(reply,dict(parts=parts,complete=True),'PATCH')
            a.call(reply,dict(parts=parts,complete=True),'PATCH',400)
            second=b.call(path+'/messages',draft(question['id']))
            view=a.call(path)
            assert view['conversation']['head']==second['id']
            assert len(view['messages'])==3
            assert a.call(path,dict(head=first['id']),'PATCH')['head']==first['id']
            a.call('password',dict(current='example-only-123',password='new-password-123'),status=204)
            b.call('overview',status=401)
            b.login('Client','new-password-123')
            admin.call('manage/users',dict(id=user,name='Client',enabled=False))
            b.call('overview',status=401)
            admin.call('manage/users',dict(id=user,name='Client',enabled=True,password='new-password-456'))
            cli('db','backup','gw.db')
            cli('db','backup','play.db','--chats')
            cli('db','backup','play.db','--playground',ok=False)
            assert json.loads(cli('db','integrity-check','--json'))==['ok']
            assert json.loads(cli('db','status','--json'))['sqlite']=='3.55.0'
            assert len(json.loads(cli('db','schema')))>10
        with gateway.run() as g:
            b.login('Client','new-password-456')
            assert b.call(path)['conversation']['head']==first['id']
            b.call(path,{},'DELETE',204)
            b.call(path,status=404)
            b.call('logout',{},status=204)
            b.call('overview',status=401)
        restored=root/'restored'
        data=restored/'data'
        data.mkdir(parents=True)
        (data/'gateway.db').write_bytes((root/'gw.db').read_bytes())
        (data/'playground.db').write_bytes((root/'play.db').read_bytes())
        with Gateway(gateway.exe,restored,True).run() as g:
            fresh=Session(g)
            fresh.login('Client','new-password-456')
            assert len(fresh.call(path)['messages'])==3
            assert fresh.call(path)['conversation']['head']==first['id']
        with contextlib.closing(sqlite3.connect(root/'play.db')) as db:
            assert db.execute('select count(*) from messages').fetchone()==(3,)
        assert (data/'chats.db').exists() and not (data/'playground.db').exists()
        with contextlib.closing(sqlite3.connect(root/'data'/'chats.db')) as db:
            db.execute("update schema_migrations set checksum='invalid'")
            db.commit()
        cli('db','migrate',ok=False)
        print('PASS session lifecycle, account isolation, branch sync, immutable replies and separate backups')

if __name__=='__main__':
    main()
