namespace Chats;

record UsageRow(long Id, long Created, string User, string Model, string? Channel, int Status, long Duration, long? Ttft, long? Input, long? Output, long Cost,
    bool Stream, string? Reference, string? Protocol, long Cached, long Written, long? Saved, long? Source, string? Key, long? Token, string? State, long? Retries, long? Queue, PublicPrice? Price);
record Bill(long Id, long Created, string User, long Delta, long Balance, string Reason, long? Usage, string? Model);
record Summary(string Label, long Calls, long Errors, long Input, long Output, long Hits, long Writes, long Cost, long Saved, long Known, long Latency, long Samples, long Decode, long Generated);
record PublicPrice(long Input, long Output, long Read, long Write, long Fee);
record Product(string Name, string? Display, int Context, string[] Capabilities, PublicPrice[] Prices, string? Description = null);

static class Workspace
{
    public static void Map(WebApplication app, string path)
    {
        app.MapGet("/api/catalog", new RequestDelegate(async ctx =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            await ctx.Response.WriteAsJsonAsync(Engine.Live.Data.Published, Wire.Default.ProductArray);
        }));
        app.MapGet("/api/workspace/{view}", new RequestDelegate(async ctx =>
        {
            var caller = Access.Current(ctx)!;
            using var db = new Store(path, true);
            var view = ctx.Request.RouteValues["view"]!.ToString();
            if (view == "catalog")
            {
                await ctx.Response.WriteAsJsonAsync(db.Catalog(caller.UserId), Wire.Default.ProductArray);
                return;
            }
            var query = new WorkspaceQuery(caller, ctx.Request.Query, view!);
            switch (view)
            {
                case "logs": await ctx.Response.WriteAsJsonAsync(db.UsagePage(query), Wire.Default.UsageRowArray); break;
                case "ledger": await ctx.Response.WriteAsJsonAsync(db.Bills(query), Wire.Default.BillArray); break;
                case "stats": await ctx.Response.WriteAsJsonAsync(db.Summaries(query), Wire.Default.SummaryArray); break;
                default: throw new KeyNotFoundException();
            }
        }));
    }
}

sealed class WorkspaceQuery
{
    public readonly bool Global;
    public readonly string Where, Group;
    public readonly string? DateFormat;
    public readonly object?[] Args;
    public WorkspaceQuery(Identity caller, IQueryCollection q, string view)
    {
        Global = q["scope"] == "all";
        if (!caller.Admin && (Global || q.ContainsKey("user") || q.ContainsKey("channel"))) throw new UnauthorizedAccessException();
        bool stats = view == "stats", ledger = view == "ledger";
        string owner = stats ? "l.owner" : "l.user_id", time = stats ? "l.bucket" : "l.created", token = stats ? "l.token" : "l.key_id";
        List<object?> args = [];
        List<string> conditions = [];
        string Bind(object value) { args.Add(value); return "$p" + (args.Count - 1); }
        string Get(string name) => q[name].ToString();
        long Long(string name, long fallback = 0) => Get(name) == "" ? fallback : long.TryParse(Get(name), out long v) ? v : throw new ArgumentException("Invalid numeric filter.");
        if (!Global) conditions.Add(owner + "=" + Bind(caller.UserId));
        else if (Get("user") != "") conditions.Add(owner + "=" + Bind(Long("user")));
        if (Get("from") != "" || stats) conditions.Add(time + ">=" + Bind(Long("from", Store.Now - 30 * 86400)));
        if (Get("until") != "") conditions.Add(time + "<" + Bind(Long("until")));
        if (!stats && Get("before") != "") conditions.Add("(l.created,l.id)<(" + Bind(Long("before")) + "," + Bind(Long("id")) + ")");
        if (!ledger)
        {
            if (Get("key") != "") conditions.Add(token + "=" + Bind(Long("key")));
            if (Get("model") != "") conditions.Add("l.model=" + Bind(Get("model")));
            if (Global && Get("channel") != "") conditions.Add("l.channel=" + Bind(Get("channel")));
            if (Get("protocol") != "") conditions.Add("l.kind=" + Bind(Get("protocol")));
            if (!stats)
            {
                if (Get("request") != "") conditions.Add("l.reference=" + Bind(Get("request")));
                if (Get("status") == "ok") conditions.Add("l.status<400");
                if (Get("status") == "error") conditions.Add("l.status>=400");
            }
        }
        Group = stats ? Get("group") switch
        {
            "model" => "l.model",
            "key" when Global => "CASE WHEN l.token=0 THEN '—' ELSE '#'||l.token END",
            "key" => "CASE WHEN l.token=0 THEN '—' ELSE coalesce(k.name,'')||' #'||l.token END",
            "user" when Global => "u.name",
            "channel" when Global => "l.channel",
            "user" or "channel" => throw new UnauthorizedAccessException(),
            _ => "local_bucket(l.bucket)"
        } : "";
        if (Group == "local_bucket(l.bucket)")
            DateFormat = Get("group") switch { "hour" => "yyyy-MM-dd HH:00", "month" => "yyyy-MM", _ => "yyyy-MM-dd" };
        Where = conditions.Count == 0 ? "1" : string.Join(" AND ", conditions);
        Args = args.ToArray();
    }
}

