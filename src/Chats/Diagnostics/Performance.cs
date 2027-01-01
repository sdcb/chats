using System.Diagnostics;
using System.Text.Json.Nodes;
namespace Chats;

static class Perf
{
    static readonly Dictionary<string, Histogram> timings = new[] { "auth", "routing", "admission", "reservation", "upstreamHeaders", "settlement", "commit" }
        .ToDictionary(k => k, _ => new Histogram());
    public static void Mark(string name, long start) => timings[name].Add(Stopwatch.GetElapsedTime(start).Ticks);
    public static readonly AsyncLocal<bool> Inference = new();
    public static long Commands;
    public static JsonObject Report()
    {
        var engine = Engine.Live;
        var data = engine.Data;
        var wal = new FileInfo(engine.Path + "-wal");
        var disk = DriveInfo.GetDrives().Where(d => d.IsReady && engine.Path.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => d.Name.Length).FirstOrDefault();
        var stages = new JsonObject();
        foreach (var (name, hist) in timings) stages[name] = hist.Report();
        return new JsonObject
        {
            ["online"] = true,
            ["pid"] = Environment.ProcessId,
            ["mode"] = engine.Mode,
            ["healthy"] = engine.Healthy,
            ["draining"] = engine.Draining,
            ["users"] = data.Users.Count,
            ["keys"] = data.Keys.Count,
            ["models"] = data.Routes.Count,
            ["walBytes"] = wal.Exists ? wal.Length : 0,
            ["diskFree"] = disk?.AvailableFreeSpace ?? 0,
            ["managedBytes"] = GC.GetTotalMemory(false),
            ["queue"] = engine.Depth,
            ["oldestMs"] = engine.OldestMs,
            ["commits"] = engine.Commits,
            ["writes"] = engine.Written,
            ["inferenceSql"] = Commands,
            ["active"] = Admission.Snapshot().Item1.Length,
            ["stages"] = stages
        };
    }

    sealed class Histogram
    {
        readonly long[] samples = new long[4096];
        long count;
        public void Add(long ticks) { lock (samples) samples[count++ % samples.Length] = ticks; }
        public JsonObject Report()
        {
            long[] copy;
            long n;
            lock (samples) { n = count; copy = samples[..(int)Math.Min(n, samples.Length)]; }
            Array.Sort(copy);
            double P(int p) => copy.Length == 0 ? 0 : copy[(copy.Length * p - 1) / 100] / 10000d;
            return new JsonObject { ["count"] = n, ["avgMs"] = copy.Length == 0 ? 0 : copy.Average() / 10000, ["p50Ms"] = P(50), ["p95Ms"] = P(95), ["p99Ms"] = P(99) };
        }
    }
}
