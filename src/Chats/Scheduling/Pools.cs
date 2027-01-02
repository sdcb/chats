using System.Text.Json;
using System.Diagnostics;

namespace Chats;

record Pool(string Name, long[] Models, long[] Channels, string Mode, int Target, int Limit, int Reserve, int PerUser, int MaxQueue, int WaitSeconds, int Rpm, int MaxQueuedPerUser = 0)
{
    public bool Matches(Running r) => (Models.Length == 0 || Models.Contains(r.Model)) && (Channels.Length == 0 || Channels.Contains(r.Channel));
}
record Waiting(Running Request, string[] Pools, long Since);
sealed partial class Store
{
    public Pool[] Pools() => Read("SELECT config FROM pools ORDER BY name", r => JsonSerializer.Deserialize(r.GetString(0), Wire.Default.Pool)!);
    public void ConfigurePool(Pool p, long actor) => Atomic(() =>
    {
        if (p.Name != Text(p.Name) || p.Mode is not ("off" or "shadow" or "enforce") || p.Target < 1 || p.Limit < p.Target ||
           p.Limit > 100000 || p.Reserve < 0 || p.Reserve >= p.Limit || p.PerUser < 0 || p.PerUser > p.Limit ||
           p.MaxQueuedPerUser < 0 || p.MaxQueuedPerUser > p.MaxQueue || p.MaxQueue is < 0 or > 4096 || p.WaitSeconds is < 0 or > 300 || p.Rpm is < 0 or > 100000 ||
           p.Models == null || p.Channels == null || p.Models.Any(x => Number("SELECT count(*) FROM models WHERE id=$p0", x) == 0) ||
           p.Channels.Any(x => Number("SELECT count(*) FROM channels WHERE id=$p0", x) == 0)) throw new ArgumentException("Invalid pool.");
        Run("INSERT INTO pools VALUES($p0,$p1) ON CONFLICT(name) DO UPDATE SET config=excluded.config", p.Name, JsonSerializer.Serialize(p, Wire.Default.Pool));
        Audit(actor, "pool:" + p.Name, 0);
        return true;
    });
}

static partial class Admission
{
    static readonly List<Waiting> Queue = [];
    static readonly Dictionary<(string, long), Queue<long>> Rates = [];
    static TaskCompletionSource pulse = NewSignal();
    static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    static void Wake() { pulse.TrySetResult(); pulse = NewSignal(); }
    public static Waiting[] Pending() { lock (Gate) return Queue.ToArray(); }

