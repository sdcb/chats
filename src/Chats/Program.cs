using Chats;
using Microsoft.Data.Sqlite;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

#if STATIC_SQLITE
SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
#else
if (OperatingSystem.IsLinux())
{
    // Runtime packages include the versioned soname. The unversioned symlink is a development file.
    NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_sqlite3).Assembly,
        (name, _, _) => name == "sqlite3" ? NativeLibrary.Load("libsqlite3.so.0") : IntPtr.Zero);
}
SQLitePCL.raw.SetProvider(OperatingSystem.IsWindows()
    ? new SQLitePCL.SQLite3Provider_winsqlite3() : new SQLitePCL.SQLite3Provider_sqlite3());
#endif
var config = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath("chats.json"), optional: true)
    .AddEnvironmentVariables("CHATS_").AddCommandLine(args).Build();
string folder = Path.GetFullPath(config["data"] ?? "data");
string legacy = Path.Combine(folder, "chats.db");
string path = File.Exists(legacy) ? legacy : Path.Combine(folder,"gateway.db");
if (args is ["serve", ..]) args = args[1..];
else if (args.Length > 0 && args[0] != "--urls" && !args[0].StartsWith("--urls=", StringComparison.Ordinal))
{
    Operations.Run(args, path);
    return;
}
Operations.EnsureFolder(folder);
var builder = WebApplication.CreateSlimBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
if (config["urls"] is string urls) builder.WebHost.UseUrls(urls);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
});
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
    builder.WebHost.UseUrls("http://127.0.0.1:5000");
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
var app = builder.Build();

Store.Initialize(path);

var admin = Environment.GetEnvironmentVariable("CHATS_ADMIN_KEY");
if (admin is null)
{
    var keyFile = Path.Combine(folder, "admin.key");
    if (!File.Exists(keyFile))
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new StreamWriter(new FileStream(keyFile, options));
        file.Write(Store.NewKey());
    }
    admin = File.ReadAllText(keyFile).Trim();
    Console.WriteLine($"Admin key file: {keyFile}");
}
if (admin.Length < 24 || admin.Any(char.IsWhiteSpace)) throw new InvalidOperationException("CHATS_ADMIN_KEY must be at least 24 characters without whitespace.");
byte[] adminDigest = Convert.FromHexString(Store.Hash(admin));
var ui = new Frontend();
using var client = new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    ConnectTimeout = TimeSpan.FromSeconds(15),
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    UseProxy = false
})
{ Timeout = Timeout.InfiniteTimeSpan };

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers.CacheControl = "no-store";
    try { await next(ctx); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        var (status, message) = ex switch
        {
            BadHttpRequestException bad => (bad.StatusCode, "Invalid request or payload too large."),
            JsonException => (400, "Malformed JSON."),
            ArgumentException arg => (400, arg.Message),
            SqliteException { SqliteErrorCode: 19 } => (409, "Duplicate name or invalid reference."),
            _ => (500, "Internal server error.")
        };
        if (status == 500) app.Logger.LogError("Request failure: {Type}", ex.GetType().Name);
        await WebError.Send(ctx, status, message);
    }
});

app.MapGet("/health", new RequestDelegate((HttpContext ctx) =>
{
    using var db = new Store(path);
    bool healthy = db.Healthy();
    if (!healthy) ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    return ctx.Response.WriteAsJsonAsync(new Health(healthy ? "ok" : "error", Operations.Version, ui.Embedded), Wire.Default.Health);
}));

app.MapGet("/api/overview", new RequestDelegate(async (HttpContext ctx) =>
{
    if (!await Admin(ctx)) return;
    long.TryParse(ctx.Request.Query["before"], out var before);
    using var db = new Store(path);
    var snapshot = db.Snapshot(before);
    await ctx.Response.WriteAsJsonAsync(snapshot, Wire.Default.Overview);
}));
app.MapPost("/api/manage/{resource}", new RequestDelegate(async (HttpContext ctx) =>
{
    if (!await Admin(ctx)) return;
    if (!ctx.Request.HasJsonContentType())
    {
        await WebError.Send(ctx, 415, "Expected application/json.");
        return;
    }
    Change? change = await ctx.Request.ReadFromJsonAsync(Wire.Default.Change, ctx.RequestAborted);
    if (change == null) throw new ArgumentException("Missing request body.");
    using var db = new Store(path);
    var result = db.Change(ctx.Request.RouteValues["resource"]!.ToString()!, change);
    await ctx.Response.WriteAsJsonAsync(result, Wire.Default.Result);
}));
app.MapGet("/v1/models", new RequestDelegate(async (HttpContext ctx) =>
{
    using var db = new Store(path);
    if (db.Authenticate(Bearer(ctx)) == null) { await WebError.Send(ctx, 401, "Invalid API key."); return; }
    await ctx.Response.WriteAsJsonAsync(db.Models(), Wire.Default.ModelList);
}));
app.MapPost("/v1/chat/completions", new RequestDelegate(async (HttpContext ctx) =>
{
    Identity? caller;
    using (var db = new Store(path)) caller = db.Authenticate(Bearer(ctx));
    if (caller == null) { await WebError.Send(ctx, 401, "Invalid API key."); return; }
    if (!caller.CanSpend) { await WebError.Send(ctx, 402, "Insufficient balance."); return; }
    await Proxy.Forward(ctx, caller, path, client);
}));
app.MapPost("/api/play", new RequestDelegate(async (HttpContext ctx) =>
{
    if (await Admin(ctx)) await Proxy.Forward(ctx, new Identity(1, null, true), path, client);
}));
app.MapFallback("/{**path}", ui.Serve);
await app.RunAsync();

static string Bearer(HttpContext ctx)
{
    string value = ctx.Request.Headers.Authorization.ToString();
    return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..] : "";
}
async Task<bool> Admin(HttpContext ctx)
{
    if (CryptographicOperations.FixedTimeEquals(adminDigest, Convert.FromHexString(Store.Hash(Bearer(ctx))))) return true;
    await WebError.Send(ctx, 401, "Invalid administrator key.");
    return false;
}

static class WebError
{
    public static Task Send(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new Failure(new Problem(message, status >= 500 ? "server_error" : "invalid_request_error")), Wire.Default.Failure);
    }
}
