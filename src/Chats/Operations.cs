using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Chats;

static class Operations
{
    public const string Version = BuildInfo.Version;
    public static void Run(string[] args, string path)
    {
        try
        {
            if (args is ["logs", ..])
            {
                var clean = args.LastOrDefault() == "--json" ? args[..^1] : args;
                if (clean is ["logs", "usage"]) args = ["logs"];
                else if (clean is ["logs", var requestId] && Guid.TryParseExact(requestId, "N", out _)) args = clean;
                else { Journal.Cli(path, args[1..]); return; }
            }
            else if (args.LastOrDefault() == "--json") args = args[..^1];
            var files = args is ["db", "migrate"] or ["--version"] or ["--help"] or ["-h"]
                ? new DatabaseFiles(path, Store.Playground(path))
                : DatabaseFiles.Resolve(Path.GetDirectoryName(path)!);
            path = files.Gateway;
            if (args is ["billing", ..] && !File.Exists(path)) throw new InvalidDataException("Missing gateway database.");
            switch (args)
            {
                case ["--version"]:
                    Console.WriteLine(Version);
                    break;
                case ["-h"] or ["--help"]:
                    Console.WriteLine("""
                        chats [serve] [--urls http://127.0.0.1:5000] [--log-format text|json]
                        chats serve [--port 5000] [--take-over]
                        chats service install | start | stop | status | uninstall
                        chats prune [--apply] [--usage DAYS] [--hourly DAYS]
                        chats status | reload | cache stats | billing flush
                        chats users list | users balance NAME | users credit NAME MICRO_UNITS
                        chats keys list --user NAME | channels list | channels enable ID | channels disable ID
                        chats sql [--json] "SELECT ..."
                        chats doctor
                        chats migrate --help
                        chats db migrate | rebuild-stats
                        chats db backup <new-file.db> [--chats]
                        chats db status | schema | integrity-check
                        chats probe channel <id> [--protocol <name>|--suite full]
                        chats stats | logs usage | logs REQUEST_ID
                        chats logs [-f] [--json] [--limit N] [--since 1h] [--slow 5s]
                          [--kind http|inference|queue|attempt|system] [--request-id ID]
                          [--level info|warning|error] [--status CODE] [--user NAME] [--model NAME] [--channel NAME]
                        chats logs stats | latency | concurrency [--group-by user|model|channel|status|kind]
                        chats logs top users|errors | export --format jsonl
                        chats db snapshot <backup-root>
                        chats billing reconcile | pending | settle <request> <micro-units>
                        Use CHATS_DATA to choose the data directory (default ./data).
                        """);
                    break;
                case ["probe", "channel", var id, ..] when long.TryParse(id, out long channel) && channel > 0:
                    if (!File.Exists(path)) throw new InvalidDataException("Missing database.");
                    var probe = args switch
                    {
                        [_, _, _] => new ProbeInput(channel, null, null),
                        [_, _, _, "--protocol", var protocol] => new ProbeInput(channel, protocol, null),
                        [_, _, _, "--suite", "full"] => new ProbeInput(channel, null, "full"),
                        _ => throw new ArgumentException("Invalid probe options.")
                    };
                    using (var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }))
                    {
                        var results = Diagnostics.Run(path, probe, http, 0, CancellationToken.None).GetAwaiter().GetResult();
                        Console.WriteLine(JsonSerializer.Serialize(results, Wire.Default.ProbeArray));
                        if (results.Any(p => p.Status is < 200 or >= 300)) Environment.ExitCode = 1;
                    }
                    break;
                case ["stats"] or ["logs"] or ["logs", _]:
                    using (var db = new Store(path, readOnly: true))
                    {
                        Console.WriteLine(args[0] == "stats" ? JsonSerializer.Serialize(db.Statistics(), Wire.Default.Metrics) :
                            args.Length == 1 ? JsonSerializer.Serialize(db.Snapshot().Logs, Wire.Default.EntryArray) :
                            JsonSerializer.Serialize(db.Attempts(args[1]), Wire.Default.AttemptInfoArray));
                    }
                    break;
                case ["db", "snapshot", var root]:
                    if (files.History != Store.Playground(path) || files.History == path) throw new InvalidDataException("Migrate file names first.");
                    CreatePair(path, Path.GetFullPath(root), 0);
                    break;
                case ["db", "rebuild-stats"]:
                    using (var gateway = new Store(path)) gateway.RebuildStats();
                    Console.WriteLine("Rebuilt usage aggregates.");
                    break;
                case ["db", "migrate"]:
                    EnsureFolder(Path.GetDirectoryName(path)!);
                    Store.Initialize(path);
                    Console.WriteLine("Schema is current.");
                    break;
                case ["db", "schema"] or ["db", "integrity-check"]:
                    using (var source = Open(path, SqliteOpenMode.ReadOnly))
                    using (var cmd = source.CreateCommand())
                    {
                        bool schema = args[1] == "schema";
                        cmd.CommandText = schema ? "SELECT sql FROM sqlite_master WHERE sql IS NOT NULL ORDER BY name" : "PRAGMA integrity_check";
                        using var reader = cmd.ExecuteReader();
                        var rows = new List<string>();
                        while (reader.Read()) rows.Add(reader.GetString(0));
                        Console.WriteLine(JsonSerializer.Serialize(rows.ToArray(), Wire.Default.StringArray));
                        if (!schema && !rows.SequenceEqual(["ok"])) Environment.ExitCode = 1;
                    }
                    break;
                case ["billing", "pending"]:
                    using (var db = new Store(path)) Console.WriteLine(JsonSerializer.Serialize(db.PendingRequests(), Wire.Default.PendingArray));
                    break;
                case ["billing", "settle", var request, var amount] when long.TryParse(amount, out var charge):
                    using (var db = new Store(path)) db.ResolveCharge(request, charge, 0);
                    break;
                case ["doctor"] or ["db", "status"] or ["billing", "reconcile"]:
                    using (var source = Open(path, SqliteOpenMode.ReadOnly))
                    {
                        var result = Check(source);
                        Console.WriteLine(JsonSerializer.Serialize(result, Wire.Default.Report));
                        if (!result.Healthy) Environment.ExitCode = 1;
                    }
                    break;
                case ["db", "backup", var play, "--chats" or "--playground"]:
                    if (files.History == files.Gateway) throw new InvalidDataException("No separate history database.");
                    Backup(files.History, Path.GetFullPath(play), true);
                    break;
                case ["db", "backup", var destination]:
                    Backup(path, Path.GetFullPath(destination));
                    Console.WriteLine("Verified SQLite backup created. Preserve workspace.key or CHATS_MASTER_KEY separately alongside admin.key.");
                    break;
                default:
                    Console.Error.WriteLine("Unknown command. Run chats --help.");
                    Environment.ExitCode = 2;
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException or InvalidDataException or ArgumentException or KeyNotFoundException or JsonException)
        {
            Console.Error.WriteLine($"Operation failed: {ex.Message}");
            Environment.ExitCode = 1;
        }
    }

    public static void EnsureFolder(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = mode }.ToString());
        db.Open();
        return db;
    }

    public static void CreatePair(string path, string root, int keep)
    {
        EnsureFolder(root);
        string name = "chats-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N");
        var stage = Path.Combine(root, name + ".tmp");
        EnsureFolder(stage);
        Backup(path, Path.Combine(stage, "gateway.db"));
        Backup(Store.Playground(path), Path.Combine(stage, "chats.db"), true);
        var master = Path.Combine(Path.GetDirectoryName(path)!, KeyVault.FileName);
        if (File.Exists(master)) File.Copy(master, Path.Combine(stage, KeyVault.FileName));
        Directory.Move(stage, Path.Combine(root, name));
        if (keep == 0) return;
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories("chats-*").Where(x => x.Name != name && x.Name.Length == 54 &&
            !x.Attributes.HasFlag(FileAttributes.ReparsePoint) && Guid.TryParseExact(x.Name[^32..], "N", out _)).OrderByDescending(x => x.LastWriteTimeUtc).Skip(keep - 1))
        {
            var files = dir.GetFiles();
            if (files.Length is not (2 or 3) || files.Any(f => f.Name is not ("gateway.db" or "chats.db" or KeyVault.FileName)) || dir.GetDirectories().Length != 0) continue;
            foreach (var file in files) file.Delete();
            dir.Delete();
        }
    }

    static void Backup(string path, string destination, bool play = false)
    {
        using var source = Open(path, SqliteOpenMode.ReadOnly);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (File.Open(temp, options)) { }
        try
        {
            using (var output = Open(temp, SqliteOpenMode.ReadWrite))
            {
                source.BackupDatabase(output);
                using var cmd = output.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode=DELETE";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "PRAGMA integrity_check";
                if ((string?)cmd.ExecuteScalar() != "ok" || (!play && !Check(output).Healthy)) throw new InvalidDataException("Snapshot validation failed.");
            }
            File.Move(temp, destination, false);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    static Report Check(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT sqlite_version(), (SELECT max(version) FROM schema_migrations),
                (SELECT count(*) FROM users WHERE balance<>coalesce((SELECT sum(delta) FROM ledger WHERE user_id=users.id),0)),
                (SELECT count(*) FROM usage_logs WHERE status BETWEEN 200 AND 299 AND (input IS NULL OR output IS NULL)),
                (SELECT count(*) FROM pragma_foreign_key_check),
                (SELECT count(*) FROM requests WHERE state='pending' OR (state='active' AND created<unixepoch()-2100)),
                (SELECT count(*) FROM usage_logs l LEFT JOIN ledger b ON b.usage_id=l.id WHERE l.cost<>coalesce(-b.delta,0))
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        return new Report(Version, r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6));
    }
}

record Report(string Version, string Sqlite, long Schema, long BalanceMismatches, long MissingUsage, long ForeignKeyErrors, long Pending, long ChargeMismatches)
{
    public bool Healthy => Schema == Store.Schema && BalanceMismatches == 0 && ForeignKeyErrors == 0 && ChargeMismatches == 0;
}
