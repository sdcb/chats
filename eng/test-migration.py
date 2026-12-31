"""Exercise disposable SQLite and PostgreSQL fixtures with a published binary."""
import os, subprocess, sys, tempfile, json, time, sqlite3, contextlib, uuid
from pathlib import Path
import bcrypt
from argon2.low_level import hash_secret, Type
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'tests'))
from smoke import Gateway
from history import Session

name='chats-migration-'+uuid.uuid4().hex
password=uuid.uuid4().hex
docker=['docker','exec','-i',name]
use_sqlite = '--sqlite' in sys.argv
def main(root):
    source=root/'source backup.db'
    if not use_sqlite:
        subprocess.run(['docker','run','--rm','-d','--name',name,'-e','POSTGRES_PASSWORD='+password,
                        '-p','127.0.0.1::5432','postgres:16'],check=True,stdout=subprocess.PIPE)
        for i in range(60):
            if subprocess.run([*docker,'pg_isready','-h','127.0.0.1','-U','postgres'],capture_output=True).returncode==0:break
            time.sleep(.5)
        port=subprocess.check_output(['docker','port',name,'5432/tcp'],text=True).strip().split(':')[-1]
    pw=b'fixture-password'
    old=bcrypt.hashpw(pw,bcrypt.gensalt(rounds=10,prefix=b'2a')).decode()
    modern=hash_secret(pw,os.urandom(16),2,19456,1,32,Type.ID).decode()
    key=uuid.uuid4().hex
    fixture=f"""
    CREATE TABLE users(id int,username text,password text,role int,status int,quota bigint,email text,"group" text,deleted_at timestamp);
    INSERT INTO users VALUES (8,'Owner','{old}',100,1,50,NULL,'default',NULL),(4,'Reader','{modern}',1,1,70,NULL,'default',NULL);
    CREATE TABLE tokens(id int,user_id int,name text,key text,status int,expired_time bigint,unlimited_quota boolean,remain_quota bigint,model_limits_enabled boolean,model_limits text,allow_ips text,"group" text,deleted_at timestamp);
    INSERT INTO tokens VALUES (9,4,'example','{key}',1,-1,false,60,true,'Alpha','','',NULL);
    CREATE TABLE channels(id int,name text,base_url text,key text,status int,model_mapping text,header_override text,param_override text,channel_info jsonb);
    INSERT INTO channels VALUES(1,'First','http://127.0.0.1:1','mock-local',1,'{{"Alpha":"real"}}','','','{{}}'),(2,'Second','http://127.0.0.1:1','mock-local',1,'','','','{{}}');
    CREATE TABLE abilities(channel_id int,model text,priority int,weight int,"group" text,enabled boolean);
    INSERT INTO abilities VALUES(1,'Alpha',1,3,'default',true),(2,'Beta',2,1,'default',true);
    CREATE TABLE options(key text,value text);
    INSERT INTO options VALUES ('SystemName','Demo'),('ServerAddress','https://example.org'),('HomePageContent','<h1>Lab<br>Access</h1><p>Try it</p><script>bad()</script><h3>Help</h3><a href="https://example.org/docs">Docs</a>');
    CREATE TABLE two_fas(is_enabled boolean,deleted_at timestamp);
    CREATE TABLE user_subscriptions(status text);
    """
    def sql(statement):
        if use_sqlite:
            with contextlib.closing(sqlite3.connect(source)) as db: db.executescript(statement)
        else:
            subprocess.run([*docker,'psql','-v','ON_ERROR_STOP=1','-U','postgres'],input=statement,text=True,check=True,capture_output=True)
    sql(fixture)
    env=dict(os.environ)
    if not use_sqlite:
        env['CHATS_NEW_API_PG']=f'Host=127.0.0.1;Port={port};Username=postgres;Password={password};Database=postgres'
    command=[sys.argv[1],'migrate','--offline'] if len(sys.argv)>2 and sys.argv[2]=='--launcher' else [sys.argv[2]]
    command+=['new-api']+(['--sqlite',source] if use_sqlite else [])
    plan=root/'plan.json'
    plan.write_text(json.dumps(dict(quotaPerUnit=500000,currency='¤',
      prices={n:dict(input=1,output=4,read=1,write=1) for n in ('Alpha','Beta')},
      channels={'1':dict(protocols=['chat']),'2':dict(protocols=['messages'])})))
    data=root/'data'
    def run(mode,ok=True):
        r=subprocess.run([*command,'--'+mode,data,plan],
                         capture_output=True,text=True,env=env,timeout=20,encoding='utf-8')
        assert (r.returncode==0)==ok,(r.stdout,r.stderr)
        assert all(s not in r.stdout+r.stderr for s in [key,password,old,modern,'mock-local'])
        if ok:
            obj=json.loads(r.stdout)
            assert obj['totalMicroUnits']==240 and obj['keys']==1 and len(obj['suggestions'])==1
    def check(*args,ok=True):
        r=subprocess.run([*command,*args],env=env,capture_output=True,text=True,encoding='utf-8',timeout=20)
        assert (r.returncode==0)==ok,(r.stdout,r.stderr)
        assert all(s not in r.stdout+r.stderr for s in [key,password,old,modern,'mock-local'])
        return json.loads(r.stdout) if r.stdout else {}
    assert check('--site')['brand']=='Demo'
    report=check('--analyze')
    assert report['counts']['users']==2 and report['counts']['models']==2
    draft=root/'draft.json'
    check('--generate-plan',draft)
    check('--generate-plan',draft,ok=False)
    template=json.loads(draft.read_text())
    assert template['prices']['Alpha']['read']==-1 and template['channels']['1']['maintenance']
    assert all(s not in draft.read_text() for s in [key,password,old,modern,'mock-local'])
    check('--apply',data,draft,ok=False)
    assert not data.exists()
    sql('INSERT INTO two_fas VALUES(true,NULL)')
    assert check('--analyze',ok=False)['blockers']
    run('dry-run',False)
    sql('DELETE FROM two_fas')
    sql("UPDATE tokens SET allow_ips='127.0.0.1'")
    assert check('--analyze',ok=False)['blockers']
    run('dry-run',False)
    saved=plan.read_text()
    plan.write_text(json.dumps(dict(json.loads(saved),quarantineRestrictedKeys=True)))
    run('apply')
    run('verify')
    with contextlib.closing(sqlite3.connect(data/'gateway.db')) as db:
        site=json.loads(db.execute("select value from preferences where name='site'").fetchone()[0])
        assert site['brand']=='Demo' and site['title']=='Lab' and site['subtitle']=='Access' and site['description']=='Try it'
        assert site['baseUrl']=='https://example.org' and 'bad()' not in site['content'] and 'https://example.org/docs' in site['content']
        assert db.execute('select enabled from api_keys').fetchone()==(0,)
    data.rename(root/'quarantined')
    plan.write_text(saved)
    sql("UPDATE tokens SET allow_ips=''")
    run('dry-run')
    assert not data.exists()
    run('apply')
    run('apply',False)
    run('verify')
    with Gateway(Path(sys.argv[1]).resolve(),root,True).run() as g:
        for user in ['Owner','Reader']:
            s=Session(g)
            s.login(user,pw.decode())
            assert s.call('overview')['currency']=='¤'
            assert s.call('overview')['me']['balance']==(100 if user=='Owner' else 140)
        assert [m['id'] for m in g.call('/v1/models','sk-'+key)['data']]==['Alpha']
        g.call('/v1/messages','sk-'+key,dict(model='Beta'),404)
        assert g.call('/v1/models',key)['data'][0]['id']=='Alpha'
    with contextlib.closing(sqlite3.connect(data/'gateway.db')) as db:
        assert db.execute("select count(*) from users where password like '$%'").fetchone()==(0,)
        assert db.execute("select budget from api_keys").fetchone()==(120,)
        assert db.execute("select sum(delta) from ledger").fetchone()==(240,)
    run('verify',False)
    sql("DROP TABLE tokens")
    assert "Missing table tokens" in check('--analyze',ok=False)['blockers']
    print('PASS',report['source'],'dry run, import, verify, refusal to overwrite, bcrypt/Argon2id login, key grants and money')
with tempfile.TemporaryDirectory() as tmp:
    try: main(Path(tmp))
    finally:
        if not use_sqlite: subprocess.run(['docker','stop',name],capture_output=True)
