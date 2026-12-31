"""Exercise the previous v2 schema, the old file name and crash recovery offline."""
import contextlib
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
from smoke import Gateway

with tempfile.TemporaryDirectory() as tmp:
    root=Path(tmp)
    app=Gateway(Path(sys.argv[1]).resolve(),root,True)
    folder=root/'data'
    folder.mkdir()
    legacy=folder/'chats.db'
    with contextlib.closing(sqlite3.connect(legacy)) as db:
        db.executescript('CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, installed INTEGER NOT NULL);')
        db.executescript((Path(__file__).resolve().parents[1]/'src/Chats/Migrations/001.sql').read_text())
        db.executescript("""
            INSERT INTO schema_migrations VALUES(1,0);
            INSERT INTO users(name) VALUES('Existing');
            INSERT INTO hourly VALUES(3600,2,0,10,20,0,50);
        """)
    with app.run() as g:
        assert g.overview()['users'][1]['name']=='Existing'
        assert (folder/'gateway.db').exists()
    with contextlib.closing(sqlite3.connect(folder/'chats.db')) as db:
        assert db.execute('select count(*) from conversations').fetchone()==(0,)
    with contextlib.closing(sqlite3.connect(folder/'gateway.db')) as db:
        assert db.execute('select requests from daily').fetchone()==(2,)
        db.execute("""INSERT INTO requests(request,user_id,created,protocol,state,reserved,pricing,model,channel)
                      VALUES('lost',2,0,'chat','active',50,'{}','model','channel')""")
        db.commit()
    def run(*args):
        return subprocess.check_output([app.exe,*args],cwd=root,env=dict(os.environ,CHATS_DATA=str(folder)),timeout=12)
    run('db','migrate')
    assert json.loads(run('billing','pending'))[0]['request']=='lost'
    run('billing','settle','lost','8')
    assert json.loads(run('doctor'))['healthy']
    with app.run() as g:
        snapshot=g.overview()
        assert snapshot['users'][1]['balance']==-8
        assert snapshot['logs'][0]['status']==599
        assert len(snapshot['ledger'])==1
    print('PASS legacy migration, hourly rollup, stale reservation and recovery')
