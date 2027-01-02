using System.Text.Json;
namespace Chats;

record CapabilityRequest(long Channel, string? Model, string Action, long Revision, Dictionary<string, string>? Overrides);
record CapabilityRow(string Id, string Family, string Detected, string Override, bool Effective, int? Status, long? Latency, long? Checked, ProbeDiagnostic? Diagnostic);
record CapabilityReport(long Revision, string[] Models, CapabilityRow[] Rows);
record CapabilityDefinition(string Id, string Family, string Label, string? Parent = null, string? Probe = null, string? Search = null);
static class Capabilities
{
    static CapabilityDefinition[] Load()
    {
        using var stream = typeof(Capabilities).Assembly.GetManifestResourceStream("capabilities.json")!;
        return JsonSerializer.Deserialize(stream, Wire.Default.CapabilityDefinitionArray)!;
    }
    public static readonly Dictionary<string, CapabilityDefinition> Definitions = Load().ToDictionary(x => x.Id);
    public static readonly Dictionary<string, string[]> Families = Definitions.Values.GroupBy(x => x.Family)
        .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToArray());
    public static readonly string[] Names = Definitions.Keys.ToArray();
    public static string Parent(string id) => Definitions.GetValueOrDefault(id)?.Parent ?? id;
    public static bool NeedsCompaction(JsonElement body) => body.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Array &&
        input.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.Object && i.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() is "compaction_trigger" or "compaction");
    public static string[] Required(string protocol, JsonElement body)
    {
        List<string> needs = [protocol];
        if (protocol is "chat" or "responses" or "messages" && body.TryGetProperty("stream", out var stream) && stream.ValueKind == JsonValueKind.True) needs.Add(protocol + "-stream");
        if (protocol == "responses")
        {
            if (NeedsCompaction(body)) needs.Add("compact-v2");
            if (body.TryGetProperty("previous_response_id", out var previous) && previous.ValueKind != JsonValueKind.Null ||
               body.TryGetProperty("store", out var save) && save.ValueKind == JsonValueKind.True ||
               body.TryGetProperty("conversation", out var conversation) && conversation.ValueKind != JsonValueKind.Null) needs.Add("stateful");
            if (body.TryGetProperty("background", out var bg) && bg.ValueKind == JsonValueKind.True) needs.Add("background");
        }
        if (protocol == "ws" && NeedsCompaction(body)) needs.Add("compact-v2");
        if (protocol is "responses" or "ws" or "messages")
            SearchChecks.Require(protocol == "ws" ? "responses" : protocol, body, needs);
        return needs.ToArray();
    }
    public static HashSet<string> Expand(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    public static string[] Legacy(string list)
    {
        var items = Expand(list);
        foreach (var p in new[] { "chat", "messages", "responses" }) if (items.Contains(p)) items.Add(p + "-stream");
        if (items.Contains("messages")) items.Add("count");
        return items.ToArray();
    }
    public static void Map(WebApplication app, string path, HttpClient http)
    {
        app.MapPost("/api/capabilities", new RequestDelegate(async ctx =>
        {
            var actor = Access.Current(ctx)!;
            if (!actor.Admin) throw new UnauthorizedAccessException();
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.CapabilityRequest, ctx.RequestAborted) ?? throw new ArgumentException("Missing input.");
            if (input.Channel < 1) throw new ArgumentException("Missing channel.");
            using var db = new Store(path);

            var target = db.Targets(input.Channel).SingleOrDefault() ?? throw new KeyNotFoundException();
            long rev = target.Revision;
            string model = input.Model?.Trim() ?? "";
            if (model.Length > 256 || model.Any(char.IsControl)) throw new ArgumentException("Invalid model.");
            string[] models = [];
            if (input.Action == "discover")
            {
                try { models = await Diagnostics.Discover(target, http, ctx.RequestAborted); }
                catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
                { await WebError.Send(ctx, 504, "Model discovery timed out."); return; }
                catch (Exception e) when (e is HttpRequestException or InvalidOperationException or JsonException)
                { await WebError.Send(ctx, 502, "Could not retrieve a valid model list."); return; }
                db.Audit(actor.UserId, "discover", target.Id);
            }
            else if (input.Action is "probe" or "apply")
            {
                if (model == "" || input.Revision != rev) throw new ArgumentException("Select a model and refresh the current revision.");
                List<Probe> observations = [];
                if (input.Action == "probe")
                {
                    foreach (string check in Names.Where(n => Definitions[n].Probe == null))
                        observations.Add(await Diagnostics.Check(target with { Model = model }, check, http, ctx.RequestAborted));
                }
                Engine.Live.Modify(()=>db.ApplyCapabilities(input, model, observations, actor.UserId));
            }
            else if (input.Action != "read") throw new ArgumentException("Invalid action.");
            await ctx.Response.WriteAsJsonAsync(db.CapabilitySnapshot(input.Channel, model, models), Wire.Default.CapabilityReport);
        }));
    }
}

