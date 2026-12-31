#:project ../tests/Infrastructure/Fixtures.csproj
#:property PublishAot=false

using System.Diagnostics;
using System.Text.Json.Nodes;
using Fixtures;
using static Fixtures.Helpers;

if (args is not [var binary])
{
    Console.Error.WriteLine("dotnet eng/Load.cs <published Chats executable>");
    return 2;
}
using var g = new Gateway(Path.GetFullPath(binary));
await using var mock = new Upstream();
await mock.Start();
await g.Start();
var channel = g.Add("channels", ("name", "Local"), ("baseUrl", mock.Url));
var model = g.Add("models", ("name", "Demo"), ("inputPrice", 1000000), ("outputPrice", 2000000));
g.Manage("bindings", Obj(("modelId", model), ("channelId", channel), ("upstream", "actual")));
var keys = new List<string>();
for (int i = 0; i < 8; i++)
{
    long user = g.Add("users", ("name", "local" + i));
    g.Manage("credit", Obj(("userId", user), ("amount", 1000000)));
    keys.Add(g.Key(user));
}
foreach (int workers in new[] { 8, 16, 32 })
{
    var times = new double[320];
    var timer = Stopwatch.StartNew();
    await Parallel.ForEachAsync(Enumerable.Range(0, times.Length), new ParallelOptions { MaxDegreeOfParallelism = workers }, async (i, _) =>
    {
        long start = Stopwatch.GetTimestamp();
        bool stream = i % 2 != 0;
        var body = Obj(("model", "Demo"), ("stream", stream), ("messages", new JsonArray()));
        var bytes = await g.Fetch("/v1/chat/completions", keys[i % keys.Count], body);
        if (!bytes.SequenceEqual(stream ? Upstream.Stream : Upstream.Ok)) throw new InvalidDataException("Response mismatch");
        times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    });
    timer.Stop();
    Array.Sort(times);
    Console.WriteLine($"{workers} clients, {times.Length / timer.Elapsed.TotalSeconds:F1} req/s, median {(times[159] + times[160]) / 2:F1} ms, p95 {times[303]:F1} ms, max {times[^1]:F1} ms");
}
var report = g.Command("billing", "reconcile");
if (!report.Flag("healthy") || report.Number("pending") != 0 || report.Number("missingUsage") != 0 ||
    (long)Sql(g.Db, "select count(*) from requests where state='settled'")! != 960 ||
    (long)Sql(g.Db, "select sum(cost) from daily")! != 480 * (20 + 10))
    throw new InvalidDataException("Settlement or daily totals mismatch");
string journal = Path.Combine(g.Data, "logs.db");
await Until(() => (long)Sql(journal, "select count(*) from (select kind from events where kind in ('attempt','inference') group by kind having count(*)=960)")! == 2);
var billing = Read(g.Db, "select r.request,l.cost from requests r join usage_logs l on r.usage_id=l.id");
var events = Read(journal, "select request,json_extract(data,'$.cost') from events where kind='inference'");
var attempts = Read(journal, "select request,0 from events where kind='attempt'");
if (!billing.OrderBy(x => x.Key).SequenceEqual(events.OrderBy(x => x.Key)) ||
    !events.Keys.ToHashSet().SetEquals(attempts.Keys) || g.Call("/api/diagnostics", g.Admin).Number("dropped") != 0)
    throw new InvalidDataException("Missing events or cost mismatch");
Console.WriteLine("PASS 960 settlements, inference summaries and attempts match with zero dropped events.");
return 0;

static Dictionary<string, long> Read(string file, string sql)
{
    using var db = OpenDb(file);
    using var cmd = db.CreateCommand();
    cmd.CommandText = sql;
    using var reader = cmd.ExecuteReader();
    var rows = new Dictionary<string, long>();
    while (reader.Read()) rows.Add(reader.GetString(0), reader.GetInt64(1));
    return rows;
}
