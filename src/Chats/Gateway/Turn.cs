using System.Diagnostics;
using System.Text.Json;

namespace Chats;

// One lease per HTTP request or response.create, never per socket.
sealed class Turn(Identity caller, string name, Meter meter) : IAsyncDisposable
{
    public readonly Stopwatch Watch = Stopwatch.StartNew();
    public readonly Meter Usage = meter;
    public Destination? Route { get; private set; }
    public int Status = 502;
    bool attempted, finished, reported;
    Destination? candidate;
    LogRow Row(string kind, string action, int status, Destination? via) => new(kind, action, status, Watch.ElapsedMilliseconds, Usage.Request, Journal.Clean(caller.Name), Usage.ModelName, Journal.Clean(via?.Channel), Usage.Protocol, Usage.Ttft, Usage.TotalInput ?? Usage.Input, Usage.Output, Usage.Cached, Usage.Charge, Usage.Retries, Usage.QueueMs, Active: Usage.Active, ChannelId: via?.ChannelId ?? 0);

    string[] requirements = [];
    public Destination[] Routes(params string[] required)
    {
        var start = Stopwatch.GetTimestamp();
        requirements = required;
        var candidates = Engine.Live.Data.Match(caller, name, required)
            .OrderBy(x => x.Rank).ThenByDescending(x => x.Route.Priority)
            .ThenBy(x => -Math.Log(1 - Random.Shared.NextDouble()) / x.Route.Weight).Select(x => x.Route).ToArray();
        Perf.Mark("routing", start);
        var ready = candidates.Where(r => Circuits.CanTry(r.ChannelId, Usage.Protocol)).ToArray();
        if (candidates.Length > 0) Usage.ModelName = Journal.Clean(name);
        if (ready.Length == 0) Status = candidates.Length > 0 ? 503 : 404;
        return ready;
    }

    public async Task<bool> Begin(Destination route, CancellationToken ct)
    {
        candidate = route; reported = false;
        attempted = false;
        var start = Stopwatch.GetTimestamp();
        var allowed = await Admission.EnterAsync(Engine.Live.Path, caller, route, Usage, ct);
        Perf.Mark("admission", start);
        if (!allowed) { Status = 429; return false; }
        if (!Circuits.CanTry(route.ChannelId, Usage.Protocol, true)) { Status = 503; return false; }
        start = Stopwatch.GetTimestamp();
        int error = await Engine.Live.Reserve(caller, name, route, requirements, Usage);
        Perf.Mark("reservation", start);
        if (error != 0) { Circuits.Result(route.ChannelId, Usage.Protocol, 499); Status = error; return false; }
        Route = route;
        Status = 502;
        attempted = true;
        return true;
    }

    public void Attempt(int status, bool retry = false)
    {
        Status = status;
        reported = true;
        Journal.Emit(Row("attempt", retry ? "Retry" : "Upstream", status, Route));
        if (retry)
        {
            Circuits.Result(Route!.ChannelId, Usage.Protocol, status);
            Admission.Observe(Route.ChannelId, status);
            attempted = false;
            Usage.Retries++;
            Admission.Exit(Usage.Request);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (finished) return;
        finished = true;
        try
        {
            if (Route == null) return;
            if (attempted) { Circuits.Result(Route.ChannelId, Usage.Protocol, Status); Admission.Observe(Route.ChannelId, Status); }
            var start = Stopwatch.GetTimestamp();
            await Engine.Live.Settle(caller, name, Route, Status, Watch.ElapsedMilliseconds, Usage);
            Perf.Mark("settlement", start);
        }
        finally
        {
            Admission.Exit(Usage.Request);
            if (attempted && Status is >= 200 and < 300 && Usage.Pools.Length > 0)
                PoolHistory.Complete(Usage.Pools, caller.UserId, Row("inference", "", Status, Route));
            if (attempted && !reported) Journal.Emit(Row("attempt", "Upstream failure", Status, Route));
            Journal.Emit(Row("inference", Usage.Protocol == "ws" ? "WS /v1/responses" : "POST /v1/" + (Usage.Protocol switch
            {
                "chat" => "chat/completions",
                "count" => "messages/count_tokens",
                "compact" => "responses/compact",
                _ => Usage.Protocol
            }), Status, candidate));
        }
    }

    public static string Model(JsonElement obj)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("model", out var m) ||
            m.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(m.GetString()) ||
            obj.EnumerateObject().Count(p => p.NameEquals("model")) != 1)
            throw new ArgumentException("Expected one model name.");
        return m.GetString()!;
    }

    public static byte[] Rewrite(JsonElement root, string upstream, bool nested = false)
    {
        using var data = new MemoryStream();
        using (var json = new Utf8JsonWriter(data))
        {
            void Write(JsonElement obj, bool wrapper)
            {
                json.WriteStartObject();
                foreach (var prop in obj.EnumerateObject())
                {
                    if (wrapper && prop.NameEquals("response")) { json.WritePropertyName("response"); Write(prop.Value, false); }
                    else if (!wrapper && prop.NameEquals("model")) json.WriteString("model", upstream);
                    else prop.WriteTo(json);
                }
                json.WriteEndObject();
            }
            Write(root, nested);
        }
        return data.ToArray();
    }
}

sealed partial class Store
{
    public bool Ready(long id) => Number("SELECT count(*) FROM channels WHERE id=$p0 AND enabled", id) == 1;
    public bool KeyAllows(Identity caller, string model) => caller.KeyId == null || Number("""
        SELECT count(*) FROM api_keys WHERE id=$p0 AND user_id=$p1 AND enabled AND (expires IS NULL OR expires>unixepoch())
        AND (models IS NULL OR EXISTS (SELECT 1 FROM json_each(models) WHERE value=$p2))
        """, caller.KeyId, caller.UserId, model) == 1;
}
