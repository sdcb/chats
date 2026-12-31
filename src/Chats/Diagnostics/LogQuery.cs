using Microsoft.Data.Sqlite;
using System.Text.Json;
namespace Chats;

record LogGroup(string Label, long Count, long Errors, long P50, long P95, long P99, long Peak, long Queued, long Retries);
record LogReport(LogRow[] Rows, bool Available, long Dropped, long Failures, long Pending, long Bytes, int RetentionDays, int MaxMiB);

sealed partial class Journal
{
    static LogRow[] Recent()
    {
        if (current is not { } j) return [];
        long cutoff = DateTimeOffset.UtcNow.AddDays(-j.days).ToUnixTimeMilliseconds();
        lock (j.gate) return j.recent.Where(r => r.Created >= cutoff).ToArray();
    }
    public static AttemptInfo[] AttemptsFor(string file, string request)
    {
        var live = Recent().Where(r => r.Kind == "attempt" && r.Request == request);
        var disk = SafeRead(file, new() { { "kind", "attempt" }, { "request-id", request } });
        return disk.Concat(live).DistinctBy(x => x.Retry).OrderBy(x => x.Retry)
            .Select(r => new AttemptInfo(r.Retry, r.Channel, r.Status, r.Ms)).ToArray();
    }
    public static Decision[] Decisions()
    {
        var live = Recent().Reverse().Where(r => r.Decision != null).Select(r => r.Decision!);
        var disk = current is { } j ? SafeRead(j.file, new() { { "kind", "queue" } }) : [];
        return live.Concat(disk.Where(r => r.Decision != null).Select(r => r.Decision!)).Distinct().OrderByDescending(r => r.Created).Take(50).ToArray();
    }
    static LogRow[] SafeRead(string file, Dictionary<string, string> options)
    {
        try { return File.Exists(file) ? Rows(file, options, 100) : []; }
        catch (Exception) { return []; }
    }
    static long Duration(string value)
    {
        string unit = value.EndsWith("ms", StringComparison.Ordinal) ? "ms" : value.Length > 0 ? value[^1..] : "";
        int multiplier = unit switch { "ms" => 1, "s" => 1000, "m" => 60000, "h" => 3600000, "d" => 86400000, _ => 0 };
        if (multiplier == 0 || !int.TryParse(value[..^unit.Length], out int n) || n < 0) throw new ArgumentException("Use a duration like 250ms, 5s, 30m, 1h or 7d.");
        return (long)n * multiplier;
    }
    static string Filter(SqliteCommand cmd, Dictionary<string, string> options)
    {
        List<string> where = ["1=1"];
        foreach (var (key, v) in options)
        {
            if (v.Length > 256) throw new ArgumentException("Filter too long.");
            var p = "$f" + where.Count;
            object val = v;
            string condition;
            switch (key)
            {
                case "user": case "model": case "kind": condition = key + "=" + p; break;
                case "channel": condition = "(channel=" + p + " OR channel_id=" + p + ")"; break;
                case "request-id": condition = "request=" + p; break;
                case "status" when int.TryParse(v, out int status): condition = "status=" + p; val = status; break;
                case "since": condition = "created>=" + p; val = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Duration(v); break;
                case "slow": condition = "ms>=" + p; val = Duration(v); break;
                case "level": condition = v switch { "error" => "status>=500", "warning" or "warn" => "status>=400 AND status<500", "info" => "status<400", _ => throw new ArgumentException("Invalid level.") }; where.Add(condition); continue;
                default: throw new ArgumentException("Unknown log filter or invalid value.");
            }
            where.Add(condition); cmd.Parameters.AddWithValue(p, val);
        }
        return string.Join(" AND ", where);
    }
    static LogRow[] Rows(string file, Dictionary<string, string> options, int limit, long before = long.MaxValue, long after = -1)
    {
        using var db = Connect(file, true);
        using var cmd = db.CreateCommand();
        var order = after < 0 ? "DESC" : "ASC";
        cmd.CommandText = $"SELECT id,data FROM events WHERE id<$before AND id>$after AND {Filter(cmd, options)} ORDER BY id {order} LIMIT $limit";
        cmd.Parameters.AddWithValue("$before", before); cmd.Parameters.AddWithValue("$after", after); cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        List<LogRow> rows = [];
        while (r.Read()) rows.Add(JsonSerializer.Deserialize(r.GetString(1), Wire.Default.LogRow)! with { Id = r.GetInt64(0) });
        return rows.ToArray();
    }
    public void Map(WebApplication app) => app.MapGet("/api/diagnostics", new RequestDelegate(async ctx =>
    {
        if (Access.Current(ctx)?.Admin != true) throw new UnauthorizedAccessException();
        var filters = ctx.Request.Query.ToDictionary(x => x.Key, x => x.Value.ToString());
        long before = long.MaxValue;
        if (filters.Remove("before", out var cursor) && !long.TryParse(cursor, out before)) throw new ArgumentException("Invalid cursor.");
        LogRow[] rows = [];
        long size = 0;
        bool ok = available;
        try
        {
            if (ok)
            {
                rows = Rows(file, filters, 100, before);
                size = new FileInfo(file).Length;
                var wal = new FileInfo(file + "-wal"); if (wal.Exists) size += wal.Length;
            }
        }
        catch (Exception e) when (e is IOException or SqliteException or JsonException or UnauthorizedAccessException) { ok = false; }
        await ctx.Response.WriteAsJsonAsync(new LogReport(rows, ok, Interlocked.Read(ref dropped), Interlocked.Read(ref failures), buffer.Reader.Count, size, days, maxMiB), Wire.Default.LogReport);
    }));
    static LogGroup[] Group(string file, Dictionary<string, string> options, string mode, string group)
    {
        using var db = Connect(file, true);
        using var cmd = db.CreateCommand();
        var label = group switch { "user" or "channel" or "model" or "kind" or "status" => group, "all" => "'all'", _ => throw new ArgumentException("Group by user, model, channel, status or kind.") };
        string scope = options.ContainsKey("kind") ? "1=1" : mode == "stats" ? "kind IN ('inference','http')" : "kind='inference'";
        if (mode == "errors") scope = "status>=400 AND kind IN ('inference','http')";
        cmd.CommandText = $"""
          WITH ranked AS (
           SELECT cast({label} AS TEXT) label,status,ms,
             row_number() OVER(PARTITION BY {label} ORDER BY ms) rn,
             count(*) OVER(PARTITION BY {label}) n,
             json_extract(data,'$.active') active,json_extract(data,'$.wait') wait,json_extract(data,'$.retry') retry
           FROM events WHERE {scope} AND {Filter(cmd, options)})
          SELECT label,count(*),sum(status>=400),max(ms) FILTER(WHERE rn=(n*50+99)/100),
           max(ms) FILTER(WHERE rn=(n*95+99)/100),max(ms) FILTER(WHERE rn=(n*99+99)/100),
           max(active),sum(wait>0),sum(retry) FROM ranked GROUP BY label ORDER BY count(*) DESC,label LIMIT 100
          """;
        using var r = cmd.ExecuteReader();
        List<LogGroup> groups = [];
        while (r.Read()) groups.Add(new(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8)));
        return groups.ToArray();
    }
    public static void Cli(string gateway, string[] args)
    {
        string file = FileName(gateway);
        if (!File.Exists(file)) throw new InvalidDataException("No logs.db in this data directory.");
        string mode = "list", group = "all", format = "text";
        bool follow = false;
        int limit = 50, i = 0;
        var filters = new Dictionary<string, string>();
        string Next() => i < args.Length ? args[i++] : throw new ArgumentException("Missing argument.");
        if (args.Length > 0 && !args[0].StartsWith('-')) mode = Next();
        if (mode == "top")
        {
            mode = Next();
            group = mode switch { "users" => "user", "errors" => "status", _ => throw new ArgumentException("Use top users or top errors.") };
        }
        if (mode == "export") { format = "jsonl"; limit = int.MaxValue; }
        while (i < args.Length)
        {
            var key = Next();
            switch (key)
            {
                case "-f": case "--follow": follow = true; break;
                case "--json": format = "json"; break;
                case "--format": format = Next(); break;
                case "--group-by": group = Next(); break;
                case "--limit": if (!int.TryParse(Next(), out limit) || limit < 1 || limit > 100000) throw new ArgumentException("Invalid limit."); break;
                default: if (!key.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException("Invalid option."); filters[key[2..]] = Next(); break;
            }
        }
        if (format is not ("text" or "json" or "jsonl")) throw new ArgumentException("Use text, json or jsonl.");
        if (mode is "stats" or "users" or "errors" or "latency" or "concurrency")
        {
            var groups = Group(file, filters, mode, group).Take(limit).ToArray();
            if (format == "json") Console.WriteLine(JsonSerializer.Serialize(groups, Wire.Default.LogGroupArray));
            else foreach (var g in groups) Console.WriteLine(format == "jsonl" ? JsonSerializer.Serialize(g, Wire.Default.LogGroup) : $"{g.Label} count={g.Count} errors={g.Errors} p50={g.P50}ms p95={g.P95}ms p99={g.P99}ms peak={g.Peak} queued={g.Queued} retries={g.Retries}");
            return;
        }
        if (mode is not ("list" or "export")) throw new ArgumentException("Unknown logs command.");
        void Print(LogRow r) => Console.WriteLine(format == "text" ? $"{DateTimeOffset.FromUnixTimeMilliseconds(r.Created).ToLocalTime():yyyy-MM-dd HH:mm:ss.fff} {r.Level} {r.Line(true)}" : JsonSerializer.Serialize(r, Wire.Default.LogRow));
        if (mode == "export")
        {
            long cursor = 0, upper;
            using (var db = Connect(file, true)) upper = Scalar(db, "SELECT coalesce(max(id),0)+1 FROM events");
            if (format == "json") Console.Write("[");
            while (limit > 0)
            {
                var page = Rows(file, filters, Math.Min(limit, 512), upper, cursor);
                if (page.Length == 0) break;
                foreach (var r in page) { if (format == "json" && cursor > 0) Console.Write(","); Print(r); cursor = r.Id; }
                limit -= page.Length;
            }
            if (format == "json") Console.WriteLine("]");
            return;
        }
        var first = Rows(file, filters, limit);
        if (!follow && format == "json") { Console.WriteLine(JsonSerializer.Serialize(first, Wire.Default.LogRowArray)); return; }
        foreach (var r in follow ? first.Reverse() : first) Print(r);
        if (!follow) return;
        long last = first.FirstOrDefault()?.Id ?? 0;
        while (true)
        {
            var page = Rows(file, filters, 512, after: last);
            foreach (var r in page) { Print(r); last = r.Id; }
            if (page.Length < 512) Thread.Sleep(350);
        }
    }
}
