using Chats;
using Chats.Transport;
using SQLitePCL;
using Microsoft.Data.Sqlite;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

var startup = System.Diagnostics.Stopwatch.StartNew();
if (args is ["migrate", ..])
{
    Environment.ExitCode = await MigrationLauncher.Run(args[1..]);
    return;
}
if (args is ["serve", "--service-root", var working, ..]) Directory.SetCurrentDirectory(working);
SqliteRuntime.Initialize();
bool takeover = args.Contains("--take-over");
args = args.Where(x => x != "--take-over").ToArray();
var config = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath("chats.json"), optional: true)
    .AddEnvironmentVariables("CHATS_")
    .AddCommandLine(args, new Dictionary<string, string> { ["--log-format"] = "log_format" }).Build();
string folder = Path.GetFullPath(config["data"] ?? "data");
string path = Path.Combine(folder, "gateway.db");
if (args is ["serve", ..]) args = args[1..];
else if (args.Length > 0 && args[0].Split('=')[0] is not ("--urls" or "--log-format" or "--data"))
{
    args = args.Where((a, i) => a != "--data" && !a.StartsWith("--data=") && (i == 0 || args[i - 1] != "--data")).ToArray();
    if (args is ["status" or "cache" or "reload" or "billing", ..]) args = args.Where(a => a != "--json").ToArray();
    if (args is ["service", ..])
    {
        Environment.ExitCode = Services.Manage(args, folder);
        return;
    }
    if (args is ["sql", ..] || Control.Handles(args))
    {
        try
        {
            if (args is ["sql", ..])
            {
                var sql = args.Skip(1).Where(a => a != "--json").Single().Trim().TrimEnd(';');
                if (!sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) || sql.Contains(';') || sql.Contains((char)0))
                    throw new ArgumentException("Only one read-only SELECT is supported.");
                using var read = new Store(path, readOnly: true);
                Console.WriteLine(read.Rows(sql));
            }
            else
            {
                await using var remote = new Control(folder);
                Console.WriteLine(await remote.Invoke(args.Where(a => a != "--json").ToArray(), path));
            }
        }
        catch (Exception e) { Console.Error.WriteLine("Operation failed: " + e.Message); Environment.ExitCode = 1; }
        return;
    }
    Operations.Run(args, path);
    return;
}
var format = (config["log_format"] ?? config["logFormat"] ?? "text").ToLowerInvariant();
if (format is not ("text" or "json"))
{
    Console.Error.WriteLine("Use --log-format text or json.");
    Environment.ExitCode = 2;
    return;
}
RuntimeOptions.Configure(config);
Operations.EnsureFolder(folder);
// Keep a shared lease while serving so offline migration can detect running Unix instances too.
using var instanceLease = File.Open(Path.Combine(folder, ".chats.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
await using var control = new Control(folder);
if (!control.BeginTransition() || (!takeover && !control.Acquire()))
{
    Console.Error.WriteLine("This data directory is already active. Use chats serve --take-over to replace the instance.");
    Environment.ExitCode = 1; return;
}
if (takeover && !File.Exists(path)) { Console.Error.WriteLine("No instance to take over."); Environment.ExitCode = 1; return; }
var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMinutes(35));
#if WINDOWS_SERVICE
builder.Services.AddWindowsService(o => o.ServiceName = "Chats");
#endif
builder.Logging.ClearProviders();
builder.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.QueueFullMode = Microsoft.Extensions.Logging.Console.ConsoleLoggerQueueFullMode.DropWrite);
if (format == "json") builder.Logging.AddJsonConsole();
else builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
    options.ColorBehavior = Console.IsOutputRedirected
        ? Microsoft.Extensions.Logging.Console.LoggerColorBehavior.Disabled
        : Microsoft.Extensions.Logging.Console.LoggerColorBehavior.Default;
});
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
// Host logs a startup error before rethrowing it. Report startup exceptions once at the CLI boundary.
bool starting = true;
builder.Logging.AddFilter("Microsoft.Extensions.Hosting.Internal.Host",
    level => level >= LogLevel.Information && (!starting || level != LogLevel.Error));
if (config["urls"] is string urls) builder.WebHost.UseUrls(urls);
if (config["maxBodyMiB"] is string limit)
{
    if (!int.TryParse(limit, out var mb) || mb is < 1 or > 256) throw new ArgumentException("maxBodyMiB must be 1–256.");
    Proxy.BodyLimit = mb * 1024 * 1024;
}
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = Proxy.BodyLimit;
});
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
    builder.WebHost.UseUrls("http://127.0.0.1:5000");
