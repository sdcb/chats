using Microsoft.Playwright;
using static SiteIconTests;
using static Microsoft.Playwright.Assertions;

public class SiteIconTests
{
    internal static string Example(string name) => Path.Combine(Gateway.Repo, "examples", "site-icons", name + ".svg");
    internal const string Icon = "/api/site/icon.svg";

    [Fact]
    public async Task IconValidationAndCaching()
    {
        using var g = new Gateway();
        await g.Start();
        var site = g.Call("/api/site/editor", g.Admin);
        g.Raw("/api/site/editor", status: 401);
        g.Raw("/api/site/icon-preview", null, site, 401);
        var original = g.Raw(Icon);
        foreach (var invalid in new[] { "<svg>", "<!DOCTYPE svg><svg viewBox='0 0 1 1'/>",
            "<svg viewBox='0 0 1 1'><script/></svg>", "<svg viewBox='0 0 1 1' onload='bad()'/>",
            "<svg viewBox='0 0 1 1'><foreignObject/></svg>", "<svg viewBox='0 0 1 1' fill='url(https://example.org)'/>",
            new string('x', 65537) })
            g.Raw("/api/site", g.Admin, site.With(("iconSvg", invalid)), 400);
        Assert.Equal(original, g.Raw(Icon));
        foreach (var name in new[] { "aurora", "mandarin", "white-kite" })
        {
            var draft = site.With(("iconSvg", File.ReadAllText(Example(name))), ("iconBackground", name == "white-kite"), ("accent", "Emerald"));
            var preview = g.Raw("/api/site/icon-preview", g.Admin, draft);
            Assert.NotEqual(original, preview);
            site = g.Call("/api/site", g.Admin, draft);
            Assert.Equal(preview, g.Raw(Icon));
            Assert.Null(g.Call("/api/site")["iconSvg"]);
        }
        using var icon = g.Open(Icon);
        Assert.Equal("image/svg+xml", icon.Content.Headers.ContentType!.MediaType);
        Assert.Contains("sandbox", icon.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("#067351", Encoding.UTF8.GetString(Gateway.Read(icon)));
        using var req = g.Request(Icon);
        req.Headers.IfNoneMatch.Add(icon.Headers.ETag!);
        using var cached = g.Send(req, 304);
        g.Stop();
        await g.Start();
        Assert.Equal(site.Text("iconSvg"), g.Call("/api/site/editor", g.Admin).Text("iconSvg"));
        g.Call("/api/site", g.Admin, site.With(("iconSvg", ""), ("accent", ".NET")));
        Assert.Equal(original, g.Raw(Icon));
    }

}

public partial class BrowserTests
{
    [Fact(Explicit = true)]
    public async Task IconEditor()
    {
        using var g = new Gateway();
        await g.Start();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync(new() { Locale = "en-US" });
        page.SetDefaultTimeout(6000);
        await page.GotoAsync(g.Url + "/site");
        await page.Locator("input[name=key]").FillAsync(g.Admin);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        var editor = page.Locator(".icon-editor");
        await editor.Locator("input[type=file]").SetInputFilesAsync(Example("aurora"));
        await editor.Locator("summary").ClickAsync();
        var source = editor.Locator("textarea");
        await Expect(source).ToHaveValueAsync(File.ReadAllText(Example("aurora")).Trim());
        await page.WaitForFunctionAsync("() => document.querySelector('.icon-samples img')?.src.includes('ribbon')");
        await source.FillAsync(File.ReadAllText(Example("mandarin")));
        await page.WaitForFunctionAsync("() => document.querySelector('.icon-samples img')?.src.includes('f56720')");
        await editor.EvaluateAsync("""
            (el, svg) => {
              const transfer = new DataTransfer()
              transfer.items.add(new File([svg], 'kite.svg', {type: 'image/svg+xml'}))
              el.dispatchEvent(new DragEvent('drop', {bubbles:true, dataTransfer:transfer}))
            }
            """, File.ReadAllText(Example("white-kite")));
        await Expect(source).ToHaveValueAsync(File.ReadAllText(Example("white-kite")).Trim());
        await editor.Locator("input[type=checkbox]").CheckAsync();
        await page.WaitForFunctionAsync("() => document.querySelector('.icon-samples img')?.src.includes('M2%2018') && document.querySelector('.icon-samples img')?.src.includes('rect')");
        await page.GetByRole(AriaRole.Button, new() { Name = "Publish", Exact = true }).ClickAsync();
        await Expect(page.Locator("aside .brand img")).ToHaveAttributeAsync("src", Icon + "?v=1");
        await Expect(page.Locator("link[rel=icon]")).ToHaveAttributeAsync("href", Icon + "?v=1");
        await page.WaitForFunctionAsync("() => document.querySelector('aside .brand img').naturalWidth > 0");
        await page.ReloadAsync();
        await Expect(editor.Locator("input[type=checkbox]")).ToBeCheckedAsync();
        await page.WaitForFunctionAsync("() => [...document.querySelectorAll('.icon-samples img')].filter(i => i.naturalWidth > 0).length === 2");
        var folder = Directory.CreateDirectory(Path.Combine(Gateway.Repo, "artifacts", "screenshots")).FullName;
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "site-icon.png") });
        await editor.GetByText("Restore default").ClickAsync();
        await Expect(editor.Locator("input[type=checkbox]")).ToBeDisabledAsync();
    }
}
