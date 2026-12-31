using System.Diagnostics;
using static Fixtures.Helpers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Fixtures;

public sealed class Gateway : IDisposable
{
    public static string Repo => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
    public static string Rid => Environment.GetEnvironmentVariable("TEST_RID") ?? RuntimeInformation.RuntimeIdentifier;
    public static string Extension => OperatingSystem.IsWindows() ? ".exe" : "";
    public static string Tool => Path.Combine(Repo, "artifacts", "chats-migrate-" + Rid + Extension);
    public string Root { get; }
    public string Data => Path.Combine(Root, "data");
    public string Db => Path.Combine(Data, "gateway.db");
    public string Exe => Path.Combine(Root, "chats" + Extension);
    public string Url { get; } = $"http://127.0.0.1:{Helpers.FreePort()}";
    public string Admin { get; private set; } = "";
    public Dictionary<string, string> Env { get; } = new();
    public Child Server { get; private set; } = null!;
    readonly bool external;
    readonly HttpClient client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        MaxResponseDrainSize = 0
    })
    { Timeout = TimeSpan.FromSeconds(15) };

    public Gateway(string? binary = null, bool external = false)
    {
        this.external = external;
        binary ??= Path.Combine(Repo, "artifacts", external ? "external" : Rid, "chats" + Extension);
        if (!File.Exists(binary)) throw new FileNotFoundException($"Publish first with dotnet eng/Build.cs publish {Rid}", binary);
        Root = Directory.CreateTempSubdirectory("chats-tests-").FullName;
        File.Copy(binary, Exe);
        if (external)
        {
            var dir = Path.GetDirectoryName(binary)!;
            foreach (var file in Directory.GetFiles(Path.Combine(dir, "wwwroot"), "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(Root, Path.GetRelativePath(dir, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
        client.BaseAddress = new Uri(Url);
    }
    public Child Launch(params string[] args) => LaunchCore(false, args);
    public Output Interactive(string input, params string[] args)
    {
        using var child = LaunchCore(true, args);
        child.Input(input);
        return child.Finish();
    }
    Child LaunchCore(bool redirect, string[] args)
    {
        var info = new ProcessStartInfo(Exe) { WorkingDirectory = Root, RedirectStandardInput = redirect };
        foreach (string key in info.Environment.Keys.Where(k => k.StartsWith("CHATS_", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);
        info.Environment["CHATS_DATA"] = Data;
        info.Environment["ASPNETCORE_URLS"] = Url;
        foreach (var (key, value) in Env) info.Environment[key] = value;
        foreach (string arg in args) info.ArgumentList.Add(arg);
        return new(info);
    }
    public Output Run(params string[] args)
    {
        using var child = Launch(args);
        return child.Finish();
    }
    public string Cli(params string[] args)
    {
        var result = Run(args);
        if (result.ExitCode != 0) throw new InvalidOperationException($"{args[0]} exited {result.ExitCode}");
        return result.Stdout;
    }
    public JsonNode Command(params string[] args) => JsonNode.Parse(Cli(args))!;
    public async Task Start(params string[] args)
    {
        if (Server != null) throw new InvalidOperationException("Stop the previous instance before restarting");
        Server = Launch(args);
        var timer = Stopwatch.StartNew();
        await Helpers.Until(() => Server.Exited || Server.Lines.Any(x => x.Contains("Now listening")), 20);
        if (Server.Exited) throw new InvalidOperationException("Gateway failed to start");
        var bound = timer.ElapsedMilliseconds;
        var health = Call("/health");
        if (health.Text("status") != "ok" || health.Flag("embedded") == external) throw new InvalidOperationException("Unexpected health");
        Console.WriteLine($"Listen {bound} ms, health {timer.ElapsedMilliseconds} ms, embedded={!external}");
        Admin = File.ReadAllText(Path.Combine(Data, "admin.key")).Trim();
    }
    public void Stop()
    {
        Server?.Dispose();
        Server = null!;
    }
    public void Dispose()
    {
        Stop();
        client.Dispose();
        Directory.Delete(Root, true);
    }
    public HttpRequestMessage Request(string path, string? key = null, JsonNode? body = null)
    {
        var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (key != null) request.Headers.Authorization = new("Bearer", key);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }
    public HttpResponseMessage Send(HttpRequestMessage request, int status = 200)
    {
        var response = client.Send(request, HttpCompletionOption.ResponseHeadersRead);
        if ((int)response.StatusCode != status)
        {
            response.Dispose();
            throw new InvalidOperationException($"{request.RequestUri!.AbsolutePath} expected {status}, received {(int)response.StatusCode}");
        }
        return response;
    }
    public HttpResponseMessage Open(string path, string? key = null, JsonNode? body = null, int status = 200)
    {
        using var req = Request(path, key, body);
        return Send(req, status);
    }
    public static byte[] Read(HttpResponseMessage response)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return response.Content.ReadAsByteArrayAsync(timeout.Token).GetAwaiter().GetResult();
    }
    public byte[] Raw(string path, string? key = null, JsonNode? body = null, int status = 200)
    {
        using var response = Open(path, key, body, status);
        return Read(response);
    }
    public async Task<byte[]> Fetch(string path, string key, JsonNode body)
    {
        using var request = Request(path, key, body);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync();
    }
    public JsonNode Call(string path, string? key = null, JsonNode? body = null, int status = 200)
    {
        var bytes = Raw(path, key, body, status);
        return bytes.Length == 0 ? new JsonObject() : JsonNode.Parse(bytes)!;
    }
    public JsonNode Manage(string resource, JsonObject fields, int status = 200)
    {
        fields.TryAdd("enabled", true);
        return Call("/api/manage/" + resource, Admin, fields, status);
    }
    readonly Dictionary<long, (string Name, string Password)> accounts = new();
    public long Add(string resource, params (string, JsonNode?)[] fields)
    {
        var body = Helpers.Obj(fields);
        if (resource == "users") body.TryAdd("password", Guid.NewGuid().ToString("N"));
        var id = Manage(resource, body).Number("id");
        if (resource == "users") accounts[id] = (body.Text("name"), body.Text("password"));
        return id;
    }
    public JsonNode AsOwner(long user, string resource, JsonObject body, int status = 200)
    {
        var account = accounts[user];
        using var login = Request("/api/login", body: Helpers.Obj(("name", account.Name), ("password", account.Password)));
        login.Headers.Add("X-Chats", "1");
        using var response = Send(login, 204);
        using var request = Request("/api/manage/" + resource, body: body);
        request.Headers.Add("Cookie", response.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        request.Headers.Add("X-Chats", "1");
        using var result = Send(request, status);
        return JsonNode.Parse(Read(result))!;
    }
    public string Key(long user, string name = "Test") => AsOwner(user, "keys", Helpers.Obj(("userId", user), ("name", name))).Text("key");
    public JsonNode Overview() => Call("/api/overview?scope=all", Admin);
    public JsonNode Monitor() => Call("/api/monitor", Admin);
}
