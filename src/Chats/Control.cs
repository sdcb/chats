using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Chats.Transport;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace Chats;

sealed class Control(string folder) : IAsyncDisposable
{
    readonly CancellationTokenSource stop = new();
    readonly string address = Path.Combine(folder, ".control");
    readonly string name = "chats-" + Guid.NewGuid().ToString("N");
    FileStream? ownership, transition;
    public bool BeginTransition()
    {
        try
        {
            transition = File.Open(Path.Combine(folder, ".takeover.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }
    Task? worker;
    NamedPipeClientStream? previous;
    Socket? imported;
    public PortableListener? Listener;
    public bool Ready { get; private set; }
    public bool Acquire()
    {
        try
        {
            ownership = File.Open(Path.Combine(folder, ".billing.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }
    public Socket Bind(EndPoint ep)
    {
        if (imported == null) return SocketTransportOptions.CreateDefaultBoundListenSocket(ep);
        if (!ep.Equals(imported.LocalEndPoint)) throw new IOException("Listener endpoint mismatch");
        return imported;
    }

    static async Task Write(Stream pipe, string[] values, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(values, Wire.Default.StringArray);
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), ct);
        await pipe.WriteAsync(bytes, ct);
    }
    static async Task<string[]> Read(Stream pipe, CancellationToken ct)
    {
        byte[] size = new byte[4];
        await pipe.ReadExactlyAsync(size, ct);
        int length = BitConverter.ToInt32(size);
        if (length is <= 0 or > 1048576) throw new InvalidDataException();
        byte[] payload = new byte[length];
        await pipe.ReadExactlyAsync(payload, ct);
        return JsonSerializer.Deserialize(payload, Wire.Default.StringArray) ?? throw new InvalidDataException();
    }
    async Task<NamedPipeClientStream> Connect(string[] args, CancellationToken ct)
    {
        var endpoint = (await File.ReadAllTextAsync(address, ct)).Trim();
        if (!endpoint.StartsWith("chats-", StringComparison.Ordinal) || !Guid.TryParseExact(endpoint[6..], "N", out _)) throw new InvalidDataException();
        var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(3000, ct);
            await Write(pipe, args, ct);
            return pipe;
        }
        catch { pipe.Dispose(); throw; }
    }
    public async Task Take(string url)
    {
        if (!Rights.Supported || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
            throw new ArgumentException("Takeover requires one explicit TCP address.");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        previous = await Connect(["handover-v1", Store.Schema.ToString(), url], ct);
        if (await Read(previous, ct) is not ["socket"]) throw new IOException("Takeover refused. Check address and schema.");
        imported = Rights.Receive(previous);
        if (!new IPEndPoint(ip, uri.Port).Equals(imported.LocalEndPoint)) throw new IOException("Unexpected port");
        await Write(previous, ["prepared"], ct);
        if (await Read(previous, ct) is not ["released"] || !Acquire()) throw new IOException("Accounting lock unavailable.");
    }

    public async Task Start(WebApplication app, string url)
    {
        worker = Listen(app, url);
        var tmp = address + "." + name;
        await File.WriteAllTextAsync(tmp, name);
        File.Move(tmp, address, true);
        Ready = true;
        if (previous != null)
        {
            await Write(previous, ["active"], stop.Token);
            previous.Dispose();
            previous = null;
        }
        transition?.Dispose();
    }

    async Task Listen(WebApplication app, string url)
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(stop.Token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(45));
                var ct = limit.Token;
                var request = await Read(pipe, ct);
                if (request is ["handover-v1", var schema, var target] && Listener != null &&
                    schema == Store.Schema.ToString() && url == target && Engine.Live.Healthy)
                {
                    await Write(pipe, ["socket"], ct);
                    Rights.Send(Listener.Shared, pipe);
                    if (await Read(pipe, ct) is not ["prepared"]) continue;
                    try
                    {
                        await Listener.Park();
                        Engine.Live.Freeze();
                    }
                    catch { Listener.Resume(); throw; }
                    Ready = false;
                    ownership!.Dispose();
                    ownership = null;
                    await Write(pipe, ["released"], ct);
                    if (await Read(pipe, ct) is not ["active"]) throw new IOException();
                    await Listener.Pause();
                    await Listener.DrainHeaders();
                    app.Lifetime.StopApplication();
                    return;
                }
                var response = await Command(request, Engine.Live.Path, Engine.Live);
                await Write(pipe, ["ok", response], ct);
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) break;
                Journal.SystemEvent("Local control failed " + e.GetType().Name, 500);
                if (Engine.Live.Draining)
                {
                    // The successor died before it confirmed readiness. Only resume after
                    // reacquiring the real file lease, never on timeout alone.
                    if (Listener != null && !Ready)
                    {
                        for (int i = 0; i < 20 && ownership == null; i++)
                            if (!Acquire()) await Task.Delay(50);
                        if (ownership != null)
                        {
                            Engine.Live.Recover();
                            Listener.Resume();
                            await File.WriteAllTextAsync(address, name);
                            Ready = true;
                            continue;
                        }
                    }
                    app.Lifetime.StopApplication();
                    return;
                }
                try { await Write(pipe, ["error", "Local command failed: " + e.GetType().Name], stop.Token); }
                catch (IOException) { }
            }
        }
    }

    public async Task<string> Invoke(string[] args, string path)
    {
        if (!BeginTransition()) throw new IOException("Instance transition in progress.");
        if (Acquire()) return await Command(args, path, null);
        transition?.Dispose();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var pipe = await Connect(args, limit.Token);
        return await Read(pipe, limit.Token) switch
        {
            ["ok", var result] => result,
            _ => throw new IOException("Local command refused.")
        };
    }
    public static bool Handles(string[] a) => a is ["status"] or ["reload"] or ["cache", "stats"] or ["billing", "flush"]
        or ["users", ..] or ["channels", ..] or ["keys", ..] or ["billing", "settle", ..] or ["prune", ..];

    static async Task<string> Command(string[] args, string path, Engine? engine)
    {
        if (!File.Exists(path)) throw new IOException("Missing database");
        if (args is ["status"] or ["cache", "stats"])
            return engine == null ? "{\"online\":false}" : Perf.Report().ToJsonString();
        if (args is ["billing", "flush"] or ["reload"])
        {
            if (engine == null) throw new IOException("Not serving");
            if (args[0] == "reload") engine.Modify(() => { }); else await engine.Flush();
            return "{\"ok\":true}";
        }
        using var db = new Store(path);
        if (engine == null || args is ["prune", ..]) return db.Local(args);
        if (args is ["users", "balance", _] or ["users", "list"] or ["keys", ..] or ["channels", "list"])
        {
            await engine.Flush();
            return db.Local(args);
        }
        return engine.Modify(() => db.Local(args));
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        previous?.Dispose();
        transition?.Dispose();
        if (worker != null) await worker;
        imported?.Dispose();
        ownership?.Dispose();
        stop.Dispose();
    }
}

sealed partial class Store
{
    public string Local(string[] args)
    {
        switch (args)
        {
            case ["prune", ..]:
                int days = 90, hours = 365;
                bool apply = false;
                for (int i = 1; i < args.Length; i++)
                    switch (args[i])
                    {
                        case "--apply": apply = true; break;
                        case "--usage" when i + 1 < args.Length: days = int.Parse(args[++i]); break;
                        case "--hourly" when i + 1 < args.Length: hours = int.Parse(args[++i]); break;
                        default: throw new ArgumentException("Invalid retention option");
                    }
                return Retain(days, hours, apply);
            case ["users", "list"]: return Rows("SELECT id,name,enabled,balance,unlimited FROM users ORDER BY id LIMIT 1000");
            case ["users", "balance", var name]: return Rows("SELECT id,name,balance,unlimited FROM users WHERE name=$p0", name);
            case ["keys", "list", "--user", var name]: return Rows("SELECT id,name,prefix,enabled,budget,expires FROM api_keys WHERE deleted IS NULL AND user_id=(SELECT id FROM users WHERE name=$p0)", name);
            case ["channels", "list"]: return Rows("SELECT id,name,enabled,maintenance FROM channels");
            case ["users", "credit", var name, var text] when long.TryParse(text, out var amount) && amount is not 0 and >= -1000000000000 and <= 1000000000000:
                Atomic(() =>
                {
                    var user = Number("SELECT id FROM users WHERE name=$p0", name);
                    Post(user, amount, null, "CLI adjustment");
                    Audit(1, "cli:credit", user);
                    return true;
                }); break;
            case ["channels", "enable" or "disable", var text] when long.TryParse(text, out var id):
                Atomic(() =>
                {
                    if (Run("UPDATE channels SET enabled=$p0,capability_revision=capability_revision+1 WHERE id=$p1", args[1] == "enable", id) != 1)
                        throw new ArgumentException("Unknown channel");
                    Audit(1, "cli:" + args[1], id);
                    return true;
                }); break;
            case ["billing", "settle", var request, var text] when long.TryParse(text, out var charge):
                ResolveCharge(request, charge, 0); break;
            default: throw new ArgumentException("Unknown local command");
        }
        return "{\"ok\":true}";
    }

    public string Rows(string sql, params object?[] values)
    {
        using var cmd = Command(sql, values);
        using var reader = cmd.ExecuteReader();
        var rows = new JsonArray();
        while (reader.Read())
        {
            if (rows.Count >= 10000) throw new ArgumentException("Limit results to 10000 rows.");
            var row = new JsonObject();
            for (int i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.GetValue(i) switch
                {
                    long n => JsonValue.Create(n),
                    double d => JsonValue.Create(d),
                    string s => JsonValue.Create(s),
                    DBNull => null,
                    _ => JsonValue.Create("[binary]")
                };
            rows.Add((JsonNode)row);
        }
        return rows.ToJsonString();
    }
}
