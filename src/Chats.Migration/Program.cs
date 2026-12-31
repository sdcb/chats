using Chats;
using System.Data.Common;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Npgsql;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args is ["--version"]) { Console.WriteLine(BuildInfo.Version); return 0; }
SqliteRuntime.Initialize();
string? sqlite = null;
if (args is ["new-api", "--sqlite", var file, ..])
{
    sqlite = file;
    args = ["new-api", .. args[3..]];
}
bool siteOnly = args is ["new-api", "--site"];
bool inspect = args is ["new-api", "--analyze"] or ["new-api", "--generate-plan", _];
if (!siteOnly && !inspect && args is not ["new-api", "--dry-run" or "--apply" or "--verify", _, _])
{
    Console.Error.WriteLine("chats-migrate new-api [--sqlite FILE] --site | --analyze | --generate-plan PLAN | --dry-run|--apply|--verify DIRECTORY PLAN\nPostgreSQL uses CHATS_NEW_API_PG.");
    return 2;
}
try
{
    if (sqlite != null && (string.IsNullOrWhiteSpace(sqlite) || !File.Exists(sqlite)))
        throw new PlanError("supply an existing SQLite backup");
    using DbConnection source = sqlite != null
        ? new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(sqlite), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString())
        : new NpgsqlConnection(Environment.GetEnvironmentVariable("CHATS_NEW_API_PG") ?? throw new PlanError("set CHATS_NEW_API_PG or use --sqlite"));
    source.Open();
    using DbTransaction tx = source is SqliteConnection local
        ? local.BeginTransaction(deferred: true)
        : source.BeginTransaction(System.Data.IsolationLevel.RepeatableRead);
    if (source is NpgsqlConnection pg)
    {
        using var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", pg, (NpgsqlTransaction)tx);
        readOnly.ExecuteNonQuery();
    }
    if (inspect) return Inspection.Run(source, tx, args.ElementAtOrDefault(2));
    if (siteOnly)
    {
        Console.WriteLine(JsonSerializer.Serialize(SiteImport.Read(source, tx, []), MigrationJson.Default.Site));
        return 0;
    }
    var plan = JsonSerializer.Deserialize(File.ReadAllText(args[3]), MigrationJson.Default.Plan) ?? throw new InvalidDataException();
    using var db = new SqliteConnection("Data Source=:memory:");
    db.Open();
    int accounts = 0, keys = 0, channels = 0, bindings = 0;
    var warnings = new List<string>();
    var suggestions = new List<string>();
    long total = 0;
    void Require(bool value, string field)
    {
        if (!value) throw new PlanError(field);
    }
    void Run(string sql, params object?[] values)
    {
        using var c = db.CreateCommand();
        c.CommandText = sql;
        for (int i = 0; i < values.Length; i++) c.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
        c.ExecuteNonQuery();
    }
    void Each(string sql, Action<DbDataReader> process)
    {
        using var c = source.CreateCommand();
        c.Transaction = tx;
        c.CommandText = sql;
        using var r = c.ExecuteReader();
        while (r.Read()) process(r);
    }
    string Digest(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    void Link(string kind, long oldId, long newId) => Run("INSERT INTO imports VALUES('new-api',$0,$1,$2)", kind, oldId, newId);
    long Money(long quota)
    {
        decimal amount = (decimal)quota * 1000000 / plan.QuotaPerUnit;
        Require(decimal.Truncate(amount) == amount, "non-integral amount");
        return checked((long)amount);
    }
    Require(plan.QuotaPerUnit > 0 && plan.Currency.Length is > 0 and <= 10, "plan");
    Run("PRAGMA foreign_keys=ON; CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, installed INTEGER NOT NULL, checksum TEXT)");
    var assembly = typeof(Plan).Assembly;
    int version = 0;
    foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order())
    {
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        string sql = reader.ReadToEnd().Replace("\r\n", "\n");
        Run(sql);
        Run("INSERT INTO schema_migrations VALUES($0,unixepoch(),$1)", ++version, Digest(sql));
    }
    Run("DELETE FROM users");
    Run("INSERT INTO preferences VALUES('site',$0)", JsonSerializer.Serialize(SiteImport.Read(source, tx, warnings), MigrationJson.Default.Site));
    Run("INSERT INTO preferences VALUES('currency',$0)", plan.Currency);
    Each("SELECT count(*) FROM two_fas WHERE is_enabled AND deleted_at IS NULL", r => Require(r.GetInt64(0) == 0, "active two-factor authentication"));
    Each("SELECT count(*) FROM user_subscriptions WHERE status='active'", r => Require(r.GetInt64(0) == 0, "active subscriptions"));
    Each("SELECT value FROM options WHERE key='QuotaPerUnit'", r => Require(decimal.Parse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture) == plan.QuotaPerUnit, "quota scale"));
    var users = new Dictionary<long, long>();
    Each("""
        SELECT id,username,password,role,status,quota,email,"group"
        FROM users WHERE deleted_at IS NULL ORDER BY (role=100 AND status=1) DESC,id
        """, r =>
    {
        long id = r.GetInt64(0);
        var login = r.GetString(1);
        string hash = r.GetString(2);
        int role = r.GetInt32(3);
        bool enabled = r.GetInt32(4) == 1;
        Require((r.IsDBNull(7) || r.GetString(7) is "default" or "") && role is 1 or 10 or 100, "unsupported group or role");
        Require(accounts != 0 || role == 100 && enabled, "active owner required");
        Require(hash.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$") && hash.Split('$').Length == 6 ||
            hash.Length == 60 && hash.StartsWith("$2") && int.TryParse(hash.AsSpan(4, 2), out int cost) && cost is >= 4 and <= 14, "unsupported password format");
        long balance = Money(r.GetInt64(5));
        total = checked(total + balance);
        int mapped = ++accounts;
        users.Add(id, mapped);
        Run("INSERT INTO users(id,name,password,admin,enabled,balance,email) VALUES($0,$1,$2,$3,$4,$5,$6)",
            mapped, login, hash, role >= 10, enabled, balance, r.IsDBNull(6) ? null : r.GetString(6));
        if (balance != 0) Run("INSERT INTO ledger(user_id,created,delta,balance,reason) VALUES($0,unixepoch(),$1,$1,'New API opening balance')", mapped, balance);
        Link("user", id, mapped);
    });
    Require(accounts > 0, "no users");
    Each("""
        SELECT id,user_id,name,key,status,expired_time,unlimited_quota,remain_quota,
          model_limits_enabled,model_limits,allow_ips,"group" FROM tokens WHERE deleted_at IS NULL ORDER BY id
        """, r =>
    {
        long id = r.GetInt64(0);
        if (!users.TryGetValue(r.GetInt64(1), out var user)) { warnings.Add($"orphan key {id} skipped"); return; }
        bool restricted = !(r.IsDBNull(10) || string.IsNullOrWhiteSpace(r.GetString(10))) || !(r.IsDBNull(11) || r.GetString(11) is "" or "default");
        Require(!restricted || plan.QuarantineRestrictedKeys, "unsupported key IP or group policy");
        if (restricted) warnings.Add($"restricted key {id} imported disabled");
        string key = r.GetString(3);
        Require(key.Length >= 12 && !key.Any(char.IsWhiteSpace), "invalid client key");
        var models = r.GetBoolean(8) ? JsonSerializer.Serialize(r.GetString(9).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), MigrationJson.Default.StringArray) : null;
        Run("""
                INSERT INTO api_keys(id,user_id,name,prefix,digest,enabled,expires,budget,models,imported)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,1)
                """, id, user, r.GetString(2), "sk-" + key[..6], Digest("sk-" + key), !restricted && r.GetInt32(4) == 1,
            r.GetInt64(5) < 0 ? null : r.GetInt64(5), r.GetBoolean(6) ? null : Money(r.GetInt64(7)), models);
        Link("key", id, id); keys++;
    });
    var modelIds = new Dictionary<string, int>();
    foreach (var (name, p) in plan.Prices.OrderBy(p => p.Key, StringComparer.Ordinal))
    {
        Require(new long[] { p.Input, p.Output, p.Read, p.Write }.All(x => x is >= 0 and <= 1000000000), "price out of range");
        int id = modelIds.Count + 1;
        modelIds.Add(name, id);
        Run("INSERT INTO models(id,name,input_price,output_price,rates) VALUES($0,$1,$2,$3,$4)", id, name, p.Input, p.Output, JsonSerializer.Serialize(p, MigrationJson.Default.Price));
    }
    var endpoints = new Dictionary<string, long>();
    var mappings = new Dictionary<long, Dictionary<string, string>>();
    Each("""
        SELECT id,name,base_url,key,status,model_mapping,
        coalesce(header_override,'') NOT IN ('','{}') OR coalesce(param_override,'') NOT IN ('','{}'),
        channel_info FROM channels ORDER BY id
        """, r =>
    {
        long id = r.GetInt64(0);
        var entry = plan.Channels.GetValueOrDefault(id);
        if (entry == null) { Require(r.GetInt32(4) != 1, "unmapped enabled channel"); warnings.Add($"disabled channel {id} omitted"); return; }
        Require(!Inspection.MultiKey(r.IsDBNull(7) ? null : r.GetString(7)) && !r.GetString(3).Any(char.IsControl), "multi-key channel");
        Require(entry.Protocols.Length > 0 && entry.Protocols.All(x => x is "chat" or "responses" or "messages" or "compact" or "ws"), "protocols");
        string url = (entry.BaseUrl ?? r.GetString(2).TrimEnd('/') + "/v1").TrimEnd('/');
        var uri = new Uri(url);
        Require(uri.Scheme is "https" or "http" && uri.Query == "" && uri.UserInfo == "" && uri.Fragment == "", "base URL");
        if (r.GetBoolean(6)) { warnings.Add($"channel {id} has overrides, review before enabling"); Require(entry.Maintenance, "overrides require maintenance"); }
        if (endpoints.TryGetValue(url, out long other)) suggestions.Add($"Review channels {other} and {id} for merge. Check credentials, model mapping, pricing and headers.");
        else endpoints[url] = id;
        string mapping = r.IsDBNull(5) ? "" : r.GetString(5);
        mappings[id] = string.IsNullOrWhiteSpace(mapping) ? new() : JsonSerializer.Deserialize(mapping, MigrationJson.Default.DictionaryStringString) ?? new();
        Run("INSERT INTO channels(id,name,base_url,secret,enabled,protocols,maintenance,retry) VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
            id, r.GetString(1), url, r.GetString(3), r.GetInt32(4) == 1, string.Join(',', entry.Protocols.SelectMany(x => x switch { "chat" => new[] { x, "chat-stream" }, "responses" => new[] { x, "responses-stream" }, "messages" => new[] { x, "messages-stream", "count" }, _ => new[] { x } }).Distinct()), entry.Maintenance, entry.Retry);
        Link("channel", id, id); channels++;
    });
    Each("""
        SELECT channel_id,model,coalesce(priority,0),coalesce(weight,0),"group",enabled FROM abilities ORDER BY channel_id,model
        """, r =>
    {
        var id = r.GetInt64(0);
        if (!mappings.TryGetValue(id, out var map)) return;
        Require(r.GetString(4) == "default", "unsupported route group");
        if (!r.GetBoolean(5)) { warnings.Add($"disabled binding on channel {id} omitted"); return; }
        string name = r.GetString(1);
        Require(modelIds.ContainsKey(name), "missing model price");
        Run("INSERT INTO channel_models(channel_id,model_id,upstream,priority,weight) VALUES($0,$1,$2,$3,$4)",
            id, modelIds[name], map.GetValueOrDefault(name, name), r.GetInt32(2), Math.Max(1, r.GetInt32(3)));
        bindings++;
    });
    Require(channels > 0 && bindings > 0, "no routes");
    tx.Commit();
    var folder = Path.GetFullPath(args[2]);
    if (args[1] == "--apply")
    {
        Require(!Directory.Exists(folder) && !File.Exists(folder), "destination must be new");
        string stage = folder + ".staging-" + Guid.NewGuid().ToString("N");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(stage, "gateway.db"), Pooling = false }.ToString()))
        {
            target.Open();
            db.BackupDatabase(target);
        }
        Verify(stage);
        Directory.Move(stage, folder);
    }
    if (args[1] == "--verify") Verify(folder);
    void Verify(string dir)
    {
        using var existing = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "gateway.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        existing.Open();
        foreach (string table in new[] { "users", "api_keys", "models", "channels", "channel_models", "imports", "ledger", "preferences" })
        {
            string sql = table == "ledger" ? "SELECT user_id,delta,balance,reason FROM ledger ORDER BY id" : "SELECT * FROM " + table + " ORDER BY rowid";
            using var a = db.CreateCommand(); using var b = existing.CreateCommand();
            a.CommandText = b.CommandText = sql;
            using var left = a.ExecuteReader(); using var right = b.ExecuteReader();
            while (left.Read())
            {
                Require(right.Read() && left.FieldCount == right.FieldCount, "different " + table);
                for (int i = 0; i < left.FieldCount; i++) Require(Equals(left[i], right[i]), "different " + table);
            }
            Require(!right.Read(), "unexpected " + table);
        }
    }
    Console.WriteLine(JsonSerializer.Serialize(new Report(args[1], accounts, keys, channels, bindings, total, plan.Currency, warnings, suggestions), MigrationJson.Default.Report));
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex is PlanError ? "Migration blocked: " + ex.Message : "Migration failed: " + ex.GetType().Name + ". Check the source schema, plan and destination.");
    return 1;
}
record Plan(long QuotaPerUnit, string Currency, Dictionary<string, Price> Prices, Dictionary<long, Route> Channels, bool QuarantineRestrictedKeys = false);
record Price(long Input, long Output, long Read, long Write);
record Route(string[] Protocols, string? BaseUrl = null, bool Maintenance = false, bool Retry = false);
sealed class PlanError(string reason) : Exception(reason);

record Report(string Mode, int Accounts, int Keys, int Channels, int Bindings, long TotalMicroUnits,
    [property: JsonPropertyName("Currency")] string Currency, List<string> Warnings, List<string> Suggestions);
record Analysis(string Source, Dictionary<string, long> Counts, List<string> Blockers, List<string> Warnings);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(Plan))]
[JsonSerializable(typeof(Report))]
[JsonSerializable(typeof(Analysis))]
[JsonSerializable(typeof(Site))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
partial class MigrationJson : JsonSerializerContext;
