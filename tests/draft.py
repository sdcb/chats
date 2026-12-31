"""Stream a draft across models without changing routing, then atomically accept it."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import json
import sys
import tempfile
import threading
import time

from smoke import Gateway, SECRET


class Upstream(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, body, code=200):
        self.send_response(code)
        self.send_header('Content-Type', 'application/json')
        self.end_headers()
        self.wfile.write(json.dumps(body).encode())

    def do_GET(self):
        assert self.headers['Authorization'] == 'Bearer ' + SECRET
        self.reply({'data': [{'id': 'alpha'}, {'id': 'beta'}]})

    def do_POST(self):
        assert self.headers['Authorization'] == 'Bearer ' + SECRET
        body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        with self.server.lock:
            self.server.active += 1
            self.server.peak = max(self.server.active, self.server.peak)
        try:
            if self.server.hold:
                self.server.release.wait(5)
            else:
                time.sleep(.08)
            if self.path.endswith('/compact'):
                self.reply({}, 405)
                return
            result = {'usage': {'input_tokens': 8, 'output_tokens': 3}}
            if isinstance(body.get('input'),list) and body['input'][-1].get('type') == 'compaction_trigger':
                self.server.triggers.add(body['model'])
                if body['model'] == 'alpha':
                    result['output'] = [{'type': 'compaction', 'encrypted_content': 'mock-private-envelope'}]
            self.reply(result)
        finally:
            with self.server.lock:
                self.server.active -= 1


def test(g, server):
    url = f'http://127.0.0.1:{server.server_port}/v1'
    draft = dict(baseUrl=url, secret=SECRET, channel=0, revision=0)
    assert g.call('/api/channels/discover', g.admin, draft) == ['alpha', 'beta']
    request = dict(draft, models=['alpha', 'beta'], checks=['responses', 'compact-v2', 'compact'])
    conn, response = g.open('/api/channels/probe', g.admin, request)
    assert response.status == 200 and 'ndjson' in response.headers['Content-Type']
    events = [json.loads(response.readline()) for _ in range(3)]
    assert all(e['result'] is None for e in events)
    assert not g.overview()['channels']
    server.release.set()
    server.hold = False
    for line in response:
        assert SECRET.encode() not in line and b'mock-private-envelope' not in line
        events.append(json.loads(line))
    conn.close()
    assert len(events) == 12 and server.peak <= 3
    done = {(e['model'], e['check']): e for e in events if e['result']}
    assert done['alpha', 'compact-v2']['result']['status'] == 200
    assert done['beta', 'compact-v2']['result']['status'] == 422
    assert server.triggers == {'alpha', 'beta'}
    assert not g.overview()['channels']
    config = dict(name='Shared', baseUrl=url, revision=0, capabilityList=['responses'])
    reviews = [dict(model=m, receipts=[e['receipt'] for (n,k),e in done.items() if n==m])
               for m in request['models']]
    g.change('channels', **config, reviews=reviews, secret='other', status=400)
    assert not g.overview()['channels']
    cid = g.change('channels', **config, secret=SECRET, reviews=reviews)['id']
    ch = g.overview()['channels'][0]
    assert ch['reviewedModels']==['alpha','beta']
    existing = dict(channel=cid, revision=ch['revision'], baseUrl=url)
    assert g.call('/api/channels/discover', g.admin, existing) == ['alpha', 'beta']
    g.call('/api/channels/discover', g.admin, dict(existing, baseUrl=url+'/other'), 400)
    g.change('channels', id=cid, **config, status=400)
    user = g.change('users', name='Viewer', unlimited=True)['id']
    key = g.change('keys', userId=user, name='test')['key']
    for m in request['models']:
        mid = g.change('models', name=m)['id']
        g.change('bindings', modelId=mid, channelId=cid, upstream=m)
        g.call('/v1/responses', key, dict(model=m, input='hello'))
        g.call('/v1/responses/compact', key, dict(model=m), 404)
        for kind in ['compaction_trigger','compaction']:
            g.call('/v1/responses', key, dict(model=m, input=[dict(type=kind)]), 200 if m=='alpha' else 404)
    print('PASS live NDJSON, batch limit, atomic channel review, credential handling and Remote Compaction V2 routing')


with tempfile.TemporaryDirectory() as tmp, ThreadingHTTPServer(('127.0.0.1', 0), Upstream) as server:
    server.lock = threading.Lock()
    server.release = threading.Event()
    server.hold = True
    server.triggers = set()
    server.active = server.peak = 0
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        with Gateway(Path(sys.argv[1]).resolve(),Path(tmp),True).run() as g:
            test(g,server)
    finally:
        server.release.set()
        server.shutdown()
