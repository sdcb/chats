using Chats;
using System.Data.Common;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Npgsql;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args is ["--version"]) { Console.WriteLine(BuildInfo.Version); return 0; }
if (args is ["--help" or "-h"] or ["new-api", "--help" or "-h"]) { Console.WriteLine(MigrateCommand.Help); return 0; }
MigrateCommand options;
try { options = MigrateCommand.Parse(args); }
catch (ArgumentException e) { Console.Error.WriteLine(e.Message + " See 'chats migrate --help'."); return 2; }

try
{
    SqliteRuntime.Initialize();
    var wizard = new Wizard(options);
    using var source = wizard.Source();
    Console.Error.WriteLine("Reading New API snapshot and checking import compatibility...");
    source.Open();
    using DbTransaction tx = source is SqliteConnection local
        ? local.BeginTransaction(deferred: true)
        : source.BeginTransaction(System.Data.IsolationLevel.RepeatableRead);
    if (source is NpgsqlConnection pg)
    {
        using var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", pg, (NpgsqlTransaction)tx);
        readOnly.ExecuteNonQuery();
    }
    var columns = Inspection.CheckSchema(source, tx);
    using var db = new SqliteConnection("Data Source=:memory:");
    db.Open();
    int accounts = 0, keys = 0, channels = 0, bindings = 0, disabledKeys = 0, reviewChannels = 0, disabledModels = 0;
    var warnings = new List<string>();
    long total = 0;
    void Require(bool ok, string reason)
    {
        if (!ok) throw new ImportError(reason);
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

    var settings = new Dictionary<string, string>();
    Each("""
        SELECT key,value FROM options WHERE key IN ('QuotaPerUnit','GroupRatio','ModelPrice',
            'ModelRatio','CompletionRatio','CacheRatio','CreateCacheRatio','billing_setting.billing_mode','billing_setting.billing_expr')
        """, r => settings[r.GetString(0)] = r[1].ToString()!);
    var pricing = new Pricing(settings, warnings);
    Run("PRAGMA foreign_keys=ON; CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, installed INTEGER NOT NULL, checksum TEXT)");
    var assembly = typeof(Report).Assembly;
    int version = 0;
    foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order())
    {
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        string sql = reader.ReadToEnd().Replace("\r\n", "\n");
        Run(sql);
        Run("INSERT INTO schema_migrations VALUES($0,unixepoch(),$1)", ++version, Digest(sql));
    }
    var vault = new KeyVault();
    Run("INSERT INTO preferences VALUES('vault',$0)", vault.Fingerprint);
    Run("DELETE FROM users");
    var site = SiteImport.Read(source, tx, warnings);
    Run("INSERT INTO preferences VALUES('site',$0)", JsonSerializer.Serialize(site with { Currency = null }, MigrationJson.Default.Site));
    Run("INSERT INTO preferences VALUES('currency',$0)", site.Currency);

    var restrictedUsers = new HashSet<long>();
    void Restrict(string table, string filter)
    {
        var field = columns.Contains(table + ".user_id") ? "user_id" : "NULL";
        Each($"SELECT {field} FROM {table} WHERE {filter}", r =>
        {
            Require(!r.IsDBNull(0), $"Cannot identify affected accounts in {table}.");
            restrictedUsers.Add(r.GetInt64(0));
        });
    }
    Restrict("two_fas", "is_enabled AND deleted_at IS NULL");
    Restrict("user_subscriptions", "status='active'");
    var users = new Dictionary<long, long>();
    // Select a usable owner first. Unsupported identities retain their balance without access.
    var rows = new List<(long Id, string Login, string Hash, int Role, bool Enabled, long Balance, string? Email)>();
    Each("""
        SELECT id,username,password,role,status,quota,email,"group"
        FROM users WHERE deleted_at IS NULL ORDER BY id
        """, r =>
    {
        long id = r.GetInt64(0);
        int role = r.GetInt32(3);
        string hash = r[2].ToString()!;
        bool supported = role is 1 or 10 or 100 && r[7].ToString() is "" or "default" &&
            !restrictedUsers.Contains(id) && Inspection.SupportedPassword(hash);
        if (!supported)
        {
            warnings.Add($"User {id} disabled. Review role, group, password format, MFA or subscription.");
            restrictedUsers.Add(id);
        }
        rows.Add((id, r.GetString(1), hash, role, supported && r.GetInt32(4) == 1, pricing.Money(r.GetInt64(5)), r.IsDBNull(6) ? null : r.GetString(6)));
    });
    Require(rows.Any(u => u.Role == 100 && u.Enabled), "No usable active root. Check MFA, subscriptions, group and password format.");
    foreach (var u in rows.OrderByDescending(u => u.Role == 100 && u.Enabled))
    {
        total = checked(total + u.Balance);
        int mapped = ++accounts;
        users.Add(u.Id, mapped);
        Run("INSERT INTO users(id,name,password,role,enabled,balance,email) VALUES($0,$1,$2,$3,$4,$5,$6)",
            mapped, u.Login, u.Hash, u.Role is 10 or 100 ? u.Role : 1, u.Enabled, u.Balance, u.Email);
        if (u.Balance != 0) Run("INSERT INTO ledger(user_id,created,delta,balance,reason) VALUES($0,unixepoch(),$1,$1,'New API opening balance')", mapped, u.Balance);
        Link("user", u.Id, mapped);
    }
    var owners = new Dictionary<long, long>();
    var created = columns.Contains("tokens.created_time") ? "created_time" : "NULL";
    Each($"""
        SELECT id,user_id,name,key,status,expired_time,unlimited_quota,remain_quota,
          model_limits_enabled,model_limits,allow_ips,"group",{created} FROM tokens WHERE deleted_at IS NULL ORDER BY id
        """, r =>
    {
        long id = r.GetInt64(0), owner = r.GetInt64(1);
        if (!users.TryGetValue(owner, out var user)) { warnings.Add($"Orphan key {id} skipped."); return; }
        string key = r[3].ToString()!;
        if (key.Length < 12 || key.Any(char.IsWhiteSpace)) { warnings.Add($"Invalid key {id} skipped."); return; }
        bool limited = r.GetBoolean(8);
        var names = r[9].ToString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool restricted = restrictedUsers.Contains(owner) || !string.IsNullOrWhiteSpace(r[10].ToString()) ||
            r[11].ToString() is not ("" or "default") || limited && names.Length == 0;
        if (restricted) { disabledKeys++; warnings.Add($"Restricted key {id} imported disabled."); }
        var models = limited ? JsonSerializer.Serialize(names, MigrationJson.Default.StringArray) : null;
        Run("""
            INSERT INTO api_keys(id,user_id,name,prefix,digest,enabled,expires,budget,models,imported,protected_key,suffix,created,restricted)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,1,$9,$10,$11,$12)
            """, id, user, r.GetString(2), "sk-" + key[..6], Digest("sk-" + key), !restricted && r.GetInt32(4) == 1,
            r.GetInt64(5) < 0 ? null : r.GetInt64(5), r.GetBoolean(6) ? null : pricing.Money(r.GetInt64(7)), models,
            vault.Protect("sk-" + key, user, Digest("sk-" + key)), key[^4..], r.IsDBNull(12) ? null : r.GetInt64(12), restricted);
        owners[id] = user;
        Link("key", id, id);
        keys++;
    });

    var mappings = new Dictionary<long, Dictionary<string, string>>();
    string type = columns.Contains("channels.type") ? "type" : "0";
    Each($$"""
        SELECT id,name,base_url,key,status,model_mapping,
        coalesce(header_override,'') NOT IN ('','{}') OR coalesce(param_override,'') NOT IN ('','{}'),
        channel_info,{{type}} FROM channels ORDER BY id
        """, r =>
    {
        long id = r.GetInt64(0);
        int kind = r.IsDBNull(8) ? 0 : r.GetInt32(8);
        string url = r[2].ToString()!.Trim().TrimEnd('/');
        string secret = r[3].ToString()!;
        bool needsReview = false;
        void Disable(string reason)
        {
            warnings.Add($"Channel {id} disabled for review: {reason}.");
            needsReview = true;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.Query != "" || uri.UserInfo != "" || uri.Fragment != "")
        {
            Disable("configure a valid base URL");
            url = "https://unconfigured.invalid/v1";
        }
        else if (!url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) url += "/v1";
        if (r.GetBoolean(6)) Disable("request overrides require review");
        if (Inspection.MultiKey(r[7].ToString()) || secret.Any(char.IsControl))
        {
            Disable("multiple keys cannot be combined, configure one key");
            secret = "";
        }
        string protocols = kind switch
        {
            1 or 62 or 63 => "chat,chat-stream",
            14 => "messages,messages-stream,count",
            _ => ""
        };
        if (protocols == "") Disable("verify protocol capabilities");
        try
        {
            string mapping = r[5].ToString()!;
            mappings[id] = string.IsNullOrWhiteSpace(mapping) ? new() : JsonSerializer.Deserialize(mapping, MigrationJson.Default.DictionaryStringString) ?? new();
        }
        catch (JsonException) { mappings[id] = new(); Disable("invalid model mapping"); }
        if (needsReview) reviewChannels++;
        Run("INSERT INTO channels(id,name,base_url,secret,enabled,protocols) VALUES($0,$1,$2,$3,$4,$5)",
            id, r.GetString(1), url, secret, r.GetInt32(4) == 1 && !needsReview, protocols);
        Link("channel", id, id);
        channels++;
    });
    var modelIds = new Dictionary<string, int>();
    Each("""
        SELECT channel_id,model,coalesce(priority,0),coalesce(weight,0),"group",enabled FROM abilities ORDER BY channel_id,model
        """, r =>
    {
        long id = r.GetInt64(0);
        if (!mappings.TryGetValue(id, out var map)) { warnings.Add($"Missing channel {id}. Binding skipped."); return; }
        if (r[4].ToString() != "default" || !r.GetBoolean(5))
        {
            warnings.Add($"Disabled or non-default binding on channel {id} skipped.");
            return;
        }
        string name = r.GetString(1);
        if (!modelIds.TryGetValue(name, out int mid))
        {
            mid = modelIds.Count + 1;
            modelIds.Add(name, mid);
            var price = pricing.For(name);
            if (price == null)
            {
                disabledModels++;
                warnings.Add($"Model {mid} disabled. Review missing or unsupported prices.");
            }
            Run("INSERT INTO models(id,name,input_price,output_price,rates,enabled) VALUES($0,$1,$2,$3,$4,$5)",
                mid, name, price?.Input ?? 0, price?.Output ?? 0, price == null ? null : JsonSerializer.Serialize(price, MigrationJson.Default.Price), price != null);
        }
        Run("INSERT INTO channel_models(channel_id,model_id,upstream,priority,weight) VALUES($0,$1,$2,$3,$4)",
            id, mid, map.GetValueOrDefault(name, name), r.GetInt32(2), Math.Max(1, r.GetInt32(3)));
        bindings++;
    });
    if (bindings == 0) warnings.Add("No eligible bindings. Configure routes before serving requests.");
    var history = new HistoryImport(source, tx, columns, pricing, users, owners);
    var totals = history.Measure(warnings);

    void Verify(string dir)
    {
        using var existing = DestinationStore.ReadOnly(Path.Combine(dir, "gateway.db"));
        using var check = existing.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        Require(check.ExecuteScalar() as string == "ok", "SQLite integrity check failed");
        check.CommandText = "PRAGMA foreign_key_check";
        Require(check.ExecuteScalar() == null, "SQLite foreign key check failed");
        history.Verify(existing, totals);
        foreach (string table in new[] { "users", "api_keys", "models", "channels", "channel_models", "imports", "preferences", "schema_migrations" })
        {
            using var a = db.CreateCommand(); using var b = existing.CreateCommand();
            a.CommandText = b.CommandText = "SELECT * FROM " + table + " ORDER BY rowid";
            using var left = a.ExecuteReader(); using var right = b.ExecuteReader();
            while (left.Read())
            {
                Require(right.Read() && left.FieldCount == right.FieldCount, "different " + table);
                for (int i = 0; i < left.FieldCount; i++) Require(Equals(left[i], right[i]), "different " + table);
            }
            Require(!right.Read(), "unexpected " + table);
        }
    }
    var report = new Report(accounts, keys, modelIds.Count, channels, bindings, disabledKeys, disabledModels, reviewChannels, total, site.Currency!, warnings, totals);
    var replace = wizard.Confirm(report);
    Console.Error.WriteLine("Writing and verifying Chats data...");
    var backup = DestinationStore.Install(wizard.Destination, replace, db, (target, stage) =>
    {
        vault.Save(stage);
        history.Copy(target, totals);
        tx.Commit();
        source.Close();
    }, Verify);
    if (options.Unattended)
        Console.WriteLine(JsonSerializer.Serialize(report with { Destination = wizard.Destination, Backup = backup }, MigrationJson.Default.Report));
    else
    {
        Console.WriteLine($"Imported and verified. Start Chats with: chats serve --data \"{wizard.Destination}\"");
        foreach (var warning in warnings.Skip(12)) Console.Error.WriteLine("  ! " + warning);
    }
    return 0;
}
catch (Exception ex)
{
    string message = ex switch
    {
        ImportError => ex.Message,
        PostgresException p => $"PostgreSQL rejected the operation (SQLSTATE {p.SqlState}). Check credentials, permissions and database.",
        NpgsqlException => "PostgreSQL connection failed. Check host, port and authentication.",
        SqliteException e => $"SQLite error {e.SqliteErrorCode}. Check the source backup, destination and duplicate records.",
        IOException => "Check destination permissions and stop any running instance before replacing data.",
        _ => $"Unexpected {ex.GetType().Name}. Check source schema and destination."
    };
    Console.Error.WriteLine("Migration stopped. " + message);
    return 1;
}
sealed class ImportError(string reason) : Exception(reason);
record Report(int Accounts, int Keys, int Models, int Channels, int Bindings, int RestrictedKeys, int DisabledModels,
    int ChannelsForReview, long TotalMicroUnits, string Currency, List<string> Warnings, HistoryTotals History, string? Destination = null, string? Backup = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Report))]
[JsonSerializable(typeof(Price))]
[JsonSerializable(typeof(Site))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, decimal>))]
partial class MigrationJson : JsonSerializerContext;
