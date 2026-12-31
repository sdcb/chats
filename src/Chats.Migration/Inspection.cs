using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;

static class Inspection
{
    public static bool MultiKey(string? info)
    {
        if (string.IsNullOrWhiteSpace(info)) return false;
        using var doc = JsonDocument.Parse(info);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Null || !root.TryGetProperty("is_multi_key", out var multi)) return false;
        return multi.ToString() is not ("False" or "false" or "0");
    }

    public static HashSet<string> CheckSchema(DbConnection source, DbTransaction tx)
    {
        var columnsFound = new HashSet<string>();
        var blockers = new List<string>();

        void Query(string sql, Action<DbDataReader> read)
        {
            using var cmd = source.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) read(reader);
        }
        void Check(string table, string columns, bool optional = false)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Query(source is SqliteConnection
                ? $"SELECT name FROM pragma_table_info('{table}')"
                : $"SELECT attname FROM pg_attribute WHERE attrelid=to_regclass('{table}') AND attnum>0 AND NOT attisdropped",
                r => names.Add(r.GetString(0)));
            foreach (string name in names) columnsFound.Add(table + "." + name);
            if (optional && names.Count == 0) return;
            if (names.Count == 0) blockers.Add($"Missing table {table}");
            else foreach (var col in columns.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (!names.Contains(col)) blockers.Add($"Missing column {table}.{col}");
        }
        Check("users", "id username password role status quota email group deleted_at");
        Check("tokens", "id user_id name key status expired_time unlimited_quota remain_quota model_limits_enabled model_limits allow_ips group deleted_at");
        Check("channels", "id name base_url key status model_mapping header_override param_override channel_info");
        Check("abilities", "channel_id model priority weight group enabled");
        Check("options", "key value");
        Check("two_fas", "is_enabled deleted_at");
        Check("user_subscriptions", "status");
        Check("logs", "id user_id created_at type model_name quota prompt_tokens completion_tokens use_time is_stream channel_id token_id", true);
        Check("top_ups", "", true);
        Check("redemptions", "", true);
        if (blockers.Count > 0) throw new ImportError(string.Join(". ", blockers));
        return columnsFound;
    }

    public static bool SupportedPassword(string hash)
    {
        if (hash.Length == 60 && hash[..4] is "$2a$" or "$2b$" or "$2y$" &&
            int.TryParse(hash.AsSpan(4, 2), out int cost) && cost is >= 4 and <= 14 && hash[6] == '$')
            return hash[7..].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/');
        if (!hash.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", StringComparison.Ordinal)) return false;
        var parts = hash.Split('$');
        return parts.Length == 6 && parts[4].Length == 22 && parts[5].Length == 43 &&
            Convert.TryFromBase64String(parts[4] + "==", stackalloc byte[16], out int salt) && salt == 16 &&
            Convert.TryFromBase64String(parts[5] + "=", stackalloc byte[32], out int bytes) && bytes == 32;
    }
}
