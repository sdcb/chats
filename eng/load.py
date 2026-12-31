"""Optional loopback benchmark. Usage: python eng/load.py artifacts/win-x64/chats.exe"""
import contextlib
from concurrent.futures import ThreadPoolExecutor
import http.server
import json
import os
from pathlib import Path
import sqlite3
from statistics import median
import subprocess
import sys
import tempfile
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tests'))
from smoke import Gateway, upstream, OK, STREAM

# Keep the simulated upstream's listen queue larger than the client pool.
http.server.ThreadingHTTPServer.request_queue_size = 128


def measure(g, mock):
    channel = g.change('channels', name='Local', baseUrl=f'http://127.0.0.1:{mock.server_port}/v1')['id']
    model = g.change('models', name='Demo', inputPrice=1000000, outputPrice=2000000)['id']
    g.change('bindings', modelId=model, channelId=channel, upstream='actual')
    keys = []
    for i in range(8):
        uid = g.change('users', name=f'local{i}')['id']
        g.change('credit', userId=uid, amount=1000000)
        keys.append(g.change('keys', name='test', userId=uid)['key'])

    def run(n):
        started = time.perf_counter()
        stream = bool(n % 2)
        body = dict(model='Demo', stream=stream, messages=[])
        data, _ = g.call('/v1/chat/completions', keys[n % 8], body, raw=True)
        assert data == (STREAM if stream else OK)
        return (time.perf_counter() - started) * 1000

    for workers in (8, 16, 32):
        start = time.perf_counter()
        with ThreadPoolExecutor(max_workers=workers) as pool:
            times = sorted(pool.map(run, range(320)))
        elapsed = time.perf_counter() - start
        print(f'{workers} clients, {len(times)/elapsed:.1f} req/s, '
              f'median {median(times):.1f} ms, p95 {times[303]:.1f} ms, max {times[-1]:.1f} ms')

    report = json.loads(subprocess.check_output(
        [g.exe, 'billing', 'reconcile'], cwd=g.root,
        env=dict(os.environ, CHATS_DATA=str(g.root / 'data'))))
    assert report['healthy'] and not report['pending'] and not report['missingUsage'], report
    with contextlib.closing(sqlite3.connect(g.root / 'data' / 'gateway.db')) as db:
        assert db.execute("SELECT count(*) FROM requests WHERE state='settled'").fetchone() == (960,)
        assert db.execute('SELECT sum(cost) FROM daily').fetchone() == (480 * (20 + 10),)
    for _ in range(100):
        with contextlib.closing(sqlite3.connect(g.root/'data'/'logs.db')) as log:
            counts=dict(log.execute("select kind,count(*) from events group by kind"))
        if counts.get('inference')==counts.get('attempt')==960:break
        time.sleep(.05)
    else:raise AssertionError(counts)
    with contextlib.closing(sqlite3.connect(g.root/'data'/'gateway.db')) as db:
        billing=dict(db.execute('select r.request,l.cost from requests r join usage_logs l on r.usage_id=l.id'))
    with contextlib.closing(sqlite3.connect(g.root/'data'/'logs.db')) as log:
        events={k:json.loads(v)['cost'] for k,v in log.execute("select request,data from events where kind='inference'")}
        attempts={r[0] for r in log.execute("select request from events where kind='attempt'")}
    assert billing==events and set(events)==attempts
    assert not g.call('/api/diagnostics',g.admin)['dropped']
    print('PASS 960 inference summaries and 960 upstream attempts with no drops')
    print('PASS 960 settled requests, matching usage, ledger, balances and daily totals')


if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as root, upstream() as mock:
        with Gateway(Path(sys.argv[1]).resolve(), Path(root), True).run() as gateway:
            measure(gateway, mock)
