using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Chats;

record Login(string? Name, string? Password, string? Current);
record Profile(long Id, string Name, UserRole Role, long Balance, string? Email, bool HasPassword)
{
    public bool Admin => Role is UserRole.Admin or UserRole.Root;
}
sealed partial class Store
{
    static string Encode(string? password)
    {
        if (password is not { Length: >= 12 and <= 256 }) throw new ArgumentException("Password must have 12–256 characters.");
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        return Convert.ToHexString(salt) + ":" + Convert.ToHexString(Derive(password, salt));
    }
    static byte[] Derive(string value, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(value, salt, 600000, HashAlgorithmName.SHA256, 32);
    static bool Verify(string? password, string? encoded)
    {
        if (encoded?.StartsWith('$') == true)
        {
            if (password is not { Length: > 0 and <= 256 }) return false;
            try
            {
                if (encoded.Length == 60 && encoded.StartsWith("$2", StringComparison.Ordinal) &&
                   int.TryParse(encoded.AsSpan(4, 2), out int cost) && cost is >= 4 and <= 14)
                    return Encoding.UTF8.GetByteCount(password) <= 72 && BCrypt.Net.BCrypt.Verify(password, encoded);
                if (!encoded.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", StringComparison.Ordinal)) return false;
                var parts = encoded.Split('$');
                if (parts.Length != 6 || parts[4].Length != 22 || parts[5].Length != 43) return false;
                using var argon = new Konscious.Security.Cryptography.Argon2id(Encoding.UTF8.GetBytes(password))
                { Salt = Convert.FromBase64String(parts[4] + "=="), MemorySize = 19456, Iterations = 2, DegreeOfParallelism = 1 };
                return CryptographicOperations.FixedTimeEquals(argon.GetBytes(32), Convert.FromBase64String(parts[5] + "="));
            }
            catch (Exception e) when (e is FormatException or ArgumentException or BCrypt.Net.SaltParseException) { return false; }
        }
        var pair = encoded?.Split(':');
        if (password is not { Length: > 0 and <= 256 }) return false;
        var actual = Derive(password, pair == null ? new byte[16] : Convert.FromHexString(pair[0]));
        return pair != null && CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(pair[1]));
    }

    public void Audit(long actor, string action, long target) =>
        Run("INSERT INTO audit(created,actor,action,target) VALUES($p0,$p1,$p2,$p3)", Now, actor, action, target);
    public Profile? ProfileFor(long id) =>
        Read("SELECT id,name,role,balance,email,password IS NOT NULL FROM users WHERE id=$p0 AND enabled",
            r => new Profile(r.GetInt64(0), r.GetString(1), (UserRole)r.GetInt32(2), r.GetInt64(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), id).SingleOrDefault();
    public Identity? Cookie(string? cookie) => string.IsNullOrEmpty(cookie) ? null :
        Read("SELECT u.id,u.unlimited OR u.balance>0,u.role,u.name FROM users u JOIN sessions s ON s.user_id=u.id WHERE s.digest=$p0 AND s.expires>$p1 AND u.enabled",
            r => new Identity(r.GetInt64(0), null, r.GetBoolean(1), (UserRole)r.GetInt32(2), r.GetString(3)), Hash(cookie), Now).SingleOrDefault();
    public string? SignIn(Login login, bool bootstrap)
    {
        var row = Read("SELECT id,password FROM users WHERE name=$p0 AND enabled", r => (Id: r.GetInt64(0), Password: r.IsDBNull(1) ? null : r.GetString(1)), login.Name).SingleOrDefault();
        if (!(bootstrap && row.Id == 1 && row.Password == null) && !Verify(login.Password, row.Password)) return null;
        string? upgraded = row.Password?.StartsWith('$') == true && login.Password is { Length: >= 12 } ? Encode(login.Password) : null;
        return Atomic(() =>
        {
            if (Number("SELECT count(*) FROM users WHERE id=$p0 AND enabled AND password IS $p1", row.Id, row.Password) != 1) return null;
            if (upgraded != null) Run("UPDATE users SET password=$p0 WHERE id=$p1", upgraded, row.Id);
            string token = NewKey();
            Run("DELETE FROM sessions WHERE expires<=$p0", Now);
            Run("INSERT INTO sessions VALUES($p0,$p1,$p2)", Hash(token), row.Id, Now + 86400 * 7);
            Audit(row.Id, "login", row.Id);
            return token;
        });
    }
    public void Logout(string token) => Run("DELETE FROM sessions WHERE digest=$p0", Hash(token));
    public void Password(long id, Login input, bool bootstrap)
    {
        var old = Read("SELECT password FROM users WHERE id=$p0", r => r.IsDBNull(0) ? null : r.GetString(0), id).Single();
        if (!(id == 1 && old == null && bootstrap) && !Verify(input.Current, old)) throw new ArgumentException("Invalid current password.");
        string hash = Encode(input.Password);
        Atomic(() =>
        {
            if (Run("UPDATE users SET password=$p0 WHERE id=$p1 AND password IS $p2", hash, id, old) != 1) throw new ArgumentException("Account changed.");
            Run("DELETE FROM sessions WHERE user_id=$p0", id);
            Audit(id, "password", id);
            return true;
        });
    }
    public bool Bootstrap() => Number("SELECT count(*) FROM users WHERE id=1 AND password IS NULL") == 1;

    public Overview Dashboard(Identity caller, long before, IQueryCollection query)
    {
        var me = ProfileFor(caller.UserId)!;
        var list = Models(caller.UserId).Data;
        if (caller.Admin) return Snapshot(before, query["user"].ToString(), query["model"].ToString(), query["channel"].ToString(), query["scope"] == "all") with { Me = me, Available = list, Keys = Keys(caller.UserId) };
        return new Overview([], list.Select((m, i) => new Model(i + 1, m.Id, 0, 0, true)).ToArray(), [],
            Read("SELECT id,name,balance,unlimited,enabled,role,email FROM users WHERE id=$p0", AccountRow, caller.UserId),
            Keys(caller.UserId), [], [], [])
        { Me = me, Available = list };
    }
    KeyInfo[] Keys(long user) => Read("""
        SELECT k.id,k.user_id,k.name,k.prefix,k.enabled,k.expires,k.budget,k.models,k.suffix,k.created,k.protected_key IS NOT NULL,k.restricted,
               coalesce(a.spent,0),a.latest FROM api_keys k LEFT JOIN
               (SELECT token,sum(cost) spent,max(latest) latest FROM activity WHERE owner=$p0 GROUP BY token) a ON k.id=a.token
        WHERE k.user_id=$p0 AND deleted IS NULL ORDER BY k.id DESC
        """, r => new KeyInfo(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), Optional(r, 5), Optional(r, 6), Str(r, 7),
            Str(r, 8), Optional(r, 9), r.GetBoolean(10), r.GetBoolean(11), r.GetInt64(12), Optional(r, 13)), user);
    static Account AccountRow(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetBoolean(3), r.GetBoolean(4), (UserRole)r.GetInt32(5), r.IsDBNull(6) ? null : r.GetString(6));
}

static class Access
{
    public const string Session = "chats.session";
    public static Identity? Current(HttpContext ctx) => ctx.Items["caller"] as Identity;
    public static string Key(HttpContext ctx)
    {
        var value = ctx.Request.Headers.Authorization.ToString();
        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..] : ctx.Request.Headers["x-api-key"].ToString();
    }

