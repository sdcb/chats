using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Chats;

record DraftRequest(long Channel, long Revision, string? BaseUrl, string? Secret, string[]? Models, string[]? Checks);
record DraftEvent(string Model, string Check, Probe? Result = null, string? Receipt = null);
record ModelReview(string Model, Dictionary<string, string>? Overrides, string[]? Receipts);

// Nothing from an unsaved channel reaches SQLite until the enclosing channel edit commits.
static class DraftChecks
{
    record Observation(long Actor, long Channel, long Revision, string Endpoint, string Credential, string Model, Probe Result);
    static readonly MemoryCache Results = new(new MemoryCacheOptions { SizeLimit = 8192 });
    static readonly SemaphoreSlim Slots = new(3);
    public static string Endpoint(string? value, string? secret)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || secret?.Any(char.IsControl) == true)
            throw new ArgumentException("Use an HTTP(S) base URL without credentials, query or fragment.");
        return uri.AbsoluteUri.TrimEnd('/');
    }
    public static void CheckModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Length > 256 || model != model.Trim() || model.Any(char.IsControl))
            throw new ArgumentException("Invalid upstream model.");
    }
    public static List<Probe> Read(ModelReview review, Target saved, long sourceId, long revision, long actor)
    {
        CheckModel(review.Model);
        var results = new List<Probe>();
        foreach (var key in review.Receipts ?? [])
        {
            if (string.IsNullOrEmpty(key) || !Results.TryGetValue<Observation>(key, out var item) || item == null ||
               item.Actor != actor || item.Channel != sourceId || item.Revision != revision || item.Endpoint != saved.BaseUrl ||
               item.Model != review.Model || item.Credential != Store.Hash(saved.Secret))
                throw new ArgumentException("Probe expired or configuration changed. Run the probe again.");
            results.Add(item.Result with { Channel = saved.Id });
        }
        return results;
    }
    public static void Map(WebApplication app, string path, HttpClient http)
    {
        app.MapPost("/api/channels/{action}", new RequestDelegate(async ctx =>
        {
            var actor = Access.Current(ctx)!;
            if (!actor.Admin) throw new UnauthorizedAccessException();
            var ct = ctx.RequestAborted;
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.DraftRequest, ct) ?? throw new ArgumentException("Missing input.");
            string url = Endpoint(input.BaseUrl, input.Secret);
            Target target;
            using (var db = new Store(path))
            {
                if (input.Channel < 0) throw new ArgumentException("Invalid channel.");
                var old = input.Channel == 0 ? null : db.Targets(input.Channel).SingleOrDefault() ?? throw new KeyNotFoundException();
                if ((old?.Revision ?? 0) != input.Revision) throw new ArgumentException("Channel changed. Reopen the editor.");
                if (old != null && old.Secret != "" && old.BaseUrl != url && input.Secret == null)
                    throw new ArgumentException("Replace or clear the key when changing endpoint.");
                target = new(input.Channel, "", url, input.Secret ?? old?.Secret ?? "", "", "", null, input.Revision);
            }
            if (ctx.Request.RouteValues["action"] as string == "discover")
            {
                try
                {
                    var names = await Diagnostics.Discover(target, http, ct);
                    await ctx.Response.WriteAsJsonAsync(names, Wire.Default.StringArray, cancellationToken: ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { await WebError.Send(ctx, 504, "Model discovery timed out."); }
                catch (Exception e) when (e is HttpRequestException or InvalidOperationException or JsonException)
                { await WebError.Send(ctx, 502, "Invalid upstream model list."); }
                return;
            }
            if (ctx.Request.RouteValues["action"] as string != "probe") throw new KeyNotFoundException();
            if (input.Models is not { Length: > 0 and <= 32 } || input.Checks is not { Length: > 0 and <= 32 }
              || input.Checks.Any(x => !Capabilities.Definitions.TryGetValue(x, out var def) || def.Probe == "manual")) throw new ArgumentException("Choose models and supported checks.");
            foreach (var m in input.Models) CheckModel(m);
            var jobs = (from model in input.Models.Distinct() from check in input.Checks.Distinct() select (model, check)).ToArray();
            ctx.Response.ContentType = "application/x-ndjson";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            using var output = new SemaphoreSlim(1);
            async Task Emit(DraftEvent e)
            {
                await output.WaitAsync(ct);
                try
                {
                    await ctx.Response.WriteAsync(JsonSerializer.Serialize(e, Wire.Default.DraftEvent) + "\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                finally { output.Release(); }
            }
            await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (job, token) =>
            {
                await Slots.WaitAsync(token);
                try
                {
                    await Emit(new(job.model, job.check));
                    var row = await Diagnostics.Check(target with { Model = job.model }, job.check, http, token);
                    token.ThrowIfCancellationRequested();
                    string key = Guid.NewGuid().ToString("N");
                    Results.Set(key, new Observation(actor.UserId, target.Id, input.Revision, url, Store.Hash(target.Secret), job.model, row),
                        new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2) });
                    await Emit(new(job.model, job.check, row, key));
                }
                finally { Slots.Release(); }
            });
        }));
    }
}