if (config["port"] is string port)
{
    if (!int.TryParse(port, out int tcpPort) || tcpPort is < 1 or > 65535)
    {
        Console.Error.WriteLine("Port must be 1–65535.");
        Environment.ExitCode = 2; return;
    }
    builder.WebHost.UseUrls($"http://127.0.0.1:{tcpPort}");
}
var listenUrl = builder.Configuration["urls"]!;
if (Rights.Supported && !listenUrl.Contains(';') && Uri.TryCreate(listenUrl, UriKind.Absolute, out var target) &&
    target.Scheme == "http" && System.Net.IPAddress.TryParse(target.Host.Trim('[', ']'), out _))
    builder.Services.AddSingleton<IConnectionListenerFactory>(sp => control.Listener = new PortableListener(control.Bind, sp.GetRequiredService<ILogger<PortableListener>>()));
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
await using var app = builder.Build();

if (takeover)
{
    using var current = new Store(path, readOnly: true);
    if (!current.Healthy()) { Console.Error.WriteLine("A schema upgrade requires a cold restart."); Environment.ExitCode = 1; return; }
}
Store.Initialize(path);
using (var gateway = new Store(path)) gateway.OpenVault(folder);

string? setupFile = null;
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
    using var db = new Store(path);
    if (db.Bootstrap()) setupFile = keyFile;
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

await using var journal = new Journal(path, config, app.Logger);
using var engine = new Engine(path, config);
app.Use(async (ctx, next) =>
{
    control.Listener?.Started(ctx.Connection.Id);
    await next(ctx);
});
app.Use(Journal.AccessLog);
app.MapGet("/api/performance", new RequestDelegate(async ctx =>
{
    if (!Access.Current(ctx)!.Admin) throw new UnauthorizedAccessException();
    await ctx.Response.WriteAsJsonAsync(Perf.Report(), Wire.Default.JsonObject);
}));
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
            KeyNotFoundException => (404, "Not found."),
            UnauthorizedAccessException => (403, "Forbidden."),
            JsonException => (400, "Malformed JSON."),
            ArgumentException arg => (400, arg.Message),
            SqliteException { SqliteErrorCode: 19 } => (409, "Duplicate name or invalid reference."),
            _ => (500, "Internal server error.")
        };
        if (status == 500) Journal.SystemEvent("Request failure " + ex.GetType().Name, 500);
        await WebError.Send(ctx, status, message);
    }
});

app.UseWebSockets();
app.UseRouting();
app.MapGet("/v1/responses", new RequestDelegate(ctx => ResponsesSocket.Run(ctx, path)));
Access.Map(app, path, adminDigest);
HistoryApi.Map(app, path);
SiteApi.Map(app);
Workspace.Map(app, path);
journal.Map(app);
app.MapGet("/health", new RequestDelegate((HttpContext ctx) =>
{
    using var db = new Store(path);
    bool healthy = engine.Healthy && db.Healthy();
    if (!healthy) ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    return ctx.Response.WriteAsJsonAsync(new Health(healthy ? "ok" : "error", Operations.Version, ui.Embedded), Wire.Default.Health);
}));

