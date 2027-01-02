using System.Text.Json;
namespace Chats;

record CapabilityRequest(long Channel, string? Model, string Action, long Revision, Dictionary<string, string>? Overrides, bool Accept = false);
record CapabilityRow(string Id, string Family, string Detected, string Override, bool Effective, bool Proposed, bool Automatic, bool? Applied, int? Status, long? Latency, long? Checked, ProbeDiagnostic? Diagnostic);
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
    public static bool IsSearch(string id) => Definitions.GetValueOrDefault(id)?.Search != null;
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
    record Rule(string Id, string Detected, string Mode, bool? Applied, int? Status, long? Latency, long? Checked, ProbeDiagnostic? Diagnostic);
    Dictionary<string, Rule> Rules(long channel, string upstream) => Read("""
        SELECT capability,detected,override,applied,status,latency,checked,diagnostic FROM capabilities WHERE channel=$p0 AND upstream=$p1
        """, r => new Rule(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetBoolean(3), (int?)Optional(r, 4), Optional(r, 5), Optional(r, 6), ProbeDiagnostic.Parse(Str(r, 7))), channel, upstream).ToDictionary(r => r.Id);
    static HashSet<string> Evaluate(string config, Dictionary<string, Rule> rules, bool preview = false)
    {
        var result = Capabilities.Expand(config);
        foreach (var rule in rules.Values)
        {
            bool? value = rule.Mode switch { "on" => true, "off" => false, _ => preview && rule.Detected != "unknown" ? rule.Detected == "yes" : rule.Applied };
            if (value == true) result.Add(rule.Id);
            if (value == false) result.Remove(rule.Id);
        }
        result.RemoveWhere(id => !result.Contains(Capabilities.Parent(id)));
        return result;
    }
    public string[] Effective(long channel, string upstream, string config, string binding, List<string>? unverified = null)
    {
        var rules = Rules(channel, upstream);
        var values = Evaluate(config, rules);
        // Preserve native pass-through for older channels with no search policy.
        if (unverified != null && binding == "")
            foreach (var id in Capabilities.Names.Where(Capabilities.IsSearch))
                if (!values.Contains(id) && values.Contains(Capabilities.Parent(id)) &&
                    (!rules.TryGetValue(id, out var rule) || rule is { Mode: "auto", Applied: null }))
                    unverified.Add(id);
        if (binding != "") values.IntersectWith(Capabilities.Expand(binding));
        return values.Where(x => values.Contains(Capabilities.Parent(x))).ToArray();
    }
    public CapabilityReport CapabilitySnapshot(long channel, string model, string[] models) => Atomic(() =>
    {
        var target = Targets(channel).Single();
        var rules = Rules(channel, model);
        var current = Evaluate(target.Protocols, rules);
        var preview = Evaluate(target.Protocols, rules, true);
        var defaults = Capabilities.Expand(target.Protocols);
        return new CapabilityReport(Revision(channel), models, Capabilities.Families.SelectMany(f => f.Value.Select(id =>
        {
            var rule = rules.GetValueOrDefault(id);
            return new CapabilityRow(id, f.Key, rule?.Detected ?? "unknown", rule?.Mode ?? "auto", current.Contains(id), preview.Contains(id), rule?.Detected switch { "yes" => true, "no" => false, _ => rule?.Applied ?? defaults.Contains(id) }, rule?.Applied, rule?.Status, rule?.Latency, rule?.Checked, rule?.Diagnostic);
        })).ToArray());
    });
    public void ApplyCapabilities(CapabilityRequest input, string model, List<Probe> probes, long actor) => Atomic(() =>
    {
        long id = input.Channel;
        if (Run("UPDATE channels SET capability_revision=capability_revision+1 WHERE id=$p0 AND capability_revision=$p1", id, input.Revision) != 1)
            throw new ArgumentException("Configuration changed. Refresh before applying.");
        SaveRules(input, model, probes, actor, false);
        return true;
    });
    void SaveRules(CapabilityRequest input, string model, List<Probe> probes, long actor, bool acceptNew)
    {
        long id = input.Channel;
        foreach (var p in probes)
        {
            string detected = p.Detected;
            Run("""
                INSERT INTO capabilities(channel,upstream,capability,detected,status,latency,checked,diagnostic) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
                ON CONFLICT(channel,upstream,capability) DO UPDATE SET detected=excluded.detected,status=excluded.status,latency=excluded.latency,checked=excluded.checked,diagnostic=excluded.diagnostic
                """, id, model, p.Protocol, detected, p.Status, p.Latency, p.Created, p.Diagnostic?.Serialize());
            if (acceptNew && detected != "unknown")
                Run("UPDATE capabilities SET applied=(detected='yes') WHERE channel=$p0 AND upstream=$p1 AND capability=$p2", id, model, p.Protocol);
            ProbeResult(p);
        }
        if (input.Action == "apply")
        {
            if (input.Accept) Run("UPDATE capabilities SET applied=(detected='yes') WHERE channel=$p0 AND upstream=$p1 AND detected<>'unknown'", id, model);
            if (input.Overrides != null) foreach (var (key, value) in input.Overrides)
            {
                if (!Capabilities.Names.Contains(key) || value is not ("auto" or "on" or "off")) throw new ArgumentException("Invalid capability.");
                Run("""
                    INSERT INTO capabilities(channel,upstream,capability,override) VALUES($p0,$p1,$p2,$p3)
                    ON CONFLICT(channel,upstream,capability) DO UPDATE SET override=excluded.override
                    """, id, model, key, value);
            }
        }
        Audit(actor, "capabilities:" + input.Action, id);
    }
}