    // All matching pools share the same admission decision. No partial acquisition while waiting.
    public static async Task<bool> EnterAsync(string path, Identity owner, Destination route, Meter meter, CancellationToken ct)
    {
        var r = new Running(meter.Request, owner.UserId, owner.KeyId, route.ModelId, route.ChannelId, Store.Now, meter.Protocol);
        var catalog = Engine.Live.Data;
        var policies = catalog.Policies;
        var pools = catalog.Pools.Where(p => p.Mode != "off" && p.Matches(r)).ToArray();
        List<Decision> events = [];
        var timer = Stopwatch.StartNew();
        Waiting? ticket = null;
        bool admitted = false;
        string outcome = "rejected";
        HashSet<string>? simulated = null;
        long timeout = long.MaxValue;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                Task changed;
                lock (Gate)
                {
                    long now = Store.Now;
                    if (ticket == null && !CheckPolicies(policies, r, events)) break;
                    if (ticket != null && timer.ElapsedMilliseconds >= timeout) { outcome = "timeout"; break; }
                    if (ticket != null && !CheckPolicies(policies, r, [])) break;
                    bool reject = false, wait = false;
                    foreach (var pool in pools)
                    {
                        var active = Active.Values.Where(pool.Matches).ToArray();
                        var others = Queue.Where(t => t.Pools.Contains(pool.Name)).ToArray();
                        int count = active.Length, mine = active.Count(a => a.User == r.User);
                        int users = active.Select(x => x.User).Concat(others.Select(x => x.Request.User)).Append(r.User).Distinct().Count();
                        int share = (pool.Target + users - 1) / users;
                        int max = pool.PerUser == 0 ? pool.Limit : pool.PerUser;
                        bool full = count >= pool.Limit || mine >= max || (mine > 0 && count >= pool.Limit - pool.Reserve) ||
                            (count >= pool.Target && mine >= share);
                        // Prefer the least represented contender. Preserve FIFO among ties.
                        bool ahead = others.TakeWhile(t => t != ticket).Any(t => active.Count(a => a.User == t.Request.User) <= mine)
                            || others.Any(t => active.Count(a => a.User == t.Request.User) < mine);
                        int hitsInWindow = 0;
                        bool rpm = false;
                        if (pool.Rpm > 0 && !meter.Counted.Contains(pool.Name))
                        {
                            if (!Rates.TryGetValue((pool.Name, r.User), out var hits)) Rates[(pool.Name, r.User)] = hits = new();
                            while (hits.TryPeek(out long at) && at <= now - 60) hits.Dequeue();
                            hitsInWindow = hits.Count;
                            rpm = hitsInWindow >= pool.Rpm;
                        }
                        if (!full && !ahead && !rpm) continue;
                        if (ticket == null || pool.Mode == "enforce" && (rpm || !ticket.Pools.Contains(pool.Name))) events.Add(new(now, r.Request, r.User, (rpm ? "rpm:" : "pool:") + pool.Name, 0, pool.Mode, rpm ? hitsInWindow : count, rpm ? pool.Rpm : pool.Limit));
                        if (pool.Mode == "shadow") { (simulated ??= []).Add(pool.Name); continue; }
                        bool joining = ticket == null || !ticket.Pools.Contains(pool.Name);
                        bool userFull = joining && pool.MaxQueuedPerUser > 0 && others.Count(t => t.Request.User == r.User) >= pool.MaxQueuedPerUser;
                        if (rpm || pool.WaitSeconds == 0 || userFull || (joining && others.Length >= pool.MaxQueue))
                        {
                            outcome = rpm ? "rpm" : userFull ? "userFull" : "poolFull";
                            reject = true;
                            break;
                        }
                        if (ticket != null && joining)
                        {
                            ticket = ticket with { Pools = [..ticket.Pools, pool.Name] };
                            Queue[Queue.FindIndex(q => q.Request.Request == r.Request)] = ticket;
                            PoolHistory.Peak(pool, 0, others.Length + 1);
                        }
                        timeout = Math.Min(timeout, 1000L * pool.WaitSeconds);
                        wait = true;
                    }
                    if (reject) break;
                    if (!wait)
                    {
                        foreach (var p in pools)
                            if (p.Rpm > 0 && meter.Counted.Add(p.Name)) Rates[(p.Name, r.User)].Enqueue(now);
                        Active.Add(r.Request, r);
                        meter.Active = Active.Count;
                        meter.Pools = pools;
                        foreach (var p in pools) PoolHistory.Peak(p, Active.Values.Count(p.Matches), 0);
                        admitted = true;
                        break;
                    }
                    if (ticket == null)
                    {
                        // A request waiting on one bottleneck must not block unrelated work in a free pool.
                        ticket = new(r, events.Where(e => e.Mode == "enforce" && e.Scope.StartsWith("pool:", StringComparison.Ordinal)).Select(e => e.Scope[5..]).ToArray(), now);
                        Queue.Add(ticket);
                        foreach (var p in pools.Where(p => ticket.Pools.Contains(p.Name)))
                            PoolHistory.Peak(p, 0, Queue.Count(q => q.Pools.Contains(p.Name)));
                        Journal.Emit(new("queue", "Waiting", Request: r.Request, User: Journal.Clean(owner.Name), Model: meter.ModelName, Channel: Journal.Clean(route.Channel), Protocol: meter.Protocol, Active: Active.Count, ChannelId: route.ChannelId));
                    }
                    changed = pulse.Task;
                }
                try { await changed.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, timeout - timer.ElapsedMilliseconds)), ct); }
                catch (TimeoutException) { outcome = "timeout"; break; }
            }
            return admitted;
        }
        finally
        {
            if (ticket != null)
            {
                meter.QueueMs += timer.ElapsedMilliseconds;
                lock (Gate) { Queue.Remove(ticket); Wake(); }
            }
            foreach (var p in pools)
                PoolHistory.Decide(p, r.User, ct.IsCancellationRequested ? "cancelled" :
                    simulated?.Contains(p.Name) == true ? "shadow" : !admitted ? outcome : ticket == null ? "direct" : "waited",
                    ticket == null ? null : timer.ElapsedMilliseconds);
            if (events.Count > 0)
            {
                foreach (var e in events)
                {
                    var decision = ticket != null && e.Mode == "enforce" ? e with { Mode = admitted ? "queued" : "rejected" } : e;
                    var action = ct.IsCancellationRequested ? "Cancelled" : e.Mode == "shadow" ? "Shadow" : admitted ? "Admitted" : "Rejected";
                    Journal.Emit(new("queue", action + " " + Journal.Clean(e.Scope), ct.IsCancellationRequested ? 499 : !admitted && e.Mode != "shadow" ? 429 : 0, timer.ElapsedMilliseconds, r.Request, Journal.Clean(owner.Name), meter.ModelName, Journal.Clean(route.Channel), meter.Protocol, Wait: meter.QueueMs, Decision: decision, Active: meter.Active, ChannelId: route.ChannelId));
                }
            }
        }
    }
}