app.MapGet("/api/overview", new RequestDelegate(async (HttpContext ctx) =>
{
    long.TryParse(ctx.Request.Query["before"], out var before);
    using var db = new Store(path);
    var snapshot = db.Dashboard(Access.Current(ctx)!, before, ctx.Request.Query);
    var display = engine.CurrentSite;
    await ctx.Response.WriteAsJsonAsync(snapshot with { Currency = display.Currency!, Decimals = display.Decimals!.Value }, Wire.Default.Overview);
}));
app.MapPost("/api/manage/{resource}", new RequestDelegate(async (HttpContext ctx) =>
{
    if (!ctx.Request.HasJsonContentType())
    {
        await WebError.Send(ctx, 415, "Expected application/json.");
        return;
    }
    Change? change = await ctx.Request.ReadFromJsonAsync(Wire.Default.Change, ctx.RequestAborted);
    if (change == null) throw new ArgumentException("Missing request body.");
    using var db = new Store(path);
    var result = engine.Modify(() => db.Change(ctx.Request.RouteValues["resource"]!.ToString()!, change, Access.Current(ctx)!));
    await ctx.Response.WriteAsJsonAsync(result, Wire.Default.Result);
}));
app.MapGet("/v1/models", new RequestDelegate(async (HttpContext ctx) =>
{
    using var db = new Store(path);
    var who = Access.Current(ctx)!;
    var list = db.Models(who.UserId);
    await ctx.Response.WriteAsJsonAsync(new ModelList(list.Data.Where(m => db.KeyAllows(who, m.Id)).ToArray()), Wire.Default.ModelList);
}));
app.MapGet("/api/attempts/{id}", new RequestDelegate(async ctx =>
{
    if (!Access.Current(ctx)!.Admin) throw new UnauthorizedAccessException();
    using var db = new Store(path);
    await ctx.Response.WriteAsJsonAsync(db.Attempts(ctx.Request.RouteValues["id"]!.ToString()!), Wire.Default.AttemptInfoArray);
}));
Capabilities.Map(app, path, client);
DraftChecks.Map(app, path, client);
app.MapPost("/api/probe", new RequestDelegate(async ctx =>
{
    var actor = Access.Current(ctx)!;
    if (!actor.Admin) throw new UnauthorizedAccessException();
    var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.ProbeInput, ctx.RequestAborted);
    if (input == null || input.Channel <= 0) throw new ArgumentException("Specify channel.");
    var result = await Diagnostics.Run(path, input, client, actor.UserId, ctx.RequestAborted);
    await ctx.Response.WriteAsJsonAsync(result, Wire.Default.ProbeArray);
}));
app.MapPost("/api/pools", new RequestDelegate(async ctx =>
{
    var actor = Access.Current(ctx)!;
    if (!actor.Admin) throw new UnauthorizedAccessException();
    var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.Pool, ctx.RequestAborted) ?? throw new ArgumentException("Missing pool.");
    using var db = new Store(path);
    engine.Modify(() => db.ConfigurePool(input, actor.UserId));
    ctx.Response.StatusCode = 204;
}));
app.MapGet("/api/route-load", new RequestDelegate(async ctx =>
{
    if (!Access.Current(ctx)!.Admin) { await WebError.Send(ctx, 403, "Forbidden."); return; }
    var limits = engine.Data.Policies.Where(p => p.Scope == "channel" && p.Mode == "enforce")
        .ToDictionary(p => p.Target, p => (int?)p.Capacity);
    var counts = Admission.Snapshot().Item1.CountBy(r => r.Channel).ToDictionary();
    var loads = counts.Keys.Union(limits.Keys)
        .Select(id => new RouteLoad(id, counts.GetValueOrDefault(id), limits.GetValueOrDefault(id))).ToArray();
    await ctx.Response.WriteAsJsonAsync(loads, Wire.Default.RouteLoadArray);
}));
app.MapGet("/api/concurrency/history", new RequestDelegate(async ctx =>
{
    if (!Access.Current(ctx)!.Admin) throw new UnauthorizedAccessException();
    var q = ctx.Request.Query;
    if (!int.TryParse(q["minutes"], out int minutes)) throw new ArgumentException("Invalid duration.");
    var result = PoolHistory.Read(path,q["pool"].ToString(),q["mode"].ToString(),minutes,q["users"] == "1");
    await ctx.Response.WriteAsJsonAsync(result, Wire.Default.PoolReport);
}));
app.MapGet("/api/monitor/{section?}", new RequestDelegate(async ctx =>
{
    if (!Access.Current(ctx)!.Admin) { await WebError.Send(ctx, 403, "Forbidden."); return; }
    using var db = new Store(path);
    await ctx.Response.WriteAsJsonAsync(db.Monitor(ctx.Request.RouteValues["section"]?.ToString() ?? "all"), Wire.Default.Dashboard);
}));
app.MapPost("/api/settle/{id}", new RequestDelegate(async ctx =>
{
    var actor = Access.Current(ctx)!;
    if (!actor.Admin) throw new UnauthorizedAccessException();
    var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.Settlement, ctx.RequestAborted);
    if (input?.Amount is not long amount) throw new ArgumentException("Specify a charge in micro-units.");
    using var db = new Store(path);
    engine.Modify(() => db.ResolveCharge(ctx.Request.RouteValues["id"]!.ToString()!, amount, actor.UserId, actor));
    ctx.Response.StatusCode = 204;
}));
app.MapGet("/api/receipts/{id}", new RequestDelegate(async ctx =>
{
    using var db = new Store(path);
    var receipt = db.GetReceipt(Access.Current(ctx)!.UserId, ctx.Request.RouteValues["id"]!.ToString()!);
    if (receipt == null) { ctx.Response.StatusCode = 404; return; }
    await ctx.Response.WriteAsJsonAsync(receipt, Wire.Default.Receipt);
}));
foreach (string endpoint in new[] { "chat/completions", "responses", "responses/compact", "messages", "messages/count_tokens" })
    app.MapPost("/v1/" + endpoint, new RequestDelegate(async (HttpContext ctx) =>
    {
        var caller = Access.Current(ctx)!;
        await Proxy.Forward(ctx, caller, path, client);
    }));
