using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Chats;

static class Operations
{
    public const string Version = "2.0.0-alpha.2";
    public static void Run(string[] args, string path)
    {
        try
        {
            if (args.LastOrDefault() == "--json") args = args[..^1];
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
                        chats doctor
                        chats db migrate
                        chats db backup <new-file.db> [--chats]
                        chats db status | schema | integrity-check
                        chats billing reconcile | pending | settle <request> <microUSD>
                        Use CHATS_DATA to choose the data directory (default ./data).
                        """);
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
                    Console.WriteLine("Verified SQLite backup created. Keep admin.key separately.");
                    break;
                default:
                    Console.Error.WriteLine("Unknown command. Run chats --help.");
                    Environment.ExitCode = 2;
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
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
