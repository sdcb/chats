"""Startup formatting, configuration precedence and offline filename migration."""
import contextlib
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
from smoke import free_port

exe = Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    data = root / 'data'
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith('CHATS_')}
    env['CHATS_DATA'] = str(data)

    def start(expected, *args):
        url = 'http://127.0.0.1:' + str(free_port())
        with subprocess.Popen([exe, *args, '--urls', url], cwd=root, env=env,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as app:
            try:
                lines = []
                for line in app.stdout:
                    lines.append(line)
                    if b'Now listening' in line:
                        break
                text = b''.join(lines)
                assert url.encode() in text and b'chats.db' in text and b'gateway.db' in text
                assert (data/'admin.key').read_bytes().strip() not in text
                assert b'\x1b[' not in text
                if expected == 'json':
                    records = [json.loads(line) for line in lines]
                    assert records[-1]['State']['Addresses'] == url
                else:
                    assert b'AI Gateway & Playground' in text and b'NativeAOT' in text
            finally:
                app.terminate()
                app.wait(timeout=10)

    start('text')
    assert not (data/'playground.db').exists()
    (root/'chats.json').write_text('{"logFormat":"json"}')
    start('json')
    env['CHATS_LOG_FORMAT'] = 'text'
    start('text')
    start('json', 'serve', '--log-format', 'json')
    env['CHATS_LOG_FORMAT'] = 'json'
    start('json')
    start('text', '--log-format=text')
    assert subprocess.run([exe,'--log-format','invalid'],env=env,cwd=root,capture_output=True).returncode==2
    print('PASS text banner, JSON lines, CLI/environment/file precedence, no credentials or ANSI')

    with socket.socket() as occupied:
        occupied.bind(('127.0.0.1', 0))
        occupied.listen()
        url = f'http://127.0.0.1:{occupied.getsockname()[1]}'
        for fmt in ('text', 'json'):
            result = subprocess.run([exe, 'serve', '--log-format', fmt, '--urls', url],
                                    cwd=root, env=env, capture_output=True, timeout=15)
            assert result.returncode == 1 and not result.stdout, result
            assert len(result.stderr.splitlines()) == 1, result.stderr
            message = result.stderr.decode()
            if fmt == 'json':
                error = json.loads(message)['error']
                assert error['type'] == 'address_in_use'
                message = error['message']
            assert url in message and 'already in use' in message and 'chats serve --urls' in message
            assert 'Exception' not in message and 'Hosting failed' not in message
    print('PASS one actionable bind error in text and JSON')

    def migrate(ok=True):
        result = subprocess.run([exe,'db','migrate'],cwd=root,env=env,capture_output=True,timeout=15)
        assert (result.returncode == 0) == ok, result.stderr

    # Simulate the old dual DB layout with a committed WAL frame left by process termination.
    old = data/'playground.db'
    chats = data/'chats.db'
    gateway = data/'gateway.db'
    for path in (gateway, chats):
        with contextlib.closing(sqlite3.connect(path)) as db:
            db.execute('PRAGMA journal_mode=DELETE').fetchone()
    chats.rename(old)
    gateway.rename(chats)
    subprocess.check_call([sys.executable,'-c',"""
import os,sqlite3
db=sqlite3.connect('playground.db')
db.execute('pragma journal_mode=wal')
db.execute("insert into conversations values('a',1,'retained',1,NULL,'{}')")
db.commit()
os._exit(0)
"""],cwd=data)
    assert (data/'playground.db-wal').stat().st_size > 0
    migrate()
    migrate()
    assert gateway.exists() and not old.exists()
    with contextlib.closing(sqlite3.connect(chats)) as db:
        assert db.execute("select title from conversations").fetchone()==('retained',)
        db.execute("pragma journal_mode=delete").fetchone()
    shutil.copyfile(chats,old)
    migrate(False)
    assert chats.read_bytes() == old.read_bytes()
    print('PASS legacy gateway + history, committed WAL, restart, ambiguous names rejected')

    old.unlink()
    with contextlib.closing(sqlite3.connect(gateway)) as db:
        db.execute("insert into schema_migrations values(2,0,'obsolete')")
        db.commit()
    migrate(False)
    with contextlib.closing(sqlite3.connect(gateway)) as db:
        assert db.execute("select checksum from schema_migrations where version=2").fetchone()==('obsolete',)
    print('PASS incompatible development gateway is preserved')