app.MapFallback("/{**path}", ui.Serve);
app.Lifetime.ApplicationStarted.Register(() =>
{
    var addresses = string.Join(", ", app.Urls);
    var runtime = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? ".NET" : "NativeAOT";
    var frontend = ui.Embedded ? "Embedded" : "External";
    var sqlite = SQLitePCL.raw.sqlite3_libversion().utf8_to_string();
    journal.Started();
    if (format == "text")
    {
        Console.WriteLine($"""

              Chats {Operations.Version}
              AI Gateway & Playground

              Runtime      {runtime} · {RuntimeInformation.RuntimeIdentifier}
              Database     SQLite {sqlite}
              Gateway      {path}
              Chats        {Store.Playground(path)}
              Logs         {Journal.FileName(path)}
              Frontend     {frontend}
            """);
        if (setupFile != null) Console.WriteLine($"  Admin key    {setupFile}");
        Console.WriteLine($"\n  Now listening on {addresses}\n  Ready in {startup.ElapsedMilliseconds} ms\n");
        return;
    }
    if (setupFile != null) app.Logger.LogInformation("Admin key file: {KeyFile}", setupFile);
    app.Logger.LogInformation("Chats {Version} | {Runtime} {Platform} | SQLite {SQLite} | Frontend: {Frontend}",
        Operations.Version, runtime, RuntimeInformation.RuntimeIdentifier, sqlite, frontend);
    app.Logger.LogInformation("Gateway: {Gateway} | Chats: {Chats} | Logs: {Logs}", path, Store.Playground(path), Journal.FileName(path));
    app.Logger.LogInformation("Now listening on {Addresses} | Ready in {ElapsedMs} ms", addresses, startup.ElapsedMilliseconds);
});
using var service = new OperationsService(path, config, client);
if (takeover)
{
    try { await control.Take(listenUrl); }
    catch (Exception e) { Console.Error.WriteLine("Takeover failed: " + e.Message); Environment.ExitCode = 1; return; }
}
engine.Activate();
app.MapGet("/health/live", new RequestDelegate(ctx => ctx.Response.WriteAsync("live")));
app.MapGet("/health/ready", new RequestDelegate(ctx =>
{
    ctx.Response.StatusCode = control.Ready && engine.Healthy && !engine.Draining ? 200 : 503;
    return Task.CompletedTask;
}));
try { await app.StartAsync(); }
catch (IOException ex) when (ex.InnerException is AddressInUseException ||
                             ex.GetBaseException() is SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
{
    var alternative = ex.Message.Contains(":5050", StringComparison.Ordinal) ? 5051 : 5050;
    var message = $"Chats: {ex.Message} Stop the other process or try: chats serve --urls http://127.0.0.1:{alternative}";
    Console.Error.WriteLine(format == "json"
        ? JsonSerializer.Serialize(new Failure(new Problem(message, "address_in_use")), Wire.Default.Failure)
        : message);
    Environment.ExitCode = 1;
    return;
}
finally { starting = false; }
await control.Start(app, listenUrl);
var mail = engine.Receive(app.Lifetime.ApplicationStopping);
await service.StartAsync(app.Lifetime.ApplicationStopping);
try { await app.WaitForShutdownAsync(); }
finally { await service.StopAsync(CancellationToken.None); await mail; }

static class WebError
{
    public static Task Send(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        if (ctx.Request.Path.StartsWithSegments("/v1/messages"))
        {
            string type = status switch { 401 => "authentication_error", 403 => "permission_error", 404 => "not_found_error", 429 => "rate_limit_error", >= 500 => "api_error", _ => "invalid_request_error" };
            return ctx.Response.WriteAsJsonAsync(new AnthropicFailure("error", new Problem(message, type)), Wire.Default.AnthropicFailure);
        }
        return ctx.Response.WriteAsJsonAsync(new Failure(new Problem(message, status >= 500 ? "server_error" : "invalid_request_error")), Wire.Default.Failure);
    }
}
