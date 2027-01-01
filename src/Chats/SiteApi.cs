using System.Text.Json;
namespace Chats;

sealed partial class Store
{
    public Site GetSite() => Read("SELECT value FROM preferences WHERE name='site'", r => JsonSerializer.Deserialize(r.GetString(0), Wire.Default.Site)).SingleOrDefault() ?? new Site();

    public Site PublishSite(Site site, Identity actor) => Atomic(() =>
    {
        if (!actor.Admin) throw new UnauthorizedAccessException();
        site.Validate();
        var previous = GetSite();
        if (previous.Revision != site.Revision) throw new ArgumentException("Site changed. Reload before publishing.");
        site = site with
        {
            IconSvg = site.IconSvg ?? previous.IconSvg ?? "",
            IconBackground = site.IconBackground ?? previous.IconBackground ?? false
        };
        _ = SiteIcon.Render(site);
        var next = site with { Revision = site.Revision + 1, Brand = site.Brand.Trim(), BaseUrl = site.BaseUrl.TrimEnd('/') };
        Run("INSERT INTO preferences(name,value) VALUES('site',$p0) ON CONFLICT(name) DO UPDATE SET value=excluded.value", JsonSerializer.Serialize(next, Wire.Default.Site));
        Audit(actor.UserId, "site:publish", next.Revision);
        return next;
    });
}

static class SiteApi
{
    public static void Map(WebApplication app, string path)
    {
        Site current;
        using (var db = new Store(path, true)) current = db.GetSite();
        var sync = new Lock();
        SiteIcon.Map(app, () => Volatile.Read(ref current));
        app.MapGet("/api/site", new RequestDelegate(async ctx =>
        {
            await ctx.Response.WriteAsJsonAsync(Volatile.Read(ref current) with { IconSvg = null }, Wire.Default.Site);
        }));
        app.MapPost("/api/site", new RequestDelegate(async ctx =>
        {
            var actor = Access.Current(ctx)!;
            if (!actor.Admin) throw new UnauthorizedAccessException();
            if (!ctx.Request.HasJsonContentType()) throw new ArgumentException("Expected JSON.");
            var site = await ctx.Request.ReadFromJsonAsync(Wire.Default.Site, ctx.RequestAborted) ?? throw new ArgumentException("Missing settings.");
            using var db = new Store(path);
            Site published;
            lock (sync)
            {
                published = db.PublishSite(site, actor);
                Volatile.Write(ref current, published);
            }
            await ctx.Response.WriteAsJsonAsync(published, Wire.Default.Site);
        }));
    }
}
