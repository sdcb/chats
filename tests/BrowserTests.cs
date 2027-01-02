using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

public partial class BrowserTests
{
    [Fact(Explicit = true)]
    public async Task MultiModelRouting()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        var channel = g.Add("channels", ("name", "Shared"), ("baseUrl", mock.Url), ("secret", Secret));
        for (int i = 0; i < 6; i++)
        {
            var id = g.Add("models", ("name", $"Public-{i}"));
            g.Add("bindings", ("modelId", id), ("channelId", channel), ("upstream", $"remote-{i}"), ("priority", 100));
        }
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync(new() { Locale = "en-US" });
        page.SetDefaultTimeout(7000);
        await page.GotoAsync(g.Url + "/channels");
        await page.Locator("input[name=key]").FillAsync(g.Admin);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        var wires = page.Locator(".route-wires g");
        await Expect(wires).ToHaveCountAsync(6);
        await page.GetByText("6 bindings", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("[data-channel] i[data-port]")).ToHaveCountAsync(6);
        await Expect(page.Locator(".route-power").First).ToHaveCSSAsync("height", "18px");
        var folder = Directory.CreateDirectory(Path.Combine(Gateway.Repo, "artifacts", "screenshots")).FullName;
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "multi-model.png"), FullPage = true });
        await page.Locator(".route-tools input").FillAsync("remote-4");
        await Expect(wires).ToHaveCountAsync(1);
        await Expect(page.Locator(".route-name").First).ToHaveTextAsync("Public-4");
        await wires.Locator("path.hit").ClickAsync();
        await Expect(page.Locator("[name=upstream]")).ToHaveValueAsync("remote-4");
        await page.GetByText("Discover models", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#binding-options option[value=draft-model]")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Escape");
        await page.Locator(".route-tools input").ClearAsync();
        await page.SetViewportSizeAsync(390, 844);
        await Expect(page.Locator(".linear .upstream")).ToHaveCountAsync(6);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth<=innerWidth"));
    }

    [Fact(Explicit = true)]
    public async Task PlaygroundAndAdministration()
    {
        using var g = new Gateway();
        await using var mock = new Upstream();
        await mock.Start();
        await g.Start();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync();
        var page = await browser.NewPageAsync(new() { Locale = "en-US", ViewportSize = new() { Width = 1360, Height = 860 } });
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);
        page.SetDefaultTimeout(7000);
        var folder = Directory.CreateDirectory(Path.Combine(Gateway.Repo, "artifacts", "screenshots")).FullName;
        Task Shot(string name, bool full = false) => page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = full });
        ILocator Find(string selector) => page.Locator(selector);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        Task Title(string name) => page.GetByTitle(name, new() { Exact = true }).ClickAsync();
        Task Nav(string name) => Find("nav").GetByText(name, new() { Exact = true }).ClickAsync();
        async Task Submit(string question, string answer)
        {
            var input = Find(".composer textarea");
            await input.FillAsync(question);
            await input.PressAsync("Enter");
            await Expect(Find("article.assistant p").Last).ToHaveTextAsync(answer);
            await Expect(input).ToBeEnabledAsync();
        }
        async Task Configure(params (string Name, string Value)[] fields)
        {
            await Find(".start button").ClickAsync();
            foreach (var (name, value) in fields) await Find($"dialog input[name={name}]").FillAsync(value);
            if (fields.Any(f => f.Name == "url"))
            {
                await Expect(Find("dialog input[name=protocol]:visible")).ToHaveCountAsync(0);
                await Button("Protocol capabilities").ClickAsync();
                await Expect(Find("dialog select[aria-label=Configure]")).ToHaveValueAsync("defaults");
                await Expect(Find("dialog input[name=enabled]")).ToBeHiddenAsync();
                foreach (var protocol in new[] { "responses", "responses-stream", "messages", "messages-stream" })
                    await Find($"dialog select[aria-label={protocol}]").SelectOptionAsync("on");
            }
            await Find("dialog .primary").ClickAsync();
            await Expect(Find("dialog")).ToHaveCountAsync(0);
        }
        await page.GotoAsync(g.Url);
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign in" }).ClickAsync();
        await Button("Sign in").WaitForAsync();
        await Shot("login");
        await Find("input[name=key]").FillAsync(g.Admin);
        await Button("Sign in").ClickAsync();
        await Expect(Find(".start")).ToBeVisibleAsync();
        await Configure(("name", "Lab"), ("url", mock.Url), ("secret", "local-only"));
        await Configure(("name", "Example"), ("in", "1.50"), ("out", "5"));
        await Configure(("upstream", "upstream-model"));
        await Configure(("name", "Client"));
        await Expect(Find(".secret")).ToBeVisibleAsync();
        await Button("Done").ClickAsync();
        await Expect(Find(".start")).ToHaveCountAsync(0);
        await Nav("Model routing");
        await Expect(Button("Bind")).ToHaveCountAsync(1);
        await Button("Bind").ClickAsync();
        await Expect(Find("input[name=upstream]")).ToHaveValueAsync("upstream-model");
        await Expect(Find("dialog input[name=protocol]:visible")).ToHaveCountAsync(0);
        await Find("dialog summary").Filter(new() { HasText = "Protocol restrictions" }).ClickAsync();
        await Expect(Find("dialog input[value=chat]")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Button("Example").ClickAsync();
        await Find("textarea[name=description]").FillAsync("For **coding**");
        await Find("dialog .primary").ClickAsync();
        await Expect(Find("dialog")).ToHaveCountAsync(0);
        var visitor = await browser.NewPageAsync(new() { Locale = "en-US" });
        await visitor.GotoAsync(g.Url);
        await visitor.Locator("a[href='/catalog']").ClickAsync();
        var card = visitor.Locator(".catalog article");
        await Expect(card.Locator(".site-copy strong")).ToHaveTextAsync("coding");
        await Expect(card).ToContainTextAsync("Responses");
        await Expect(card).Not.ToContainTextAsync("Chat Completions"); // Auto is usable below without advertising support.
        await Expect(card).ToContainTextAsync("$1.50");
        await Expect(card.Locator("dt")).ToHaveCountAsync(2);
        await Expect(card.Locator("pre, details")).ToHaveCountAsync(0);
        await visitor.ScreenshotAsync(new() { Path = Path.Combine(folder, "catalog.png") });
        await visitor.SetViewportSizeAsync(375, 812);
        Assert.True(await visitor.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await visitor.CloseAsync();
        await Nav("Overview");
        await Button("Open Playground").ClickAsync();
        await Submit("Hello", "你好");
        Assert.True(await Find(".composer").EvaluateAsync<bool>("e=>e.getBoundingClientRect().bottom<=innerHeight"));
        await Shot("playground");
        await Nav("Usage logs");
        await Expect(Find("tbody tr")).ToHaveCountAsync(1);
        await Expect(Find("tbody")).ToContainTextAsync("$0.000023");
        await Expect(Find(".personal thead th").GetByText("Cached", new() { Exact = true })).ToHaveCountAsync(0);
        await Expect(Find(".usage-row td").Nth(3).Locator("small")).ToContainTextAsync("Cached");
        await Button("All").ClickAsync();
        await Expect(Find(".usage-row")).ToHaveCountAsync(1);
        await Expect(Find(".usage-row button")).ToHaveCountAsync(0);
        await Find(".usage-row td").First.ClickAsync();
        await Expect(Find("tbody tr")).ToHaveCountAsync(1);
        await Nav("Runtime logs");
        await Button("Follow").ClickAsync();
        var row = Find(".diagnostics tbody tr").Filter(new() { HasText = "POST /v1/chat/completions" }).First;
        await Expect(row).ToBeVisibleAsync();
        await Button("Pause").ClickAsync();
        await row.Locator("td").Last.Locator("button").ClickAsync();
        await Expect(Find(".diagnostics tbody tr")).ToHaveCountAsync(2);
        await Shot("diagnostics");
        const string rankings = "**/api/workspace/stats?group=*";
        await page.RouteAsync(rankings, route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = """[{"label":"Alpha","cost":2308200000},{"label":"Long example name","cost":30000},{"label":"Free","cost":0}]"""
        }));
        await Nav("Overview");
        await Expect(Find(".stats b").First).ToHaveTextAsync("1");
        await Expect(Find(".rank-track")).ToHaveCountAsync(6);
        const string aligned = """
            () => [...document.querySelectorAll('.rank-list')].every(list => {
              const tracks = [...list.querySelectorAll('.rank-track')].map(el => el.getBoundingClientRect())
              return tracks.length === 3 && tracks[0].width > 0 &&
                tracks.every(t => t.left === tracks[0].left && t.right === tracks[0].right) &&
                list.scrollWidth <= list.clientWidth
            })
            """;
        Assert.True(await page.EvaluateAsync<bool>(aligned));
        await Shot("overview");
        await page.SetViewportSizeAsync(390, 844);
        Assert.True(await page.EvaluateAsync<bool>(aligned));
        await page.SetViewportSizeAsync(1360, 860);
        await page.UnrouteAsync(rankings);
        await Nav("Playground");
        await Title("Regenerate");
        await Expect(Find("article.assistant small").First).ToHaveTextAsync("2/2");
        await Title("Previous branch");
        await Expect(Find("article.assistant small").First).ToHaveTextAsync("1/2");
        await Title("Edit and fork");
        await Find(".composer textarea").FillAsync("Edited");
        await Find(".composer textarea").PressAsync("Enter");
        await Expect(Find("article.user p")).ToHaveTextAsync("Edited");
        await Expect(Find(".composer textarea")).ToBeEnabledAsync();
        await page.ReloadAsync();
        await Expect(Find("article.user p")).ToHaveTextAsync("Edited");
        await Find("article.user").GetByTitle("Previous branch").ClickAsync();
        await Expect(Find("article.user p")).ToHaveTextAsync("Hello");
        await Find("article.user").GetByTitle("Next branch").ClickAsync();
        await Expect(Find("article.user p")).ToHaveTextAsync("Edited");
        const string fits = "document.documentElement.scrollWidth<=innerWidth";
        await page.SetViewportSizeAsync(390, 844);
        Assert.True(await page.EvaluateAsync<bool>(fits));
        await page.SetViewportSizeAsync(1360, 860);
        await Title("New chat");
        await Title("Options");
        await Find(".options select").SelectOptionAsync("responses");
        await Submit("Responses", "Responded");
        Assert.Equal("Responses", mock.Last.Body["input"]![0]!.Text("content"));
        await Find(".options select").SelectOptionAsync("messages");
        await Find(".options input[type=checkbox]").UncheckAsync();
        await Submit("Messages", "Message");
        Assert.Equal(3, mock.Last.Body.Items("messages").Count);
        await Title("Inspect");
        await Expect(Find(".inspect")).ToContainTextAsync("/v1/messages");
        await Nav("Overview");
        await Expect(Find(".density, html[data-density]")).ToHaveCountAsync(0);
        await Expect(Find("header").First).ToHaveCSSAsync("height", "46px");
        await Nav("Site settings");
        await Find("[name=brand]").FillAsync("Demo Lab");
        await Find("[name=title]").FillAsync("Welcome");
        await Find("[name=content]").FillAsync("## Guide\n\nRead [docs](https://example.org)\n\n<script>bad()</script>");
        var palette = Find(".palette strong");
        await Expect(palette).ToContainTextAsync("Iris");
        await Title("Cobalt");
        await Expect(palette).ToContainTextAsync("Cobalt");
        await Expect(Find(""".palette button[title=".NET"], .palette button[title="Azure"]""")).ToHaveCountAsync(0);
        await Title("Emerald");
        await Button("¤").ClickAsync();
        await Find("[name=decimals]").SelectOptionAsync("2");
        await Expect(Find(".site-currency output")).ToHaveTextAsync("¤1,234.57");
        await Find("[name=currency]").FillAsync("Pts");
        await Expect(Find(".site-currency output")).ToHaveTextAsync("Pts1,234.57");
        await Shot("currency");
        await Button("Publish").ClickAsync();
        await Expect(page.GetByText("Published", new() { Exact = true })).ToBeVisibleAsync();
        await Expect(Find("html")).ToHaveAttributeAsync("data-accent", "Emerald");
        await Expect(Find("[name=currency]")).ToHaveValueAsync("Pts");
        await Expect(Find(".account .amount")).ToContainTextAsync("Pts");
        var guest = await browser.NewPageAsync(new() { Locale = "en-US", ViewportSize = new() { Width = 390, Height = 844 } });
        await guest.GotoAsync(g.Url);
        await Expect(guest.Locator(".hero h1")).ToContainTextAsync("Welcome");
        await Expect(guest.Locator(".site-copy h2")).ToHaveTextAsync("Guide");
        await Expect(guest.Locator(".site-copy script")).ToHaveCountAsync(0);
        await Expect(guest.Locator("html")).ToHaveAttributeAsync("data-accent", "Emerald");
        Assert.True(await guest.EvaluateAsync<bool>(fits));
        await guest.CloseAsync();
        await Expect(Find("#appearance, [title=Appearance]")).ToHaveCountAsync(0);
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await Expect(Find("html")).ToHaveAttributeAsync("data-theme", "dark");
        await Title("Theme");
        await Expect(Find("html")).ToHaveAttributeAsync("data-theme", "light");
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Expect(Find("html")).ToHaveAttributeAsync("data-theme", "light");
        await Nav("Model routing");
        var drawer = Find("dialog.drawer");
        async Task EditCapabilities()
        {
            await Expect(Button("Capabilities")).ToHaveCountAsync(0);
            await Button("Lab").ClickAsync();
            await Button("Protocol capabilities").ClickAsync();
            await drawer.Locator("select[aria-label=Configure]").SelectOptionAsync("model:upstream-model");
        }
        await EditCapabilities();
        await Expect(drawer).ToHaveCountAsync(1);
        await Expect(drawer).ToHaveCSSAsync("width", "720px");
        await Title("Maximize");
        await Expect(drawer).ToHaveCSSAsync("width", "1360px");
        await Title("Restore");
        var grip = (await drawer.Locator(".resize").BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(grip.X + 2, grip.Y + 60);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(grip.X - 70, grip.Y + 60, new() { Steps = 4 });
        await page.Mouse.UpAsync();
        Assert.True((await drawer.BoundingBoxAsync())!.Width >= 780);
        await page.Mouse.ClickAsync(20, 250);
        await Expect(drawer).ToHaveCountAsync(0);
        await EditCapabilities();
        Assert.True((await drawer.BoundingBoxAsync())!.Width >= 780);
        var compact = Find("select[aria-label=compact]");
        await compact.SelectOptionAsync("on");
        var toggle = drawer.Locator("[data-check=responses] .family-toggle");
        await toggle.ClickAsync();
        await Expect(compact).ToHaveCountAsync(0);
        await toggle.ClickAsync();
        await Expect(compact).ToHaveValueAsync("on");
        await Expect(drawer.Locator("label.search-opt input")).Not.ToBeCheckedAsync();
        await Expect(drawer.Locator("[data-check=responses-web-search]")).ToContainTextAsync("Web Search");
        await Expect(drawer.Locator("[data-check=responses-tool-search]")).ToContainTextAsync("Tool Search");
        var scope = drawer.Locator("select[aria-label=Configure]");
        await scope.SelectOptionAsync("defaults");
        await drawer.Locator("select[aria-label=count]").SelectOptionAsync("on");
        await Shot("channel-defaults");
        await scope.SelectOptionAsync("manual");
        await drawer.Locator("input[aria-label='Upstream model']").FillAsync("another-model");
        await Expect(compact).ToHaveValueAsync("auto");
        await scope.SelectOptionAsync("model:upstream-model");
        await Expect(compact).ToHaveValueAsync("on");
        await Expect(drawer.Locator("[data-check=count] option:checked")).ToHaveTextAsync("Auto · Supported");
        void Dismiss(object? sender, IDialog dialog) => _ = dialog.DismissAsync();
        page.Dialog += Dismiss;
        await page.Keyboard.PressAsync("Escape");
        await Expect(drawer).ToBeVisibleAsync();
        page.Dialog -= Dismiss;
        await Title("Retest chat");
        await Expect(drawer.Locator("[data-check=chat]")).ToContainTextAsync("Supported");
        mock.Handler = (ctx, _) => ctx.Response.WriteAsync("""
            {"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},
             "output":[{"type":"compaction","encrypted_content":"fixture-private"}],"usage":{"input_tokens":1,"output_tokens":1024}}
            """);
        await Title("Retest compact-v2");
        var truncated = drawer.Locator("[data-check=compact-v2]");
        await Expect(truncated).ToContainTextAsync("Truncated");
        await Expect(truncated.Locator(".probe-status")).ToContainTextAsync("HTTP 200");
        mock.Handler = async (ctx, _) =>
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("""{"error":{"message":"field messages is required (request id private-id)"}}""");
        };
        await Title("Retest messages");
        var failed = drawer.Locator("[data-check=messages]");
        await Expect(failed).ToContainTextAsync("Incompatible");
        mock.Handler = null;
        await failed.Locator(".probe-status").ClickAsync();
        await Expect(drawer.Locator(".probe-explanation")).ToContainTextAsync("Required field: messages");
        await Shot("capabilities");
        await drawer.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(drawer).ToHaveCountAsync(0);
        await EditCapabilities();
        await Expect(failed).ToContainTextAsync("Incompatible");
        await Expect(truncated).ToContainTextAsync("Truncated");
        await Expect(compact).ToHaveValueAsync("on");
        await scope.SelectOptionAsync("defaults");
        await Expect(drawer.Locator("select[aria-label=count]")).ToHaveValueAsync("on");
        await page.Keyboard.PressAsync("Escape");
        await Button("Probe").ClickAsync();
        await Expect(scope).ToHaveValueAsync("model:upstream-model");
        await page.Keyboard.PressAsync("Escape");
        await Expect(drawer).ToHaveCountAsync(0);
        await Button("New channel").ClickAsync();
        await drawer.Locator("[name=name]").FillAsync("Uncommitted");
        await drawer.Locator("[name=url]").FillAsync(mock.Url);
        await Button("Protocol capabilities").ClickAsync();
        await drawer.GetByRole(AriaRole.Button, new() { Name = "Discover models" }).ClickAsync();
        await Expect(drawer.Locator("select[aria-label=Configure]")).ToHaveValueAsync("model:draft-model");
        await drawer.GetByRole(AriaRole.Button, new() { Name = "Probe capabilities" }).ClickAsync();
        await Expect(drawer.Locator("[data-check=chat]")).ToContainTextAsync("Supported");
        await drawer.GetByRole(AriaRole.Button, new() { Name = "Stop", Exact = true }).ClickAsync();
        await Expect(drawer.GetByRole(AriaRole.Status)).ToContainTextAsync("Stopped");
        await Expect(drawer.Locator("[data-check=chat]")).ToContainTextAsync("Supported");
        Assert.Single(g.Overview().Items("channels"));
        void Accept(object? sender, IDialog dialog) => _ = dialog.AcceptAsync();
        page.Dialog += Accept;
        await page.Mouse.ClickAsync(10, 200);
        await Expect(drawer).ToHaveCountAsync(0);
        page.Dialog -= Accept;
        Assert.Single(g.Overview().Items("channels"));
        var channelPower = Find("[data-channel] .route-power");
        await channelPower.ClickAsync();
        await Expect(Find(".route-wires .disabled")).ToHaveCountAsync(1);
        Assert.Empty(g.Call("/api/catalog").AsArray());
        await channelPower.ClickAsync();
        await Expect(Find(".route-wires .primary-link")).ToHaveCountAsync(1);
        await Nav("Overview");
        var second = g.Add("channels", ("name", "Secondary"), ("baseUrl", mock.Url));
        await page.GotoAsync(g.Url + "/models");
        await Button("Bind").ClickAsync();
        var channels = drawer.Locator("select[name=channel]");
        var first = await channels.InputValueAsync();
        await channels.SelectOptionAsync(second.ToString());
        await Expect(drawer.Locator("[name=upstream]")).ToHaveValueAsync("");
        await Expect(drawer.Locator(".unbind-action")).ToHaveCountAsync(0);
        await channels.SelectOptionAsync(first);
        await Expect(drawer.Locator("[name=upstream]")).ToHaveValueAsync("upstream-model");
        await page.Keyboard.PressAsync("Escape");
        var target = Find($"[data-channel='{second}']");
        await Find(".route-port").ClickAsync();
        await target.Locator(".route-target").ClickAsync();
        await Expect(channels).ToHaveValueAsync(second.ToString());
        await drawer.Locator("[name=upstream]").FillAsync("fallback");
        await drawer.Locator("[name=priority]").FillAsync("10");
        await drawer.Locator(".primary").ClickAsync();
        await Expect(Find(".route-wires .backup")).ToHaveCountAsync(1);
        await target.Locator(".route-power").ClickAsync();
        await Expect(Find(".route-wires .disabled")).ToHaveCountAsync(1);
        await target.Locator(".route-power").ClickAsync();
        await Expect(Find(".route-wires .backup")).ToHaveCountAsync(1);
        await Find(".route-port").DragToAsync(target);
        await Expect(drawer.Locator("[name=upstream]")).ToHaveValueAsync("fallback");
        await page.Keyboard.PressAsync("Escape");
        await Shot("model-routing");
        await Button("List").ClickAsync();
        await Expect(Find(".linear .upstream")).ToHaveCountAsync(2);
        await Button("Graph").ClickAsync();
        await Find(".route-tools input").FillAsync("fallback");
        await Expect(Find(".route-wires g")).ToHaveCountAsync(1);
        await Find(".route-tools input").ClearAsync();
        await Button("Bind").ClickAsync();
        await channels.SelectOptionAsync(second.ToString());
        await drawer.Locator("[name=upstream]").FillAsync("unsaved");
        await Button("Remove binding").ClickAsync();
        var confirm = Find("dialog:not(.drawer)");
        await Expect(confirm).ToContainTextAsync("Example → Secondary → fallback");
        await confirm.GetByText("Cancel", new() { Exact = true }).ClickAsync();
        await Expect(drawer.Locator("[name=upstream]")).ToHaveValueAsync("unsaved");
        await Button("Remove binding").ClickAsync();
        await confirm.GetByText("Confirm", new() { Exact = true }).ClickAsync();
        await Expect(Find("dialog")).ToHaveCountAsync(0);
        await Expect(Find(".route-wires g")).ToHaveCountAsync(1);
        Assert.Equal("upstream-model", Assert.Single(g.Overview().Items("bindings"))!.Text("upstream"));
        await Nav("Overview");
        await Find("header button").Last.ClickAsync();
        await page.GetByText("中文").ClickAsync();
        await Expect(Find("h1")).ToHaveTextAsync("概览");
        await page.SetViewportSizeAsync(390, 844);
        await Shot("mobile", true);
        await Find("header .mobile").ClickAsync();
        await Nav("站点设置");
        await Expect(palette).ToContainTextAsync("翡翠绿");
        foreach (var title in new[] { "钴蓝", "鸢尾紫" })
        {
            await Title(title);
            await Expect(palette).ToContainTextAsync(title);
        }
        foreach (var name in new[] { "模型路由", "用户", "API 密钥", "账单明细", "用量统计", "使用日志", "运行日志", "概览" })
        {
            await Find("header .mobile").ClickAsync();
            await Nav(name);
            await Expect(Find("h1")).ToHaveTextAsync(name);
            Assert.True(await page.EvaluateAsync<bool>(fits), name);
        }
        await Find("header .catalog-link").ClickAsync();
        await Expect(Find(".catalog h1")).ToHaveTextAsync("模型广场");
        Assert.True(await page.EvaluateAsync<bool>(fits));
        g.Add("users", ("name", "BrowserUser"), ("password", "example-password"), ("unlimited", true));
        await page.GotoAsync(g.Url + "/policies");
        await Find("#new-policy").ClickAsync();
        await Find("[name=pool-name]").FillAsync("BrowserPool");
        Assert.True(await Find("[name=pool-name]").EvaluateAsync<bool>("e=>e.clientWidth>=150"));
        Assert.True(await Find(".pool-fields").First.EvaluateAsync<bool>("e=>e.scrollWidth<=e.clientWidth"));
        await Find(".pool-fields").First.ScreenshotAsync(new() { Path = Path.Combine(folder, "pool-fields.png") });
        await Find("#save-pool").ClickAsync();
        var pool = page.GetByRole(AriaRole.Cell, new() { Name = "BrowserPool", Exact = true });
        await Expect(pool).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(pool).ToBeVisibleAsync();
        await page.SetViewportSizeAsync(1360, 860);
        await Shot("monitor");
        await Find(".monitor tbody button").First.ClickAsync();
        await Find("[name=maxQueuedPerUser]").FillAsync("3");
        await Find("#save-pool").ClickAsync();
        await Expect(Find(".monitor tbody")).ToContainTextAsync("∞ / 3 / ∞");
        Sql(Path.Combine(g.Data,"logs.db"), """
            WITH RECURSIVE seq(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM seq WHERE i<59)
            INSERT INTO pool_minutes SELECT unixepoch()/60*60-i*60,'BrowserPool','shadow',
            json_object('peak',4+i%4,'target',8,'limit',12,'waiting',i%2,
                'counts',json_object('direct',i%5+4,'shadow',i%3),'wait',json_object(cast(i*3 as text),1),
                'firsts',1,'ttft',40+i,'tps',120+i%20,'speeds',1),'{}' FROM seq;
            """);
        await Nav("公平并发调度");
        await Find(".tabs button").Nth(1).ClickAsync();
        await Expect(Find(".monitor table")).ToBeVisibleAsync();
        await Find(".tabs button").Nth(2).ClickAsync();
        await Expect(Find(".pool-chart svg")).ToHaveCountAsync(5);
        await Find(".pool-chart svg").First.HoverAsync();
        await Expect(Find(".pool-chart line[stroke-dasharray]")).ToHaveCountAsync(5);
        await Expect(Find(".pool-chart svg path[d]:not([d=''])").First).ToBeAttachedAsync();
        Assert.True(await page.EvaluateAsync<bool>(fits));
        await Shot("trends", true);
        await page.SetViewportSizeAsync(390,844);
        Assert.True(await page.EvaluateAsync<bool>(fits));
        await Shot("trends-mobile", true);
        await page.SetViewportSizeAsync(1360,860);
        await Nav("网关性能");
        await Expect(page.GetByText("balanced", new() { Exact = true })).ToBeVisibleAsync();
        await Shot("performance");
        await page.Context.ClearCookiesAsync();
        await page.GotoAsync(g.Url + "/monitor");
        await Find("input[name=name]").FillAsync("BrowserUser");
        await Find("input[name=key]").FillAsync("example-password");
        await Find("input[name=key]").PressAsync("Enter");
        await Expect(Find(".composer textarea")).ToBeEnabledAsync();
        await Expect(Find("nav button[title=站点设置],nav button[title=运行日志]")).ToHaveCountAsync(0);
        await Expect(Find("article")).ToHaveCountAsync(0);
        await Submit("Hi", "你好");
        await Nav("API 密钥");
        await Expect(Find(".personal tbody tr")).ToHaveCountAsync(0);
        await Button("新建").ClickAsync();
        await Find("dialog input[name=name]").FillAsync("Workspace");
        await Find("dialog .primary").ClickAsync();
        await Button("完成").ClickAsync();
        await Button("禁用").ClickAsync();
        await Button("启用").ClickAsync();
        await Title("编辑");
        await Find("dialog input[name=name]").FillAsync("Personal");
        await Find("dialog .primary").ClickAsync();
        await Expect(Find(".personal tbody")).ToContainTextAsync("Personal");
        Assert.True(await Find(".key-filters").EvaluateAsync<bool>("e=>Math.abs(e.children[0].offsetTop-e.children[1].offsetTop)<3"));
        await Find(".key-filters input").FillAsync("missing");
        await Expect(Find(".personal tbody tr")).ToHaveCountAsync(0);
        await Find(".key-filters input").FillAsync("Person");
        await Expect(Find(".personal tbody tr")).ToHaveCountAsync(1);
        await Find(".key-filters input").ClearAsync();
        await Shot("personal-keys");
        await Find(".personal tbody button[title=使用日志]").ClickAsync();
        await Expect(Find("select[name=key]")).Not.ToHaveValueAsync("");
        await Expect(Find(".usage-row")).ToHaveCountAsync(0);
        await Nav("API 密钥");
        await Nav("使用日志");
        await Expect(Find(".usage-row")).ToHaveCountAsync(1);
        await Expect(Find(".personal")).Not.ToContainTextAsync("private-channel");
        await Nav("用量统计");
        await Expect(Find(".personal tbody tr")).ToHaveCountAsync(2);
        await Find("header .catalog-link").ClickAsync();
        await Expect(Find(".catalog article h2").First).ToBeVisibleAsync();
        await Expect(Find(".portal-link")).ToContainTextAsync("控制台");
        Assert.Empty(errors);
    }
}
