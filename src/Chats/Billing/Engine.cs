using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

namespace Chats;

record Invoice(string State, string Evidence, long Charge, long Expense, long Input, long Output, long Cached, long Written, long Carry, long? Saved);

sealed partial class Store
{
    readonly Dictionary<long, (long Balance, long Carry)> balances = [];
    readonly Dictionary<long, long> budgets = [];
    readonly Dictionary<(string Table, string Column, long Bucket), (long Calls, long Errors, long Input, long Output, long Cost, long Duration)> sums = [];
    bool batching;

    public void CommitBatch(List<BillingWork> batch) => Atomic(() =>
    {
        balances.Clear(); budgets.Clear(); sums.Clear();
        batching = true;
        try
        {
            foreach (var item in batch) item.Apply(this);
            foreach (var (id, value) in balances)
                Run("UPDATE users SET balance=$p0,remainder=$p1 WHERE id=$p2", value.Balance, value.Carry, id);
            foreach (var (id, charge) in budgets)
                Run("UPDATE api_keys SET budget=budget-$p0 WHERE id=$p1 AND budget IS NOT NULL", charge, id);
            foreach (var (k, v) in sums)
                Run($"""
                    INSERT INTO {k.Table} VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)
                    ON CONFLICT({k.Column}) DO UPDATE SET requests=requests+excluded.requests,errors=errors+excluded.errors,
                    input=input+excluded.input,output=output+excluded.output,cost=cost+excluded.cost,duration_ms=duration_ms+excluded.duration_ms
                    """, k.Bucket, v.Calls, v.Errors, v.Input, v.Output, v.Cost, v.Duration);
            return true;
        }
        finally { batching = false; }
    });
}

sealed record BillingWork(Action<Store> Apply, TaskCompletionSource Done, long Created);

sealed partial class Engine : IDisposable
{
    public static Engine Live { get; private set; } = null!;
    public volatile Catalog Data = null!;
    public readonly string Mode;
    public readonly string Path;
    readonly ReaderWriterLockSlim gate = new();
    readonly Channel<BillingWork> queue = System.Threading.Channels.Channel.CreateBounded<BillingWork>(
        new BoundedChannelOptions(8192) { SingleReader = true });
    readonly Task writer;
    readonly ConcurrentDictionary<string, (long Amount, Running Request)> holds = new();
    volatile bool failed, stale, stopping;
    public volatile bool Draining;
    public TaskCompletionSource DrainSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Healthy => !failed && !stale && !writer.IsFaulted;
    public int Depth => queue.Reader.Count;
    public long Commits, Written;
    public long OldestMs => queue.Reader.TryPeek(out var w) ? Environment.TickCount64 - w.Created : 0;

    public Engine(string path, IConfiguration config)
    {
        Path = path;
        Mode = (config["billing:mode"] ?? "balanced").ToLowerInvariant();
        if (Mode is not ("async" or "balanced" or "durable")) throw new ArgumentException("Invalid billing mode.");
        Live = this;
        writer = Task.Run(Write);
    }

    async Task Write()
    {
        using var db = new Store(Path);
        List<BillingWork> batch = new(256);
        while (await queue.Reader.WaitToReadAsync())
        {
            batch.Clear();
            while (batch.Count < 256 && queue.Reader.TryRead(out var item)) batch.Add(item);
            var start = Stopwatch.GetTimestamp();
            for (int attempt = 0; ; attempt++)
            {
                try { db.CommitBatch(batch); break; }
                catch (Exception e)
                {
                    failed = true;
                    Journal.SystemEvent("Billing commit failed " + e.GetType().Name, 500);
                    if (attempt >= 5 && (e is not Microsoft.Data.Sqlite.SqliteException error || error.SqliteErrorCode is not (5 or 6 or 10 or 13 or 19) || stopping))
                    {
                        queue.Writer.TryComplete(e);
                        foreach (var w in batch) w.Done.TrySetException(e);
                        while (queue.Reader.TryRead(out var w)) w.Done.TrySetException(e);
                        throw;
                    }
                    await Task.Delay(50 << Math.Min(5, attempt));
                }
            }
            Perf.Mark("commit", start);
            Interlocked.Add(ref Written, batch.Count);
            Interlocked.Increment(ref Commits);
            failed = false;
            foreach (var work in batch) work.Done.TrySetResult();
        }
    }

