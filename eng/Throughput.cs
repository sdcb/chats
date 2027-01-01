#:project ../tests/Infrastructure/Fixtures.csproj
#:property PublishAot=false
using System.Diagnostics;
using Fixtures;
using static Fixtures.Helpers;

if(args is not [var binary,var mode,var sample] || !int.TryParse(sample,out int count) || count<32)
    throw new ArgumentException("dotnet eng/Throughput.cs <exe> <async|balanced|durable> <requests per group>");
using var g=new Gateway(Path.GetFullPath(binary));
g.Env["CHATS_BILLING__MODE"]=mode;

await using var mock=new Upstream();
await mock.Start();
await g.Start();
var model=g.Add("models",("name","Demo"),("inputPrice",1000000),("outputPrice",2000000));
for(int i=0;i<2;i++)
{
    var c=g.Add("channels",("name","mock"+i),("baseUrl",mock.Url));
    g.Manage("bindings",Obj(("modelId",model),("channelId",c),("upstream","actual")));
}
var keys=Enumerable.Range(0,8).Select(i=>g.Key(g.Add("users",("name","User"+i),("unlimited",true)))).ToArray();
using var http=new HttpClient(new SocketsHttpHandler {UseProxy=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(60)};
int total=0;
if(mode=="async" && count>=50000)
{
    int rejected=0;
    using(var blocked=OpenDb(g.Db))
    using(var tx=blocked.BeginTransaction())
    {
        await Parallel.ForEachAsync(Enumerable.Range(0,5000),new ParallelOptions{MaxDegreeOfParallelism=32},async(i,ct)=>{
            using var req=g.Request("/v1/chat/completions",keys[i%8],Obj(("model","Demo"),("stream",true)));
            req.RequestUri=new Uri(new Uri(g.Url),"/v1/chat/completions");
            using var res=await http.SendAsync(req,ct);
            if((int)res.StatusCode==503)Interlocked.Increment(ref rejected);
            else
            {
                res.EnsureSuccessStatusCode();
                Interlocked.Increment(ref total);
            }
        });
        var metrics=g.Call("/api/performance",g.Admin);
        Console.WriteLine($"blocked writer accepted={total} rejected={rejected} queue={metrics.Number("queue")}");
        if(rejected==0 || total==0 || metrics.Number("queue")>8192)throw new InvalidDataException("backpressure");
        tx.Rollback();
    }
    g.Cli("billing","flush");
    if(!g.Command("billing","reconcile").Flag("healthy") ||
       (long)Sql(g.Db,"SELECT count(*) FROM usage_logs")! !=total ||
       (long)Sql(g.Db,"SELECT sum(cost) FROM daily")! !=total*10)
        throw new InvalidDataException("lost queued work");
    Console.WriteLine("PASS backlog recovery");
    return;
}
var body=Obj(("model","Demo"),("stream",true),("messages",new System.Text.Json.Nodes.JsonArray()));
foreach(var c in count>=50000 ? new[]{32} : new[]{1,8,32,128,512})
{
    int n=Math.Max(count,c*3);
    var head=new double[n];
    var elapsed=new double[n];
    foreach(int limit in new[]{32,n})
    {
        var clock=Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0,limit),new ParallelOptions{MaxDegreeOfParallelism=c},async(i,ct)=>{
            using var req=g.Request("/v1/chat/completions",keys[i%8],body);
            req.RequestUri=new Uri(new Uri(g.Url),"/v1/chat/completions");
            long start=Stopwatch.GetTimestamp();
            using var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            res.EnsureSuccessStatusCode();
            head[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var bytes=await res.Content.ReadAsByteArrayAsync(ct);
            elapsed[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(!bytes.SequenceEqual(Upstream.Stream))throw new InvalidDataException();
        });
        double seconds=clock.Elapsed.TotalSeconds;
        total+=limit;
        var stats=g.Call("/api/performance",g.Admin);
        await Until(()=>(long)Sql(g.Db,"select count(*) from requests where state='settled'")! ==total,60);
        if(limit==n)
        {
            Array.Sort(elapsed);
            Console.WriteLine($"{mode} c={c} n={limit} rps={n/seconds:F1} headersMs={head.Average():F3} meanMs={elapsed.Average():F3} p95={elapsed[(int)(n*.95)]:F3} inclDrainRps={n/clock.Elapsed.TotalSeconds:F1} depth={stats.Number("queue")} SQL={stats.Number("inferenceSql")}");
        }
        mock.Seen.Clear();
    }
}
if(!g.Command("billing","reconcile").Flag("healthy") ||
    (long)Sql(g.Db,"select sum(cost) from daily")! !=total*10 ||
    (long)Sql(g.Db,"select sum(requests) from hourly")! !=total ||
    g.Command("status").Number("inferenceSql")!=0)throw new InvalidDataException("reconciliation failed");
Console.WriteLine($"PASS {total} settlements");
