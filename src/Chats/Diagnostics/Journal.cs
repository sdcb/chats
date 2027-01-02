using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Chats;

// Only typed, allowlisted metadata may enter the journal. No headers, bodies, query strings or exception messages.
record LogRow(string Kind, string Event, int Status = 0, long Ms = 0, string Request = "", string User = "", string Model = "", string Channel = "", string Protocol = "", long? Ttft = null, long? Input = null, long? Output = null, long Cached = 0, long? Cost = null, long Retry = 0, long Wait = 0, Decision? Decision = null, int Active = 0, long ChannelId = 0)
{
    public long Created { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long Id { get; init; }
    public string Level => Status >= 500 ? "error" : Status >= 400 ? "warning" : "info";
    public double? Tps => Ttft.HasValue && Ms > Ttft && Output > 1 ? Math.Round((Output.Value - 1) * 1000d / (Ms - Ttft.Value), 1) : null;
    public string Line(bool detail)
    {
        var label = $"{Kind} {Event} {(Status == 0 ? "" : Status)} {Ms}ms {User} {Model}" + (Channel == "" ? "" : " → " + Channel);
        if (Request != "") label += " id=" + Request;
        if (Decision != null) label += $" {Decision.Active}/{Decision.Capacity} wait_ms={Wait}";
        if (detail && Kind == "inference") label += $" in={Input} cached={Cached} out={Output} ttft_ms={Ttft} tps={Tps} wait_ms={Wait} retries={Retry} cost_micro={Cost}";
        return label.Trim();
    }
}

sealed partial class Journal : IAsyncDisposable
{
    static Journal? current;
    readonly Channel<LogRow> buffer;
    readonly ILogger logger;
    readonly string file;
    readonly int days, errorDays, debugDays, maxMiB;
    readonly bool detailed, structured;
    readonly Task worker;
    long dropped, failures;
    volatile bool available;
    readonly Lock gate = new();
    readonly Queue<LogRow> recent = new();
    public static string FileName(string gateway) => Path.Combine(Path.GetDirectoryName(gateway)!, "logs.db");
    public Journal(string path, IConfiguration config, ILogger logger)
    {
        this.logger = logger;
        file = FileName(path);
        int Option(string key, int fallback, int min, int max) => config[key] == null ? fallback :
            int.TryParse(config[key], out var value) && value >= min && value <= max ? value : throw new ArgumentException("Invalid " + key);
        days = Option("logRetentionDays", 7, 1, 3650);
        errorDays = Option("errorRetentionDays", 30, 1, 3650);
        debugDays = Option("debugRetentionDays", 3, 1, 3650);
        maxMiB = Option("logMaxMiB", 2048, 1, 1048576);
        structured = string.Equals(config["log_format"] ?? config["logFormat"], "json", StringComparison.OrdinalIgnoreCase);
        detailed = bool.TryParse(config["logDetailed"], out var verbose) && verbose;
        buffer = System.Threading.Channels.Channel.CreateBounded<LogRow>(new BoundedChannelOptions(Option("logQueueCapacity", 16384, 1, 1000000)) { SingleReader = true });
        current = this;
        worker = Task.Run(Consume);
    }
    public static string Clean(string? value) => new((value ?? "").Take(160).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
    public static void Emit(LogRow row) => current?.Enqueue(row);
    void Enqueue(LogRow row)
    {
        if (row.Kind is "attempt" or "queue")
        {
            lock (gate) { if (recent.Count >= 2048) recent.Dequeue(); recent.Enqueue(row); }
        }
        if (!buffer.Writer.TryWrite(row)) Interlocked.Increment(ref dropped);
        if ((row.Kind == "attempt" && !detailed) || row.Event == "Stopping") return;
        var level = row.Status >= 500 ? LogLevel.Error : row.Status >= 400 ? LogLevel.Warning : LogLevel.Information;
        if (structured)
        {
            logger.Log(level, "{Kind} {Event} {Status} {Ms}ms {User} {Model} {Channel} id={Request} ttft_ms={Ttft} tps={Tps} input={Input} output={Output} cached={Cached} cost_micro={Cost} wait_ms={Wait} retry={Retry} active={Active}",
                row.Kind, row.Event, row.Status, row.Ms, row.User, row.Model, row.Channel, row.Request, row.Ttft, row.Tps, row.Input, row.Output, row.Cached, row.Cost, row.Wait, row.Retry, row.Active);
        }
        else logger.Log(level, "{Summary}", row.Line(detailed));
    }
    public void Started() => buffer.Writer.TryWrite(new("system", "Started " + Operations.Version));
    public static void SystemEvent(string text, int status = 0) => Emit(new("system", text, status));
    public static async Task AccessLog(HttpContext ctx, RequestDelegate next)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try { await next(ctx); }
        finally
        {
            var path = ctx.Request.Path;
            if (!ctx.Items.ContainsKey("turn") && (path.StartsWithSegments("/api") || path.StartsWithSegments("/v1")) && !path.StartsWithSegments("/api/diagnostics"))
            {
                var template = (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
                if (template == "/api/manage/{resource}" && ctx.Request.RouteValues["resource"] is string resource &&
                    resource is "channel-status" or "model-status" or "users" or "channels" or "models" or "bindings" or "keys" or "credit" or "revoke" or "unbind") template = "/api/manage/" + resource;
                var action = ctx.Request.Method is "POST" or "GET" or "DELETE" or "PATCH" or "PUT" or "HEAD" or "OPTIONS" ? ctx.Request.Method : "OTHER";
                var id = ctx.Response.Headers["X-Request-Id"].ToString();
                Emit(new("http", action + " " + (template ?? "unmatched"), ctx.RequestAborted.IsCancellationRequested ? 499 : ctx.Response.StatusCode,
                    (long)System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, Guid.TryParseExact(id, "N", out _) ? id : ctx.TraceIdentifier, Clean(Access.Current(ctx)?.Name)));
            }
        }
    }
    internal static SqliteConnection Connect(string file, bool read)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = read ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 1 }.ToString());
        try { db.Open(); return db; } catch { db.Dispose(); throw; }
    }
    static long Scalar(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar());
    }
    SqliteConnection Open()
    {
        var db = Connect(file, false);
        try
        {
            if (Scalar(db, "PRAGMA application_id") != 1128811591)
            {
                if (Scalar(db, "PRAGMA application_id") != 0 || Scalar(db, "SELECT count(*) FROM sqlite_master") != 0) throw new InvalidDataException();
                Scalar(db, "PRAGMA auto_vacuum=INCREMENTAL; PRAGMA application_id=1128811591;");
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
              PRAGMA journal_mode=WAL;
              PRAGMA synchronous=NORMAL;
              PRAGMA wal_autocheckpoint=256;
              PRAGMA journal_size_limit=4194304;
              CREATE TABLE IF NOT EXISTS events(id INTEGER PRIMARY KEY AUTOINCREMENT,created INTEGER NOT NULL,kind TEXT NOT NULL,status INTEGER NOT NULL,ms INTEGER NOT NULL,request TEXT NOT NULL,user TEXT NOT NULL,model TEXT NOT NULL,channel TEXT NOT NULL,channel_id INTEGER NOT NULL,data TEXT NOT NULL);
              CREATE TABLE IF NOT EXISTS pool_minutes(minute INTEGER NOT NULL,pool TEXT NOT NULL,mode TEXT NOT NULL,stats TEXT NOT NULL,users TEXT NOT NULL);
              CREATE INDEX IF NOT EXISTS pool_time ON pool_minutes(pool,mode,minute);
              CREATE INDEX IF NOT EXISTS pool_retention ON pool_minutes(minute);
              CREATE INDEX IF NOT EXISTS by_time ON events(created);
              CREATE INDEX IF NOT EXISTS by_request ON events(request);
              CREATE INDEX IF NOT EXISTS by_kind ON events(kind,id);
              """;
            cmd.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }
    bool Prune(SqliteConnection db)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeMilliseconds();
        long pages = (long)maxMiB * 1048576 / Scalar(db, "PRAGMA page_size");
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM events WHERE id IN (SELECT id FROM events WHERE created<CASE WHEN status>=500 THEN $error WHEN kind='debug' THEN $debug ELSE $before END LIMIT 4096)";
        cmd.Parameters.AddWithValue("$before", cutoff);
        cmd.Parameters.AddWithValue("$error", DateTimeOffset.UtcNow.AddDays(-errorDays).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$debug", DateTimeOffset.UtcNow.AddDays(-debugDays).ToUnixTimeMilliseconds());
        bool more = true;
        for (int i = 0; i < 8 && more; i++) more = cmd.ExecuteNonQuery() == 4096;
        if (Scalar(db, "PRAGMA page_count") > pages)
        {
            cmd.CommandText = "DELETE FROM events WHERE id IN (SELECT id FROM events ORDER BY id LIMIT $batch)";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$batch", Math.Clamp(pages / 10, 64, 4096));
            for (int i = 0; i < 8 && Scalar(db, "PRAGMA page_count") - Scalar(db, "PRAGMA freelist_count") > pages; i++)
                if (cmd.ExecuteNonQuery() == 0) break;
            if (Scalar(db, "PRAGMA page_count") - Scalar(db, "PRAGMA freelist_count") > pages)
            {
                cmd.CommandText = "DELETE FROM pool_minutes WHERE rowid IN (SELECT rowid FROM pool_minutes ORDER BY minute LIMIT $batch)";
                cmd.ExecuteNonQuery();
            }
            using var vacuum = db.CreateCommand();
            vacuum.CommandText = "PRAGMA incremental_vacuum(4096)"; vacuum.ExecuteNonQuery();
            more |= Scalar(db, "PRAGMA page_count") > pages;
        }
        return more;
    }
    static void Write(SqliteConnection db, List<LogRow> batch)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO events(created,kind,status,ms,request,user,model,channel,channel_id,data) VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9)";
        for (int i = 0; i < 10; i++) cmd.Parameters.AddWithValue("$" + i, DBNull.Value);
        foreach (var r in batch)
        {
            object[] values = [r.Created, r.Kind, r.Status, r.Ms, r.Request, r.User, r.Model, r.Channel, r.ChannelId, JsonSerializer.Serialize(r, Wire.Default.LogRow)];
            for (int i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i];
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    async Task Consume()
    {
        SqliteConnection? db = null;
        var batch = new List<LogRow>(256);
        long warned = 0, nextPrune = 0, lastAlert = 0, lastDropAlert = 0;
        int written = 0;
        try
        {
            while (true)
            {
                if (buffer.Reader.Count < 256) await Task.Delay(100);
                batch.Clear();
                while (batch.Count < 256 && buffer.Reader.TryRead(out var item)) batch.Add(item);
                try
                {
                    db ??= Open();
                    if (batch.Count > 0) { Write(db, batch); written += batch.Count; }
                    batch.Clear();
                    if (Environment.TickCount64 >= nextPrune || written >= 8192)
                    {
                        bool more = Prune(db);
                        written = 0;
                        nextPrune = Environment.TickCount64 + (more || maxMiB < 64 ? 1000 : 30000);
                    }
                    bool final = buffer.Reader.Completion.IsCompleted;
                    PoolHistory.Flush(db, final);
                    available = true;
                    if (final) break;
                }
                catch (Exception ex)
                {
                    available = false;
                    Interlocked.Increment(ref failures);
                    Interlocked.Add(ref dropped, batch.Count);
                    db?.Dispose(); db = null;
                    if (lastAlert == 0 || Environment.TickCount64 - lastAlert >= 30000)
                    {
                        logger.LogWarning("logs.db unavailable ({Error}). Retrying independently of billing.", ex.GetType().Name);
                        lastAlert = Environment.TickCount64;
                    }
                    if (buffer.Reader.Completion.IsCompleted) break;
                    await Task.Delay(1000);
                }
                var lost = Interlocked.Read(ref dropped);
                if (lost != warned && (lastDropAlert == 0 || Environment.TickCount64 - lastDropAlert >= 10000)) { lastDropAlert = Environment.TickCount64; logger.LogWarning("Diagnostic records dropped since startup: {Count}", lost); warned = lost; }
            }
        }
        finally { db?.Dispose(); }
    }
    public async ValueTask DisposeAsync()
    {
        SystemEvent("Stopping");
        current = null; buffer.Writer.TryComplete();
        await Task.WhenAny(worker, Task.Delay(3000));
    }
}