    Task Submit(Action<Store> apply)
    {
        var w = new BillingWork(apply, new(TaskCreationOptions.RunContinuationsAsynchronously), Environment.TickCount64);
        if (!queue.Writer.TryWrite(w)) queue.Writer.WriteAsync(w).AsTask().GetAwaiter().GetResult();
        return w.Done.Task;
    }

    public Task Flush() => Submit(_ => { });

    // Serialise changes against admission. Only the writer touches SQLite for inference.
    public T Modify<T>(Func<T> change)
    {
        gate.EnterWriteLock();
        try
        {
            if (Draining) throw new InvalidOperationException("Draining");
            Flush().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            var result = change();
            using var db = new Store(Path);
            try { Data = db.LoadCatalog(); CurrentSite = db.LoadSite(); stale = false; }
            catch { stale = true; throw; }
            return result;
        }
        finally { gate.ExitWriteLock(); }
    }

    public void Modify(Action change) => Modify(() => { change(); return true; });

    public Task<int> Reserve(Identity owner, string model, Destination route, string[] needed, Meter meter)
    {
        gate.EnterReadLock();
        try
        {
            if (Draining || !Healthy || Depth >= 8000) return Task.FromResult(503);
            var catalog = Data;
            if (!catalog.Match(owner, model, needed).Any(x => x.Route == route)) return Task.FromResult(403);
            var user = catalog.Users[owner.UserId];
            var key = owner.KeyId is long id ? catalog.ById[id] : null;
            long hold = Store.Hold(route.Price, meter.Protocol);
            lock (user)
            {
                long delta = hold - holds.GetValueOrDefault(meter.Request).Amount;
                if (hold > 0 && (!user.Unlimited && user.Balance < user.Reserved + delta ||
                    key?.Budget is long budget && budget < key.Reserved + delta)) return Task.FromResult(402);
                holds[meter.Request] = (hold, new Running(meter.Request, owner.UserId, owner.KeyId, route.ModelId, route.ChannelId, Store.Now, meter.Protocol));
                user.Reserved += delta;
                if (key != null) key.Reserved += delta;
                var commit = Submit(db => db.Reserve(owner, model, route, meter));
                return Mode == "durable" ? Wait(commit) : Task.FromResult(0);
            }
        }
        finally { gate.ExitReadLock(); }
        static async Task<int> Wait(Task commit) { await commit; return 0; }
    }

    public Task Settle(Identity owner, string model, Destination route, int status, long elapsed, Meter meter)
    {
        gate.EnterReadLock();
        try
        {
            if (!holds.TryRemove(meter.Request, out var reservation)) return Task.CompletedTask;
            long hold = reservation.Amount;
            if (Draining) return Send(status, elapsed, meter);
            var data = Data;
            var user = data.Users[owner.UserId];
            lock (user)
            {
                var bill = Store.Calculate(route, status, meter, user.Carry);
                user.Carry = bill.Carry;
                user.Balance -= bill.Charge;
                if (bill.State != "pending") user.Reserved -= hold;
                if (owner.KeyId is long id && data.ById.TryGetValue(id, out var key))
                {
                    key.Budget -= bill.Charge;
                    if (bill.State != "pending") key.Reserved -= hold;
                }
                var task = Submit(db => db.Record(owner, model, route, status, elapsed, meter, bill));
                return Mode == "async" ? Task.CompletedTask : task;
            }
        }
        finally { gate.ExitReadLock(); }
    }

    public void Dispose()
    {
        stopping = true;
        queue.Writer.TryComplete();
        writer.GetAwaiter().GetResult();
        gate.Dispose();
    }
}
