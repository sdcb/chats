using System.Text.Json;
namespace Chats;

sealed partial class Store
{
    public Site GetSite() => Read("SELECT value FROM preferences WHERE name='site'", r => JsonSerializer.Deserialize(r.GetString(0), Wire.Default.Site)).SingleOrDefault() ?? new Site();

    public Site LoadSite()
    {
        var stored = GetSite();
        var site = stored with
        {
            Currency = RuntimeOptions.Currency ?? CurrencySymbol() ?? stored.Currency ?? "$",
            Decimals = RuntimeOptions.Decimals ?? stored.Decimals ?? 6,
            CurrencyLocked = RuntimeOptions.Currency != null,
            DecimalsLocked = RuntimeOptions.Decimals != null
        };
        site.Validate();
        return site;
    }

    public Site PublishSite(Site site, Identity actor) => Atomic(() =>
    {
        if (!actor.Root) throw new UnauthorizedAccessException();
        RequireCurrentRole(actor);
        site.Validate();
        var previous = GetSite();
        if (previous.Revision != site.Revision) throw new ArgumentException("Site changed. Reload before publishing.");
        site = site with
        {
            IconSvg = site.IconSvg ?? previous.IconSvg ?? "",
            IconBackground = site.IconBackground ?? previous.IconBackground ?? false
        };
        _ = SiteIcon.Render(site);
        var next = site with
        {
            Revision = site.Revision + 1, Brand = site.Brand.Trim(), BaseUrl = site.BaseUrl.TrimEnd('/'),
            Currency = null, CurrencyLocked = false, DecimalsLocked = false,
            Decimals = RuntimeOptions.Decimals == null ? site.Decimals ?? previous.Decimals : previous.Decimals
        };
        if (RuntimeOptions.Currency == null && site.Currency != null)
            Run("INSERT INTO preferences VALUES('currency',$p0) ON CONFLICT(name) DO UPDATE SET value=excluded.value", site.Currency);
        Run("INSERT INTO preferences(name,value) VALUES('site',$p0) ON CONFLICT(name) DO UPDATE SET value=excluded.value", JsonSerializer.Serialize(next, Wire.Default.Site));
        Audit(actor.UserId, "site:publish", next.Revision);
        return LoadSite();
    });
}

sealed partial class Engine
{
    public volatile Site CurrentSite = new();

    public Site PublishSite(Site site, Identity actor)
    {
        gate.EnterWriteLock();
        try
        {
            if (Draining) throw new InvalidOperationException("Draining");
            using var db = new Store(Path);
            return CurrentSite = db.PublishSite(site, actor);
        }
        finally { gate.ExitWriteLock(); }
    }
}

static class SiteApi
{
    public static void Map(WebApplication app)
    {
        SiteIcon.Map(app, () => Engine.Live.CurrentSite);
        app.MapGet("/api/site", new RequestDelegate(async ctx =>
        {
            await ctx.Response.WriteAsJsonAsync(Engine.Live.CurrentSite with { IconSvg = null }, Wire.Default.Site);
        }));
        app.MapPost("/api/site", new RequestDelegate(async ctx =>
        {
            var actor = Access.Current(ctx)!;
            if (!actor.Root) throw new UnauthorizedAccessException();
            if (!ctx.Request.HasJsonContentType()) throw new ArgumentException("Expected JSON.");
            var site = await ctx.Request.ReadFromJsonAsync(Wire.Default.Site, ctx.RequestAborted) ?? throw new ArgumentException("Missing settings.");
            await ctx.Response.WriteAsJsonAsync(Engine.Live.PublishSite(site, actor), Wire.Default.Site);
        }));
    }
}
