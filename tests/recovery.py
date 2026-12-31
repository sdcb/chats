"""Exercise the gateway baseline and crash recovery offline."""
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
    with app.run() as g:
        g.change('users',name='Existing')
    with contextlib.closing(sqlite3.connect(folder/'gateway.db')) as db:
        assert db.execute('select count(*) from schema_migrations').fetchone()==(1,)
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
    print('PASS single baseline, stale reservation and recovery')