    public static void Map(WebApplication app, string path, byte[] digest)
    {
        bool Master(string? input) => input is { Length: > 0 and <= 256 } && CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(Encoding.UTF8.GetBytes(input)));
        app.Use(async (ctx, next) =>
        {
            var route = ctx.Request.Path;
            bool gateway = route.StartsWithSegments("/v1");
            if (ctx.GetEndpoint() is not RouteEndpoint { Order: < int.MaxValue } || (!gateway && !route.StartsWithSegments("/api"))) { await next(ctx); return; }
            if ((route.Equals("/api/catalog") || route.Equals("/api/site") || route.Equals("/api/site/icon.svg")) && HttpMethods.IsGet(ctx.Request.Method)) { await next(ctx); return; }
            var key = Key(ctx);
            bool login = route.Equals("/api/login");
            Identity? caller;
            if (gateway && key != "")
            {
                Perf.Inference.Value = route != "/v1/models";
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                caller = Engine.Live.Data.Authenticate(key);
                Perf.Mark("auth",start);
            }
            else using (var db = new Store(path))
            {
                if (key != "") caller = Master(key) && db.Bootstrap() ? new Identity(1, null, true, UserRole.Root) : null;
                else caller = db.Cookie(ctx.Request.Cookies[Session]);
            }
            if (!login && caller == null) { await WebError.Send(ctx, 401, "Authentication required."); return; }
            if ((login || key == "") && !HttpMethods.IsGet(ctx.Request.Method) &&
                (ctx.Request.Headers["X-Chats"] != "1" || !ctx.Request.HasJsonContentType()))
            { await WebError.Send(ctx, 403, "Use the same-origin application."); return; }
            ctx.Items["caller"] = caller;
            await next(ctx);
        });
        var limiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
        app.Lifetime.ApplicationStopped.Register(limiter.Dispose);
        app.MapPost("/api/login", new RequestDelegate(async ctx =>
        {
            using var lease = limiter.AttemptAcquire(ctx);
            if (!lease.IsAcquired) { ctx.Response.Headers.RetryAfter = "60"; await WebError.Send(ctx, 429, "Try again later."); return; }
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.Login, ctx.RequestAborted) ?? throw new ArgumentException("Missing credentials.");
            using var db = new Store(path);
            string? session = db.SignIn(input, Master(input.Password));
            if (session == null) { await WebError.Send(ctx, 401, "Invalid credentials."); return; }
            ctx.Response.Cookies.Append(Session, session, new CookieOptions { HttpOnly = true, Secure = ctx.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromDays(7) });
            ctx.Response.StatusCode = 204;
        }));
        app.MapPost("/api/logout", new RequestDelegate(ctx =>
        {
            using var db = new Store(path);
            db.Logout(ctx.Request.Cookies[Session] ?? "");
            ctx.Response.Cookies.Delete(Session, new CookieOptions { Path = "/" });
            ctx.Response.StatusCode = 204;
            return Task.CompletedTask;
        }));
        app.MapPost("/api/password", new RequestDelegate(async ctx =>
        {
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.Login, ctx.RequestAborted) ?? throw new ArgumentException("Missing password.");
            using var db = new Store(path);
            db.Password(Current(ctx)!.UserId, input, Master(input.Current));
            ctx.Response.Cookies.Delete(Session, new CookieOptions { Path = "/" });
            ctx.Response.StatusCode = 204;
        }));
    }
}