sealed partial class Store
{
    public void RebuildStats() => Atomic(() =>
    {
        if(Number("SELECT count(*) FROM preferences WHERE name='pruned'")!=0)
            throw new InvalidDataException("Full stats rebuild needs an unpruned backup.");
        Run("""
            DELETE FROM activity;
            INSERT INTO activity SELECT * FROM activity_totals;
            DELETE FROM hourly;
            INSERT INTO hourly SELECT created/3600*3600,count(*),sum(status>=400),sum(coalesce(input,0)),sum(coalesce(output,0)),sum(cost),sum(duration_ms) FROM usage_logs GROUP BY 1;
            DELETE FROM daily;
            INSERT INTO daily SELECT hour/86400*86400,sum(requests),sum(errors),sum(input),sum(output),sum(cost),sum(duration_ms) FROM hourly GROUP BY 1;
            """);
        return true;
    });

    static PublicPrice? PublicRates(Rates? rate) => rate == null ? null : new(rate.Input ?? 0, rate.Output ?? 0, rate.Read ?? rate.Input ?? 0, rate.Write ?? rate.Input ?? 0, rate.Fee);

    public Product[] Catalog(long user) => Models(user).Data.Select(m =>
    {
        var info = Read("SELECT display,context FROM models WHERE name=$p0", r => (Display: Str(r, 0), Context: r.GetInt32(1)), m.Id).Single();
        return new Product(m.Id, info.Display, info.Context, m.Capabilities, Resolve(m.Id, user, []).Select(d => PublicRates(d.Price)!).Distinct().ToArray());
    }).ToArray();

    public UsageRow[] UsagePage(WorkspaceQuery q) => Read($"""
        SELECT l.id,l.created,u.name,l.model,l.channel,l.status,l.duration_ms,l.ttft_ms,l.input,l.output,l.cost,l.stream,
        l.reference,l.kind,l.hits,l.writes,l.saved,l.source_id,{(q.Global ? "NULL" : "k.name")},coalesce(l.key_id,l.retired_key),r.state,r.retries,r.queue_ms,r.pricing
        FROM usage_logs l JOIN users u ON u.id=l.user_id LEFT JOIN api_keys k ON k.id=l.key_id AND k.user_id=l.user_id
        LEFT JOIN requests r ON r.usage_id=l.id WHERE {q.Where} ORDER BY l.created DESC,l.id DESC LIMIT 51
        """, r => new UsageRow(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), q.Global ? r.GetString(4) : null, r.GetInt32(5),
        r.GetInt64(6), Optional(r, 7), Optional(r, 8), Optional(r, 9), r.GetInt64(10), r.GetBoolean(11), Str(r, 12), Str(r, 13), r.GetInt64(14), r.GetInt64(15),
        Optional(r, 16), Optional(r, 17), Str(r, 18), Optional(r, 19), Str(r, 20), q.Global ? Optional(r, 21) : null, q.Global ? Optional(r, 22) : null, PublicRates(Rates.Parse(Str(r, 23)))), q.Args);

    public Bill[] Bills(WorkspaceQuery q) => Read($"""
        SELECT l.id,l.created,u.name,l.delta,l.balance,l.reason,l.usage_id,a.model
        FROM ledger l JOIN users u ON u.id=l.user_id LEFT JOIN usage_logs a ON a.id=l.usage_id
        WHERE {q.Where} ORDER BY l.created DESC,l.id DESC LIMIT 51
        """, r => new Bill(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5), Optional(r, 6), Str(r, 7)), q.Args);

    public Summary[] Summaries(WorkspaceQuery q)
    {
        // Windows system SQLite can return NULL for the localtime modifier.
        if (q.DateFormat is string format)
            db.CreateFunction<long, string>("local_bucket", seconds =>
                DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString(format, System.Globalization.CultureInfo.InvariantCulture));
        return Read($"""
        SELECT {q.Group},sum(calls),sum(errors),sum(input),sum(output),sum(hits),sum(writes),sum(cost),sum(saved),sum(known),
        sum(latency),sum(samples),sum(decode_ms),sum(generated) FROM activity l JOIN users u ON u.id=l.owner
        LEFT JOIN api_keys k ON k.id=l.token AND k.user_id=l.owner WHERE {q.Where} GROUP BY 1 ORDER BY 1
        """, r => new Summary(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6),
        r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10), r.GetInt64(11), r.GetInt64(12), r.GetInt64(13)), q.Args);
    }
}
