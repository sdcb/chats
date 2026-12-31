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
            switch (args)
            {
                case ["--version"]:
                    Console.WriteLine(Version);
                    break;
                case ["-h"] or ["--help"]:
                    Console.WriteLine("""
                        chats [serve] [--urls http://127.0.0.1:5000]
                        chats doctor
                        chats db migrate
                        chats db backup <new-file.db>
                        Use CHATS_DATA to choose the data directory (default ./data).
                        """);
                    break;
                case ["db", "migrate"]:
                    EnsureFolder(Path.GetDirectoryName(path)!);
                    using (var db = new Store(path)) db.Migrate();
                    Console.WriteLine("Schema is current.");
                    break;
                case ["doctor"]:
                    using (var source = Open(path, SqliteOpenMode.ReadOnly))
                    {
                        var result = Check(source);
                        Console.WriteLine(JsonSerializer.Serialize(result, Wire.Default.Report));
                        if (!result.Healthy) Environment.ExitCode = 1;
                    }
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
        catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException or InvalidDataException)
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

    static void Backup(string path, string destination)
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
                if (!Check(output).Healthy) throw new InvalidDataException("Snapshot validation failed.");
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
                (SELECT count(*) FROM pragma_foreign_key_check)
            """;
        using var r = cmd.ExecuteReader();
        r.Read();
        return new Report(Version, r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4));
    }
}

record Report(string Version, string Sqlite, long Schema, long BalanceMismatches, long MissingUsage, long ForeignKeyErrors)
{
    public bool Healthy => Schema == 1 && BalanceMismatches == 0 && ForeignKeyErrors == 0;
}