sealed partial class Store
{
    public long Revision(long channel) => Number("SELECT capability_revision FROM channels WHERE id=$p0", channel);
    record Rule(string Id, string Detected, string Mode, int? Status, long? Latency, long? Checked, ProbeDiagnostic? Diagnostic);
    Dictionary<string, Rule> Rules(long channel, string upstream) => Read("""
        SELECT capability,detected,override,status,latency,checked,diagnostic FROM capabilities WHERE channel=$p0 AND upstream=$p1
        """, r => new Rule(r.GetString(0), r.GetString(1), r.GetString(2), (int?)Optional(r, 3), Optional(r, 4), Optional(r, 5),
            ProbeDiagnostic.Parse(Str(r, 6))), channel, upstream).ToDictionary(r => r.Id);

    // Compile all policy and evidence when loading the catalog, never on the request path.
    static CapabilityPolicy Evaluate(string config, Dictionary<string, Rule> rules, string binding)
    {
        var defaults = Capabilities.Expand(config);
        var allow = Capabilities.Expand(binding);
        var ranks = new Dictionary<string, Support>();
        foreach (var id in Capabilities.Names)
        {
            var rule = rules.GetValueOrDefault(id);
            if (defaults.Contains("!" + id) || rule?.Mode == "off" || (allow.Count > 0 && !allow.Contains(id))) continue;
            ranks[id] = rule?.Mode == "on" || defaults.Contains(id) ? Support.Confirmed :
                rule?.Detected switch { "yes" => Support.Confirmed, "no" => Support.Negative, _ => Support.Unknown };
        }
        foreach (var id in Capabilities.Names)
            if (!ranks.ContainsKey(Capabilities.Parent(id))) ranks.Remove(id);
        return new(ranks);
    }
    public CapabilityPolicy PolicyFor(long channel, string upstream, string config, string binding) =>
        Evaluate(config, Rules(channel, upstream), binding);

    public CapabilityReport CapabilitySnapshot(long channel, string model, string[] models) => Atomic(() =>
    {
        var target = Targets(channel).Single();
        var rules = Rules(channel, model);
        var policy = Evaluate(target.Protocols, rules, "");
        return new CapabilityReport(Revision(channel), models, Capabilities.Families.SelectMany(f => f.Value.Select(id =>
        {
            var rule = rules.GetValueOrDefault(id);
            return new CapabilityRow(id, f.Key, rule?.Detected ?? "unknown", rule?.Mode ?? "auto", policy.Allows(id),
                rule?.Status, rule?.Latency, rule?.Checked, rule?.Diagnostic);
        })).ToArray());
    });
    public void ApplyCapabilities(CapabilityRequest input, string model, List<Probe> probes, long actor) => Atomic(() =>
    {
        long id = input.Channel;
        if (Run("UPDATE channels SET capability_revision=capability_revision+1 WHERE id=$p0 AND capability_revision=$p1", id, input.Revision) != 1)
            throw new ArgumentException("Configuration changed. Refresh before applying.");
        SaveRules(input, model, probes, actor);
        return true;
    });
    void SaveRules(CapabilityRequest input, string model, List<Probe> probes, long actor)
    {
        long id = input.Channel;
        foreach (var p in probes)
        {
            string detected = p.Detected;
            Run("""
                INSERT INTO capabilities(channel,upstream,capability,detected,status,latency,checked,diagnostic) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
                ON CONFLICT(channel,upstream,capability) DO UPDATE SET detected=excluded.detected,status=excluded.status,latency=excluded.latency,checked=excluded.checked,diagnostic=excluded.diagnostic
                """, id, model, p.Protocol, detected, p.Status, p.Latency, p.Created, p.Diagnostic?.Serialize());
            ProbeResult(p);
        }
        if (input.Action == "apply")
        {
            if (input.Overrides != null) foreach (var (key, value) in input.Overrides)
            {
                if (!Capabilities.Names.Contains(key) || value is not ("auto" or "on" or "off")) throw new ArgumentException("Invalid capability.");
                if (value == "auto")
                {
                    Run("DELETE FROM capabilities WHERE channel=$p0 AND upstream=$p1 AND capability=$p2 AND checked IS NULL", id, model, key);
                    Run("UPDATE capabilities SET override='auto' WHERE channel=$p0 AND upstream=$p1 AND capability=$p2", id, model, key);
                    continue;
                }
                Run("""
                    INSERT INTO capabilities(channel,upstream,capability,override) VALUES($p0,$p1,$p2,$p3)
                    ON CONFLICT(channel,upstream,capability) DO UPDATE SET override=excluded.override
                    """, id, model, key, value);
            }
        }
        Audit(actor, "capabilities:" + input.Action, id);
    }
}

enum Support { Confirmed, Unknown, Negative }

sealed class CapabilityPolicy(Dictionary<string, Support> ranks)
{
    public bool Allows(string id) => ranks.ContainsKey(id);
    public string[] Allowed => ranks.Keys.ToArray();
    public IEnumerable<string> Confirmed => ranks.Where(x => x.Value == Support.Confirmed).Select(x => x.Key);
    public Support? Rank(string[] required)
    {
        var worst = Support.Confirmed;
        foreach (var id in required)
        {
            if (!ranks.TryGetValue(id, out var rank)) return null;
            if (rank > worst) worst = rank;
        }
        return worst;
    }
}
