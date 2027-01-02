sealed class Session(Gateway g)
{
    string cookie = "";
    public JsonNode Call(string path, JsonNode? body = null, int status = 200, string? method = null)
    {
        using var req = g.Request("/api/" + path, body: body);
        req.Headers.Add("X-Chats", "1");
        if (cookie.Length > 0) req.Headers.Add("Cookie", cookie);
        if (method != null) req.Method = new(method);
        using var reply = g.Send(req, status);
        if (reply.Headers.TryGetValues("Set-Cookie", out var values))
        {
            string value = values.First();
            Assert.True(value.Contains("httponly", StringComparison.OrdinalIgnoreCase) || path is "logout" or "password");
            cookie = value.Split(';')[0];
        }
        byte[] data = Gateway.Read(reply);
        return data.Length == 0 ? Obj() : JsonNode.Parse(data)!;
    }
    public void Login(string name, string password, int status = 204) => Call("login", Obj(("name", name), ("password", password)), status);
}

public class HistoryTests
{
    [Fact]
    public async Task SessionsGrantsBranchesAndRestore()
    {
        using var g = new Gateway();
        await g.Start();
        var a = new Session(g);
        var b = new Session(g);
        var c = new Session(g);
        var admin = new Session(g);
        const string password = "example-only-123", other = "example-only-456";
        var user = g.Add("users", ("name", "Client"), ("password", password));
        g.Add("users", ("name", "Other"), ("password", other));
        g.Add("channels", ("name", "private-channel"), ("baseUrl", "http://127.0.0.1:1/v1"), ("secret", "canary"));
        g.Raw("/api/login", null, Obj(("name", "Admin"), ("password", g.Admin)), 403);
        admin.Login("Admin", g.Admin);
        admin.Call("password", Obj(("current", g.Admin), ("password", "updated-password")), 204);
        admin.Login("Admin", g.Admin, 401);
        g.Raw("/api/overview", g.Admin, status: 401);
        admin.Login("Admin", "updated-password");
        a.Login("Client", password);
        b.Login("Client", password);
        c.Login("Other", other);
        var state = a.Call("overview");
        Assert.Empty(state.Items("channels"));
        Assert.Single(state.Items("users"));
        Assert.False(state["me"]!.Flag("admin"));
        foreach (var endpoint in new[] { "diagnostics", "monitor", "monitor/policies", "concurrency/history", "attempts/example" }) a.Call(endpoint, status: 403);
        foreach (var endpoint in new[] { "site", "channels/discover", "channels/probe" }) a.Call(endpoint, Obj(), 403);
        a.Call("probe", Obj(("channel", 1)), 403);
        a.Call("capabilities", Obj(("action", "discover"), ("channel", 1)), 403);
        a.Call("pools", Obj(("name", "denied")), 403);
        a.Call("settle/example", Obj(("amount", 0)), 403);
        a.Call("manage/credit", Obj(("userId", user), ("amount", 1)), 403);
        a.Call("manage/keys", Obj(("name", "key"), ("userId", 1)), 403);
        var key = a.Call("manage/keys", Obj(("name", "key"), ("userId", user)));
        var mine = Obj(("id", key["id"]));
        foreach (var action in new[] { "revoke", "delete-key", "copy-key", "key-status", "keys" })
        {
            c.Call("manage/" + action, mine, 403);
            admin.Call("manage/" + action, mine.With(("userId", user)), 403);
        }
        admin.Call("manage/keys", Obj(("userId", user), ("name", "foreign")), 403);
        Assert.Empty(admin.Call("overview").Items("keys"));
        Assert.Equal(key.Text("key"), a.Call("manage/copy-key", mine).Text("key"));
        a.Call("manage/keys", mine.With(("userId", user), ("name", "edited"), ("budget", 400)));
        Assert.Equal("edited", a.Call("overview")["keys"]![0]!.Text("name"));
        a.Call("manage/key-status", mine.With(("enabled", false)));
        g.Raw("/v1/models", key.Text("key"), status: 401);
        a.Call("manage/key-status", mine.With(("enabled", true)));
        g.Raw("/v1/models", key.Text("key"));
        a.Call("manage/revoke", Obj(("id", key["id"])));
        g.Raw("/v1/models", key.Text("key"), status: 401);
        a.Call("manage/delete-key", mine);
        Assert.Empty(a.Call("overview").Items("keys"));
        a.Call("manage/key-status", mine.With(("enabled", true)), 403);
        Assert.Equal(0L, Sql(g.Db, "SELECT count(*) FROM api_keys WHERE protected_key IS NOT NULL"));
        var thread = a.Call("conversations", Obj(("title", "First"), ("settings", Obj(("model", "test")))));
        var path = "conversations/" + thread.Text("id");
        Assert.Equal(thread.Text("id"), b.Call("conversations")[0]!.Text("id"));
        Assert.Empty(c.Call("conversations").AsArray());
        c.Call(path, status: 404);
        c.Call(path, Obj(("title", "No")), 404, "PATCH");
        var parts = new JsonArray(Obj(("type", "text"), ("text", "hi")));
        var question = a.Call(path + "/messages", Obj(("role", "user"), ("parts", parts), ("complete", true)));
        var draft = Obj(("parent", question["id"]), ("role", "assistant"), ("parts", parts), ("complete", false));
        c.Call(path + "/messages", draft, 404);
        var another = b.Call("conversations", Obj(("title", "Another")));
        b.Call("conversations/" + another.Text("id") + "/messages", draft, 400);
        var first = a.Call(path + "/messages", draft).Text("id");
        var reply = path + "/messages/" + first;
        var complete = Obj(("parts", parts), ("complete", true));
        a.Call(reply, complete, method: "PATCH");
        a.Call(reply, complete, 400, "PATCH");
        var second = b.Call(path + "/messages", draft);
        var view = a.Call(path);
        Assert.Equal(second.Text("id"), view["conversation"]!.Text("head"));
        Assert.Equal(3, view.Items("messages").Count);
        Assert.Equal(first, a.Call(path, Obj(("head", first)), method: "PATCH").Text("head"));
        a.Call("password", Obj(("current", password), ("password", "new-password-123")), 204);
        b.Call("overview", status: 401);
        b.Login("Client", "new-password-123");
        var patch = Obj(("id", user), ("name", "Client"), ("enabled", false));
        admin.Call("manage/users", patch);
        b.Call("overview", status: 401);
        admin.Call("manage/users", patch.With(("enabled", true), ("password", "new-password-456")));
        g.Cli("db", "backup", "gw.db");
        g.Cli("db", "backup", "play.db", "--chats");
        Assert.NotEqual(0, g.Run("db", "backup", "play.db", "--playground").ExitCode);
        Assert.True(JsonNode.DeepEquals(new JsonArray("ok"), g.Command("db", "integrity-check", "--json")));
        Assert.Equal("3.55.0", g.Command("db", "status", "--json").Text("sqlite"));
        Assert.True(g.Command("db", "schema").AsArray().Count > 10);
        g.Stop();
        await g.Start();
        b.Login("Client", "new-password-456");
        Assert.Equal(first, b.Call(path)["conversation"]!.Text("head"));
        b.Call(path, Obj(), 204, "DELETE");
        b.Call(path, status: 404);
        b.Call("logout", Obj(), 204);
        b.Call("overview", status: 401);
        g.Stop();
        using var restored = new Gateway();
        Directory.CreateDirectory(restored.Data);
        File.Copy(Path.Combine(g.Root, "gw.db"), restored.Db);
        File.Copy(Path.Combine(g.Data, "workspace.key"), Path.Combine(restored.Data, "workspace.key"));
        var backup = Path.Combine(g.Root, "play.db");
        var legacy = Path.Combine(restored.Data, "playground.db");
        File.Copy(backup, legacy);
        await restored.Start();
        var fresh = new Session(restored);
        fresh.Login("Client", "new-password-456");
        Assert.Equal(3, fresh.Call(path).Items("messages").Count);
        Assert.Equal(first, fresh.Call(path)["conversation"]!.Text("head"));
        Assert.Equal(3L, Sql(backup, "select count(*) from messages"));
        Assert.True(File.Exists(Path.Combine(restored.Data, "chats.db")));
        Assert.False(File.Exists(legacy));
        Sql(Path.Combine(g.Data, "chats.db"), "update schema_migrations set checksum='invalid'");
        Assert.NotEqual(0, g.Run("db", "migrate").ExitCode);
    }
}
