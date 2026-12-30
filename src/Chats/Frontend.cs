namespace Chats;

sealed class Frontend
{
    readonly Dictionary<string, Func<Stream>> assets = new(StringComparer.Ordinal);
    public bool Embedded { get; }

    public Frontend()
    {
        var assembly = typeof(Frontend).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var name = resource.Replace('\\', '/');
            if (name.StartsWith("wwwroot/", StringComparison.Ordinal))
                assets[name[7..]] = () => assembly.GetManifestResourceStream(resource)!;
        }
        Embedded = assets.ContainsKey("/index.html");
        if (Embedded) return;
        var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            assets["/" + Path.GetRelativePath(root, file).Replace('\\', '/')] = () => File.OpenRead(file);
    }

    public async Task Serve(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        var name = path.Value ?? "/";
        if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
            || path.StartsWithSegments("/api") || path.StartsWithSegments("/v1") || path.StartsWithSegments("/health"))
        {
            ctx.Response.StatusCode = 404;
            return;
        }
        if (!assets.ContainsKey(name) && !Path.HasExtension(name) && !path.StartsWithSegments("/assets")) name = "/index.html";
        if (!assets.TryGetValue(name, out var open)) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.ContentType = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".json" => "application/json",
            _ => "application/octet-stream"
        };
        ctx.Response.Headers.CacheControl = name.StartsWith("/assets/", StringComparison.Ordinal) ? "public,max-age=31536000,immutable" : "no-cache";
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'";
        using var stream = open();
        ctx.Response.ContentLength = stream.Length;
        if (!HttpMethods.IsHead(ctx.Request.Method)) await stream.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    }
}
