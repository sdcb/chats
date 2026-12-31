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

    public static int Run(DbConnection source, DbTransaction tx, string? output)
    {
        var counts = new Dictionary<string, long>();
        var blockers = new List<string>();
        var warnings = new List<string>();
        void Query(string sql, Action<DbDataReader> read)
        {
            using var cmd = source.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) read(reader);
        }
        void Check(string table, string columns)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Query(source is SqliteConnection
                ? $"SELECT name FROM pragma_table_info('{table}')"
                : $"SELECT attname FROM pg_attribute WHERE attrelid=to_regclass('{table}') AND attnum>0 AND NOT attisdropped",
                r => names.Add(r.GetString(0)));
            if (names.Count == 0) blockers.Add($"Missing table {table}");
            else foreach (var col in columns.Split(' '))
                if (!names.Contains(col)) blockers.Add($"Missing column {table}.{col}");
        }
        Check("users", "id username password role status quota email group deleted_at");
        Check("tokens", "id user_id name key status expired_time unlimited_quota remain_quota model_limits_enabled model_limits allow_ips group deleted_at");
        Check("channels", "id name base_url key status model_mapping header_override param_override channel_info");
        Check("abilities", "channel_id model priority weight group enabled");
        Check("options", "key value");
        Check("two_fas", "is_enabled deleted_at");
        Check("user_subscriptions", "status");
        void Count(string key, string from, string? reason = null)
        {
            Query($"SELECT count(*) FROM {from}", r => counts[key] = r.GetInt64(0));
            if (reason != null && counts[key] > 0) blockers.Add(reason);
        }
        var plan = new Plan(0, "", new(), new());
        if (blockers.Count == 0)
        {
            Count("users", "users WHERE deleted_at IS NULL");
            Count("keys", "tokens WHERE deleted_at IS NULL");
            Count("channels", "channels");
            Count("owners", "users WHERE deleted_at IS NULL AND role=100 AND status=1");
            if (counts["owners"] == 0) blockers.Add("No active owner");
            Count("twoFactor", "two_fas WHERE is_enabled AND deleted_at IS NULL", "Active two-factor authentication");
            Count("subscriptions", "user_subscriptions WHERE status='active'", "Active subscriptions");
            Count("unsupportedUsers", """users WHERE deleted_at IS NULL AND (role NOT IN (1,10,100) OR "group" NOT IN ('','default'))""", "Unsupported user roles or groups");
            Count("restrictedKeys", """tokens WHERE deleted_at IS NULL AND (trim(allow_ips)<>'' OR "group" NOT IN ('','default'))""", "Restricted keys require explicit quarantine");
            Count("otherGroups", """abilities WHERE "group"<>'default'""", "Unsupported route groups");
            Query("SELECT value FROM options WHERE key='QuotaPerUnit'", r =>
            {
                if (long.TryParse(r.GetString(0), out var n) && n > 0) plan = plan with { QuotaPerUnit = n };
            });
            if (plan.QuotaPerUnit == 0) warnings.Add("Set quotaPerUnit from source settings.");
            Query("SELECT id,channel_info,header_override,param_override FROM channels WHERE status=1 ORDER BY id", r =>
            {
                long id = r.GetInt64(0);
                if (MultiKey(r[1].ToString())) blockers.Add($"Multi-key channel {id}");
                if (r[2].ToString() is not ("" or "{}") || r[3].ToString() is not ("" or "{}"))
                    warnings.Add($"Channel {id} has overrides. Keep in maintenance.");
                plan.Channels[id] = new Route([], Maintenance: true);
            });
            Query("SELECT DISTINCT model FROM abilities WHERE enabled AND channel_id IN (SELECT id FROM channels WHERE status=1) ORDER BY model",
                r => plan.Prices[r.GetString(0)] = new Price(-1, -1, -1, -1));
            counts["models"] = plan.Prices.Count;
            if (plan.Prices.Count == 0) blockers.Add("No enabled routes");
            warnings.Add("Review currency, all prices, protocols, maintenance and base URLs. Run --dry-run before import.");
            if (output != null)
            {
                using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
                using var writer = new Utf8JsonWriter(file, new() { Indented = true });
                JsonSerializer.Serialize(writer, plan, MigrationJson.Default.Plan);
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new Analysis(source is SqliteConnection ? "sqlite" : "postgresql",
            counts, blockers, warnings), MigrationJson.Default.Analysis));
        return blockers.Count == 0 ? 0 : 1;
    }
}
