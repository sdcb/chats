using Microsoft.Data.Sqlite;

static class DestinationStore
{
    // Never rename an arbitrary working directory, a linked directory or a directory containing unrelated data.
    public static bool Check(string folder)
    {
        if (Path.GetDirectoryName(folder) == null || File.Exists(folder))
            throw new ImportError("Select a dedicated data directory with --data.");
        if (!Directory.Exists(folder)) return false;
        var dir = new DirectoryInfo(folder);
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ImportError("Use the real data directory instead of a symbolic link.");
        try
        {
            // A live journal writer can create transient files while we enumerate the directory.
            var lease = Path.Combine(folder, ".chats.lock");
            using var guard = File.Exists(lease) ? File.Open(lease, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            var entries = dir.GetFileSystemInfos();
            if (entries.Length == 0) return false;
            var gateway = Path.Combine(folder, "gateway.db");
            if (!File.Exists(gateway) || entries.Any(e => !Recognized(e)))
                throw new ImportError("Unrecognized destination contents. Choose a new directory with --data.");
            foreach (var file in entries.OfType<FileInfo>())
            {
                if (file.Name == ".chats.lock") continue;
                using var handle = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            // Older Unix builds lack the process lease. A live SQLite WAL cannot be distinguished from a stale one.
            if (!OperatingSystem.IsWindows() && !File.Exists(Path.Combine(folder, ".chats.lock")) &&
                entries.Any(e => e.Name.EndsWith("-shm"))) throw new IOException();
            using var existing = ReadOnly(gateway);
            using var cmd = existing.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('schema_migrations','users','ledger','channel_models','preferences')";
            if ((long)cmd.ExecuteScalar()! != 5) throw new ImportError("Not a recognized Chats gateway. Use a new --data directory.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new ImportError("Cannot replace a busy or unreadable instance. Stop Chats first or choose another --data directory.");
        }
        return true;
    }

    static bool Recognized(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        if (entry is DirectoryInfo) return entry.Name == "snapshots";
        if (entry.Name is "admin.key" or "workspace.key" or ".chats.lock" or ".control" or ".billing.lock" or ".takeover.lock") return true;
        string name = entry.Name;
        if (name.EndsWith("-shm") || name.EndsWith("-wal")) name = name[..^4];
        return name is "gateway.db" or "logs.db" or "chats.db" or "playground.db";
    }

    public static SqliteConnection ReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString());
        connection.Open();
        return connection;
    }

    public static string? Install(string folder, bool replace, SqliteConnection db, Action<SqliteConnection, string> populate, Action<string> verify)
    {
        string suffix = Guid.NewGuid().ToString("N");
        string stage = folder + ".staging-" + suffix;
        string? backup = null;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(stage, "gateway.db"),
                Pooling = false
            }.ToString()))
            {
                target.Open();
                db.BackupDatabase(target);
                populate(target, stage);
            }
            verify(stage);
            if (Check(folder) != replace) throw new ImportError("Destination changed. Run migration again.");
            if (replace)
            {
                backup = folder + ".backup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + suffix[..8];
                Directory.Move(folder, backup);
                Console.Error.WriteLine($"Old instance preserved at {backup}");
            }
            else if (Directory.Exists(folder)) Directory.Delete(folder, recursive: false);
            try { Directory.Move(stage, folder); }
            catch
            {
                if (backup != null && !Directory.Exists(folder)) Directory.Move(backup, folder);
                throw;
            }
            return backup;
        }
        finally
        {
            // Only remove the known staging files created by this migration.
            if (Directory.Exists(stage))
            {
                foreach (string name in new[] { "gateway.db", "gateway.db-shm", "gateway.db-wal", "gateway.db-journal", "workspace.key" })
                    File.Delete(Path.Combine(stage, name));
                Directory.Delete(stage, recursive: false);
            }
        }
    }
}
