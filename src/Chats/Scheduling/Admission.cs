namespace Chats;

record Policy(string Scope, long Target, int Capacity, string Mode, bool Fair);
record Running(string Request, long User, long? Key, long Model, long Channel, long Started, string Protocol)
{
    public bool Matches(Policy p) => p.Scope switch
    {
        "global" => true,
        "model" => p.Target == Model,
        "channel" => p.Target == Channel,
        "key" => p.Target == Key,
        "user" => p.Target == User,
        _ => false
    };
}
record Decision(long Created, string Request, long User, string Scope, long Target, string Mode, long Active, long Capacity);
record Rank(string Label, long Requests, long Errors, long Input, long Output, long Cached, long Revenue, long Expense, long Latency);
record AuditLine(long Created, long Actor, string Action, long Target);
record Status(long Channel, int Failures, long? LastSuccess, long? LastFailure, int HttpStatus);
record Dashboard(Running[] Active, Policy[] Policies, Decision[] Decisions, Rank[] Users, Rank[] Models, Rank[] Channels,
    Status[] Health, Pending[] Pending, AuditLine[] Audit);

static class Admission
{
    static readonly Lock Gate = new();
    static readonly Dictionary<string, Running> Active = [];
    static readonly Dictionary<long, Status> Health = [];
    // Recent contenders retain a share briefly so a busy client cannot reclaim every free slot.
    static readonly Dictionary<(string, long, long), long> Contenders = [];

    public static bool Enter(Store db, Identity owner, Destination route, Meter meter)
    {
        var current = new Running(meter.Request, owner.UserId, owner.KeyId, route.ModelId, route.ChannelId, Store.Now, meter.Protocol);
        List<Decision> events = [];
        Policy[] policies = db.Policies();
        bool admit;
        lock (Gate)
        {
            Active.Remove(current.Request);
            long now = Store.Now;
            foreach (var pair in Contenders.Where(x => x.Value <= now).ToArray()) Contenders.Remove(pair.Key);
            foreach (var p in policies.Where(current.Matches))
            {
                if (p.Mode == "off") continue;
                var matches = Active.Values.Where(r => r.Matches(p)).ToArray();
                int limit = p.Capacity, count = matches.Length;
                bool blocked = count >= limit;
                if (p.Fair)
                {
                    Contenders[(p.Scope, p.Target, current.User)] = now + 5;
                    int users = Contenders.Keys.Where(k => k.Item1 == p.Scope && k.Item2 == p.Target)
                        .Select(k => k.Item3).Concat(matches.Select(r => r.User)).Distinct().Count();
                    int share = (limit + users - 1) / users;
                    int mine = matches.Count(r => r.User == current.User);
                    if (mine >= share) { blocked = true; limit = share; count = mine; }
                }
                if (blocked) events.Add(new(now, current.Request, current.User, p.Scope, p.Target, p.Mode, count, limit));
            }
            admit = events.All(e => e.Mode != "enforce");
            if (admit) Active.Add(current.Request, current);
        }
        foreach (var e in events) db.Decision(e);
        return admit;
    }
    public static void Exit(string id)
    {
        lock (Gate) Active.Remove(id);
    }
    public static void Observe(long id, int status)
    {
        lock (Gate)
        {
            var previous = Health.GetValueOrDefault(id) ?? new Status(id, 0, null, null, 0);
            if (status == 499) return;
            Health[id] = status is >= 200 and < 400
                ? previous with { Failures = 0, LastSuccess = Store.Now, HttpStatus = status }
                : previous with { Failures = previous.Failures + 1, LastFailure = Store.Now, HttpStatus = status };
        }
    }
    public static Destination[] PreferHealthy(Destination[] routes)
    {
        lock (Gate) return routes.OrderBy(r => Health.TryGetValue(r.ChannelId, out var h) && h.Failures >= 3 &&
            h.LastFailure > Store.Now - 15 && h.HttpStatus is 429 or >= 500 && r.Retry).ToArray();
    }
    public static (Running[], Status[]) Snapshot()
    {
        lock (Gate) return (Active.Values.ToArray(), Health.Values.ToArray());
    }
}

sealed partial class Store
{
    public Policy[] Policies() => Read("SELECT scope,target,capacity,mode,fair FROM policies ORDER BY scope,target",
        r => new Policy(r.GetString(0), r.GetInt64(1), r.GetInt32(2), r.GetString(3), r.GetBoolean(4)));
    public void Decision(Decision d) => Run("""
        INSERT INTO decisions(created,request,user_id,scope,target,mode,active,capacity)
        VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
        """, d.Created, d.Request, d.User, d.Scope, d.Target, d.Mode, d.Active, d.Capacity);
    Result SetPolicy(Change x)
    {
        if (x.Scope is not ("global" or "user" or "key" or "model" or "channel") || x.Mode is not ("off" or "shadow" or "enforce")
            || x.Capacity is < 1 or > 100000 || (x.Scope == "global" ? x.Target != 0 : x.Target <= 0))
            throw new ArgumentException("Invalid concurrency policy.");
        Run("""
            INSERT INTO policies VALUES($p0,$p1,$p2,$p3,$p4)
            ON CONFLICT(scope,target) DO UPDATE SET capacity=excluded.capacity,mode=excluded.mode,fair=excluded.fair
            """, x.Scope, x.Target, x.Capacity, x.Mode, x.Fair);
        return new Result(x.Target);
    }
    Rank[] Ranks(string dimension) => Read($"""
        SELECT {dimension},count(*),sum(l.status>=400),coalesce(sum(l.input),0),coalesce(sum(l.output),0),
            coalesce(sum(r.cached),0),sum(l.cost),coalesce(sum(r.expense),0),cast(avg(l.duration_ms) as integer)
        FROM usage_logs l JOIN users u ON u.id=l.user_id LEFT JOIN requests r ON r.usage_id=l.id
        WHERE l.created>=$p0 GROUP BY 1 ORDER BY 2 DESC LIMIT 50
        """, r => new Rank(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8)), Now - 86400);
    public Dashboard Monitor()
    {
        var (active, health) = Admission.Snapshot();
        return new Dashboard(active, Policies(),
            Read("SELECT created,request,user_id,scope,target,mode,active,capacity FROM decisions ORDER BY id DESC LIMIT 50",
                r => new Decision(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetInt64(4), r.GetString(5), r.GetInt64(6), r.GetInt64(7))),
            Ranks("u.name"), Ranks("l.model"), Ranks("l.channel"), health, PendingRequests(),
            Read("SELECT created,actor,action,target FROM audit ORDER BY id DESC LIMIT 50",
                r => new AuditLine(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3))));
    }
}
