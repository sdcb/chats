using Microsoft.Data.Sqlite;

namespace Chats;

// The first v2 PoC used chats.db for the gateway. Later builds used playground.db for history.
internal sealed record DatabaseFiles(string Gateway, string History)
{
    internal static DatabaseFiles Resolve(string folder, bool upgrade = false)
    {
        var gateway = Path.Combine(folder, "gateway.db");
        var chats = Path.Combine(folder, "chats.db");
        var old = Path.Combine(folder, "playground.db");
        bool legacy = File.Exists(chats) && IsGateway(chats);
        if (legacy && File.Exists(gateway))
            throw new InvalidDataException("Both chats.db and gateway.db contain candidate gateway data. Check your backups before upgrading.");
        if (File.Exists(old) && !legacy && File.Exists(chats))
            throw new InvalidDataException("Both playground.db and chats.db exist. Select one history backup before upgrading.");
        if (File.Exists(gateway) && !IsGateway(gateway))
            throw new InvalidDataException("Expected gateway tables in gateway.db.");
        if (File.Exists(old) && IsGateway(old))
            throw new InvalidDataException("Expected conversation history in playground.db.");
        var files = new DatabaseFiles(legacy ? chats : gateway, File.Exists(old) ? old : chats);
        if (!upgrade) return files;
        if (!File.Exists(files.Gateway) && (File.Exists(old) || File.Exists(chats)))
            throw new InvalidDataException("Conversation history requires its matching gateway database.");
        if (legacy) MoveDatabase(chats, gateway);
        if (File.Exists(old)) MoveDatabase(old, chats);
        return new(gateway, chats);
    }

    static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 3
        }.ToString());
        db.Open();
        return db;
    }

    static bool IsGateway(string file)
    {
        using var db = Open(file, SqliteOpenMode.ReadOnly);
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT name FROM sqlite_master WHERE type='table'
            AND name IN ('schema_migrations','users','ledger','usage_logs','conversations','messages')
            """;
        using var rows = cmd.ExecuteReader();
        var tables = new HashSet<string>();
        while (rows.Read()) tables.Add(rows.GetString(0));
        if (tables.SetEquals(["schema_migrations", "users", "ledger", "usage_logs"])) return true;
        if (tables.SetEquals(["schema_migrations", "conversations", "messages"])) return false;
        throw new InvalidDataException($"Cannot identify {Path.GetFileName(file)}. No database renamed.");
    }

    static void MoveDatabase(string source, string destination)
    {
        // SQLite must recover and checkpoint committed frames before the main file can move.
        // The normal migration path restores WAL after the rename.
        using (var db = Open(source, SqliteOpenMode.ReadWrite))
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode=DELETE";
            if ((string?)cmd.ExecuteScalar() != "delete")
                throw new IOException("Stop other database users before upgrading.");
        }
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (File.Exists(source + suffix) || File.Exists(destination + suffix))
                throw new IOException("SQLite sidecar files remain. Check the database offline before upgrading.");
        File.Move(source, destination, overwrite: false);
    }
}
