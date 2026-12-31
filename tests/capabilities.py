"""Local capability discovery, eligibility, overrides, revision and scope checks."""
import json
from pathlib import Path
import sys
import tempfile
import threading
from http.server import ThreadingHTTPServer
from gateway import Mock
from smoke import Gateway, SECRET


class ProbeServer(Mock):
    def do_GET(self):
        if self.path != '/v1/models':
            self.send_error(405)
            return
        assert self.headers['Authorization'] == 'Bearer '+SECRET
        self.send_response(200)
        self.end_headers()
        self.wfile.write(b'{"data":[{"id":"one","other":"private"},{"id":"two"},{"id":"one"}]}')

    def do_POST(self):
        if self.path.endswith('/count_tokens'):
            self.send_error(405)
        elif self.path.endswith('/compact') and self.server.busy:
            self.send_error(429)
        else:
            super().do_POST()


def test(g, http):
    user = g.change('users',name='Sample',unlimited=True)['id']
    key = g.change('keys',name='fixture',userId=user)['key']
    config = dict(name='Shared',baseUrl=f'http://127.0.0.1:{http.server_port}/v1',
                  secret=SECRET,capabilityList=['responses','messages','count'])
    cid = g.change('channels',**config)['id']
    for name in ['one','two']:
        mid = g.change('models',name=name)['id']
        g.change('bindings',modelId=mid,channelId=cid,upstream=name)
    def api(action='read',expected=200,**kw):
        return g.call('/api/capabilities',g.admin,dict(channel=cid,model='one',action=action,**kw),expected)
    def call(path='responses',status=200,name='one',**extra):
        g.call('/v1/'+path,key,dict(model=name,**extra),status,True)
    def row(result,id):
        return next(x for x in result['rows'] if x['id']==id)
    initial=api('discover')
    assert initial['models']==['one','two'] and 'private' not in json.dumps(initial)
    call()
    call(status=404,stream=True)
    call(status=404,previous_response_id='other')
    call(status=404,background=True)
    call('responses/compact',404)
    probe=api('probe',revision=initial['revision'])
    assert row(probe,'compact')['detected']=='yes'
    assert row(probe,'count')['detected']=='no'
    assert row(probe,'stateful')['detected']=='unknown'
    assert row(probe,'responses-stream')['proposed']
    call('responses/compact',404)
    api('apply',400,revision=initial['revision'],accept=True)
    saved=api('apply',revision=probe['revision'],accept=True,overrides={'chat':'off'})
    assert not row(saved,'chat')['effective']
    call('messages/count_tokens',404)
    call('responses/compact')
    call('responses/compact',404,'two')
    call(stream=True)
    http.busy=True
    uncertain=api('probe',revision=saved['revision'])
    assert row(uncertain,'compact')['detected']=='unknown'
    again=api('apply',revision=uncertain['revision'],accept=True)
    assert row(again,'compact')['effective']
    assert not row(again,'chat')['effective']
    http.busy=False
    model=g.overview()['models'][0]['id']
    g.change('bindings',modelId=model,channelId=cid,upstream='one',capabilityList=['responses'])
    call('responses/compact',404)
    call()
    g.change('bindings',modelId=model,channelId=cid,upstream='one',capabilityList=['background'],status=400)
    config['secret']='changed'
    g.change('channels',id=cid,**config)
    assert row(api(),'compact')['detected']=='unknown'
    print('PASS discovery, probe diffs, explicit apply, stale revision, transient failures, scoped overrides and binding restrictions')


with tempfile.TemporaryDirectory() as tmp,ThreadingHTTPServer(('127.0.0.1',0),ProbeServer) as http:
    http.busy=False
    http.seen=[]
    threading.Thread(target=http.serve_forever,daemon=True).start()
    try:
        with Gateway(Path(sys.argv[1]).resolve(),Path(tmp),True).run() as g:
            test(g,http)
    finally:
        http.shutdown()
