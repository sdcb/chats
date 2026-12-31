using System.Text.Json;
namespace Chats;

sealed partial class Store
{
    public Site GetSite() => Read("SELECT value FROM preferences WHERE name='site'", r => JsonSerializer.Deserialize(r.GetString(0), Wire.Default.Site)).SingleOrDefault() ?? new Site();

    public Site PublishSite(Site site, Identity actor) => Atomic(() =>
    {
        if (!actor.Admin) throw new UnauthorizedAccessException();
        site.Validate();
        if (GetSite().Revision != site.Revision) throw new ArgumentException("Site changed. Reload before publishing.");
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
        app.MapGet("/api/site", new RequestDelegate(async ctx =>
        {
            using var db = new Store(path, true);
            await ctx.Response.WriteAsJsonAsync(db.GetSite(), Wire.Default.Site);
        }));
        app.MapPost("/api/site", new RequestDelegate(async ctx =>
        {
            var actor = Access.Current(ctx)!;
            if (!actor.Admin) throw new UnauthorizedAccessException();
            if (!ctx.Request.HasJsonContentType()) throw new ArgumentException("Expected JSON.");
            var site = await ctx.Request.ReadFromJsonAsync(Wire.Default.Site, ctx.RequestAborted) ?? throw new ArgumentException("Missing settings.");
            using var db = new Store(path);
            await ctx.Response.WriteAsJsonAsync(db.PublishSite(site, actor), Wire.Default.Site);
        }));
    }
}
