#:project ../tests/Infrastructure/Fixtures.csproj
#:property PublishAot=false
using Fixtures;
using static Fixtures.Helpers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Net.WebSockets;

if(args is not [var binary,var times] || !int.TryParse(times,out int count) || count<1)
    throw new ArgumentException("dotnet eng/Takeover.cs <exe> <rounds>");
using var g=new Gateway(Path.GetFullPath(binary));
await using var mock=new Upstream();
await mock.Start();
await g.Start();
var channel=g.Add("channels",("name","mock"),("baseUrl",mock.Url));
var model=g.Add("models",("name","Demo"),("inputPrice",1000000),("outputPrice",2000000));
g.Manage("bindings",Obj(("modelId",model),("channelId",channel),("upstream","actual")));
var key=g.Key(g.Add("users",("name","local")));
g.Cli("users","credit","local","1000000");
const string chat="/v1/chat/completions";
var port=new Uri(g.Url).Port;
int passed=0,failed=0;
using var stop=new CancellationTokenSource();
async Task Traffic()
{
    while(!stop.IsCancellationRequested)
    {
        try
        {
            using var client=new TcpClient();
            using var ct=new CancellationTokenSource(10000);
            await client.ConnectAsync("127.0.0.1",port,ct.Token);
            var stream=client.GetStream();
            await stream.WriteAsync("GET /health/live HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"u8.ToArray(),ct.Token);
            using var reader=new StreamReader(stream);
            var msg=await reader.ReadToEndAsync(ct.Token);
            if(!msg.StartsWith("HTTP/1.1 200")||!msg.Contains("live"))throw new InvalidDataException();
            Interlocked.Increment(ref passed);
        }
        catch(Exception e){if(Interlocked.Increment(ref failed)<4)Console.Error.WriteLine(e.GetType().Name);}
        await Task.Delay(3);
    }
}
var background=Enumerable.Range(0,3).Select(_=>Traffic()).ToArray();
var previous=g.Server;
var watch=Stopwatch.StartNew();
long pid=g.Command("status").Number("pid");
Child? launching=null;
try
{
    for(int i=1;i<=count;i++)
    {
        using var ws=new ClientWebSocket();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        ws.Options.SetRequestHeader("Authorization","Bearer "+key);
        await ws.ConnectAsync(new Uri(g.Url.Replace("http:","ws:")+"/v1/responses"),deadline.Token);
        mock.Resume=Upstream.Signal();
        using var old=g.Open(chat,key,Obj(("model","Demo"),("stream",true),("mode","pause")));
        launching=g.Launch("serve","--take-over");
        await Until(()=>launching.Exited||launching.Lines.Any(x=>x.Contains("Now listening")),5);
        if(launching.Exited) throw new Exception("startup failure");
        var close=await ws.ReceiveAsync(new ArraySegment<byte>(new byte[256]),deadline.Token);
        if(close.CloseStatus!=(WebSocketCloseStatus)1012)throw new Exception("missing WS restart");
        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",deadline.Token);
        if(!(await g.Fetch(chat,key,Obj(("model","Demo")))).SequenceEqual(Upstream.Ok)) throw new Exception("bad new response");
        mock.Resume.TrySetResult();
        if(!Gateway.Read(old).SequenceEqual(Upstream.Stream))throw new Exception("broken old stream");
        await Until(()=>launching.Exited||previous.Exited,30);
        if((long)Sql(g.Db,"SELECT balance FROM users WHERE name='local'")! !=1000000-30*i ||
           (long)Sql(g.Db,"SELECT count(*) FROM handoff")! !=0)throw new Exception("handoff accounting failed");
        if(launching.Exited||previous.Finish().ExitCode!=0)throw new Exception("handover failure");
        if(previous!=g.Server)previous.Dispose();
        previous=launching;
        launching=null;
        var next=g.Command("status").Number("pid");
        if(next==pid)throw new Exception("same owner");
        pid=next;
        if(i%10==0)Console.WriteLine($"round={i} requests={passed} failed={failed} elapsed={watch.Elapsed}");
    }
}
finally
{
    stop.Cancel();await Task.WhenAll(background);
    launching?.Dispose();
    if(previous!=g.Server)previous.Dispose();
}
if(!g.Command("billing","reconcile").Flag("healthy"))throw new Exception("mismatched ledger");
if(failed!=0)throw new Exception("dropped requests");
Console.WriteLine($"PASS rounds={count} requests={passed} failed={failed}");
