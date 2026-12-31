"""Exercise opt-in background tasks with synthetic local data across restarts."""
import contextlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
import threading
import time
from smoke import Gateway

class Health(BaseHTTPRequestHandler):
    def log_message(self,*args): pass
    def do_GET(self):
        self.send_response(200 if self.path=='/ready' and not self.headers.get('Authorization') else 400)
        self.end_headers()

with tempfile.TemporaryDirectory() as tmp, ThreadingHTTPServer(('127.0.0.1',0),Health) as server:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    root=Path(tmp)
    data=root/'data'
    gateway=Gateway(Path(sys.argv[1]).resolve(),root,True)
    with gateway.run() as g:
        g.change('channels',name='Health',baseUrl=f'http://127.0.0.1:{server.server_port}/v1',
                 secret='fake-secret',healthPath='/ready')
    with contextlib.closing(sqlite3.connect(data/'gateway.db')) as db:
        db.execute("insert into decisions values(1,0,'old',1,'global',0,'shadow',1,1)")
        db.commit()
    (root/'chats.json').write_text(json.dumps(dict(backupIntervalMinutes=1,backupKeep=1,
            healthIntervalSeconds=5,diagnosticRetentionDays=1)))
    previous=None
    for _ in range(2):
        with gateway.run() as g:
            for i in range(100):
                report=g.call('/api/monitor',g.admin)
                snapshots=[x for x in (data/'snapshots').glob('chats-*') if not x.name.endswith('.tmp')]
                if (len(snapshots)==1 and previous!=snapshots[0] and report['probes']
                    and not report['decisions']):break
                time.sleep(.05)
            else:raise AssertionError((snapshots,previous,report['probes'],report['decisions']))
            previous=snapshots[0]
            assert {x.name for x in previous.glob('*.db')}=={'chats.db','gateway.db'}
            assert report['probes'][0]['status']==200
    server.shutdown()
    print('PASS scheduled probes, diagnostic retention and verified snapshot rotation')
