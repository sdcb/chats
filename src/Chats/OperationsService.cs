using System.Text.Json;

namespace Chats;

record Metrics(int Samples, long? P50, long? P95, long? P99, double? DecodeTps, long Retries, long WaitingMs);
record AttemptInfo(long Number, string Channel, int Status, long Elapsed);
sealed partial class Store
{
    public Metrics Statistics()
    {
        var data = Read("""
            SELECT l.ttft_ms,l.duration_ms,l.output,r.retries,r.queue_ms,l.stream FROM usage_logs l
            JOIN requests r ON r.usage_id=l.id WHERE l.created>=$p0 ORDER BY l.id DESC LIMIT 10000
            """, r => (first: Optional(r, 0), duration: r.GetInt64(1), tokens: Optional(r, 2), retries: r.GetInt64(3), wait: r.GetInt64(4), stream: r.GetBoolean(5)), Now - 86400);
        var first = data.Where(x => x.first != null).Select(x => x.first!.Value).Order().ToArray();
        long? P(int percentile) => first.Length == 0 ? null : first[(first.Length * percentile - 1) / 100];
        var decode = data.Where(x => x.stream && x.tokens > 1 && x.duration > x.first).ToArray();
        return new(first.Length, P(50), P(95), P(99), decode.Length == 0 ? null :
            Math.Round(decode.Sum(x => x.tokens!.Value - 1) * 1000d / decode.Sum(x => x.duration - x.first!.Value), 2),
            data.Sum(x => x.retries), data.Sum(x => x.wait));
    }

    public AttemptInfo[] Attempts(string id)
    {
        var found = Journal.AttemptsFor(Journal.FileName(db.DataSource), id);
        if (found.Length > 0) return found;
        return Read("SELECT attempt,channel,status,elapsed FROM attempts WHERE request=$p0 ORDER BY attempt",
        r => new AttemptInfo(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3)), id);
    }

    // Retain financial records and receipts even when transient diagnostics expire.
    public int Prune(int days) => Atomic(() =>
    {
        long before = Now - 86400L * days;
        int removed = Run("DELETE FROM decisions WHERE created<$p0", before);
        removed += Run("DELETE FROM attempts WHERE request IN (SELECT request FROM requests WHERE created<$p0 AND state IN ('settled','released'))", before);
        removed += Run("DELETE FROM sessions WHERE expires<=unixepoch()");
        return removed;
    });
}

sealed class OperationsService(string path, IConfiguration config, HttpClient client) : BackgroundService
{
    readonly int interval = Option(config, "healthIntervalSeconds", 30, 5, 3600);
    readonly int retention = Option(config, "diagnosticRetentionDays", 0, 1, 3650);
    readonly int usage = Option(config, "usageRetentionDays", 90, 1, 36500);
    readonly int hourly = Option(config, "hourlyRetentionDays", 365, 1, 36500);
    readonly int backup = Option(config, "backupIntervalMinutes", 0, 1, 525600);
    readonly int keep = Option(config, "backupKeep", 7, 1, 365);
    protected override Task ExecuteAsync(CancellationToken stop) => Task.WhenAll(
        Repeat(interval, Probe, stop),
        Repeat(backup > 0 ? backup * 60 : 0, Snapshot, stop),
        Repeat(3600, Prune, stop),
        Cleanup(stop));

    async Task Cleanup(CancellationToken stop)
    {
        // Allow time after first import to inspect retention settings before the first sweep.
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while(await timer.WaitForNextTickAsync(stop))
        {
            try
            {
                using var db = new Store(path);
                db.Retain(usage,hourly,true);
            }
            catch(Exception e){ Journal.SystemEvent("Retention failed "+e.GetType().Name,500); }
        }
    }

    async Task Repeat(int seconds, Func<CancellationToken, Task> work, CancellationToken stop)
    {
        if (seconds == 0) return;
        // Independent schedules keep a slow backup or failed cleanup from disabling health checks.
        await Task.Yield();
        while (!stop.IsCancellationRequested)
        {
            try { await work(stop); }
            catch (Exception e) when (!stop.IsCancellationRequested)
            { Journal.SystemEvent("Maintenance failed " + e.GetType().Name, 500); }
            for (int remaining = seconds; remaining > 0; remaining -= 86400)
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(86400, remaining)), stop);
        }
    }

    async Task Probe(CancellationToken stop)
    {
        using var db = new Store(path);
        foreach (var target in db.Targets())
        {
            var result = await Diagnostics.Check(target, "health", client, stop);
            db.ProbeResult(result);
            if (result.Status >= 400) Journal.Emit(new("system", "Health probe failed", result.Status, result.Latency, ChannelId: target.Id));
            Circuits.Result(target.Id, "health", result.Status is >= 200 and < 300 ? 200 : 503, Math.Max(15, interval + 5));
        }
    }

    Task Snapshot(CancellationToken stop)
    {
        Operations.CreatePair(path, Path.Combine(Path.GetDirectoryName(path)!, "snapshots"), keep);
        Journal.SystemEvent("Verified both database snapshots");
        return Task.CompletedTask;
    }

    Task Prune(CancellationToken stop)
    {
        using var db = new Store(path);
        if (retention>0) Journal.SystemEvent($"Removed {db.Prune(retention)} expired legacy records");
        return Task.CompletedTask;
    }
    static int Option(IConfiguration config, string key, int fallback, int min, int max)
    {
        if (config[key] == null) return fallback;
        if (int.TryParse(config[key], out int n) && (n == 0 && fallback == 0 || n >= min && n <= max)) return n;
        throw new ArgumentException("Invalid " + key);
    }
}
