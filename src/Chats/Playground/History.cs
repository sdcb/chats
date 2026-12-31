using System.Text.Json;

namespace Chats;

record Conversation(string Id, string Title, long Updated, string? Head, JsonElement Settings);
record Message(string Id, string? Parent, string Role, JsonElement Parts, string? Model, long Created, string? Request, bool Complete);
record ThreadView(Conversation Conversation, Message[] Messages);
record EditThread(string? Title, JsonElement Settings, string? Head);
record EditMessage(string? Parent, string? Role, JsonElement Parts, string? Model, string? Request, bool Complete);

sealed partial class Store
{
    static JsonElement Json(string data)
    {
        using var doc = JsonDocument.Parse(data);
        return doc.RootElement.Clone();
    }
    static Conversation ConversationRow(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetInt64(2), Str(r, 3), Json(r.GetString(4)));
    const string Threads = "SELECT id,title,updated,head,settings FROM conversations WHERE user_id=$p0";
    public Conversation[] History(long user) => Read(Threads + " ORDER BY updated DESC,rowid DESC", ConversationRow, user);
    Conversation Owned(long user, string id) => Read(Threads + " AND id=$p1", ConversationRow, user, id).SingleOrDefault()
        ?? throw new KeyNotFoundException();
    public ThreadView View(long user, string id) => Atomic(() => new ThreadView(Owned(user, id),
        Read("SELECT id,parent,role,parts,model,created,request,complete FROM messages WHERE conversation=$p0 ORDER BY rowid",
            r => new Message(r.GetString(0), Str(r, 1), r.GetString(2), Json(r.GetString(3)), Str(r, 4), r.GetInt64(5), Str(r, 6), r.GetBoolean(7)), id)));

    static long Millis => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    void CheckParent(string id, string? parent)
    {
        if (parent != null && Number("SELECT count(*) FROM messages WHERE conversation=$p0 AND id=$p1", id, parent) != 1)
            throw new ArgumentException("Invalid branch.");
    }
    public Conversation Edit(long user, string? id, EditThread edit) => Atomic(() =>
    {
        string? title = edit.Title == null ? null : Text(edit.Title);
        string? settings = edit.Settings.ValueKind == JsonValueKind.Object ? edit.Settings.GetRawText() : null;
        if (settings?.Length > 65536) throw new ArgumentException("Settings too large.");
        if (id == null)
        {
            id = Guid.NewGuid().ToString("N");
            Run("INSERT INTO conversations VALUES($p0,$p1,$p2,$p3,NULL,$p4)", id, user, title ?? "New chat", Millis, settings ?? "{}");
        }
        else
        {
            Owned(user, id);
            CheckParent(id, edit.Head);
            Run("UPDATE conversations SET title=coalesce($p1,title),settings=coalesce($p2,settings),head=coalesce($p3,head),updated=$p4 WHERE id=$p0",
                id, title, settings, edit.Head, Millis);
        }
        return Owned(user, id);
    });
    public void Delete(long user, string id) => Run("DELETE FROM conversations WHERE id=$p0 AND user_id=$p1", id, user);
    public Message Append(long user, string id, string? draft, EditMessage edit) => Atomic(() =>
    {
        Owned(user, id);
        if (edit.Parts.ValueKind != JsonValueKind.Array || edit.Parts.GetArrayLength() is 0 or > 128 ||
            edit.Parts.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String || type.GetString() is not ("text" or "reasoning" or "image" or "file" or "tool_call" or "tool_result")
                || (type.GetString() == "text" && (!p.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String))))
            throw new ArgumentException("Expected ordered message parts.");
        string json = edit.Parts.GetRawText();
        if (json.Length > 2097152 || edit.Model?.Length > 128 || edit.Request?.Length > 128) throw new ArgumentException("Message too large.");
        if (draft == null)
        {
            if (edit.Role is not ("user" or "assistant") || (edit.Role == "user" && !edit.Complete)) throw new ArgumentException("Invalid role.");
            CheckParent(id, edit.Parent);
            draft = Guid.NewGuid().ToString("N");
            Run("INSERT INTO messages VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8)",
                draft, id, edit.Parent, edit.Role, json, edit.Model, Millis, edit.Request, edit.Complete);
            Run("UPDATE conversations SET head=$p1,updated=$p2 WHERE id=$p0", id, draft, Millis);
        }
        else if (Run("""
            UPDATE messages SET parts=$p0,complete=$p1,request=coalesce($p2,request)
            WHERE conversation=$p3 AND id=$p4 AND role='assistant' AND complete=0
            """, json, edit.Complete, edit.Request, id, draft) != 1) throw new ArgumentException("Draft unavailable.");
        return Read("SELECT id,parent,role,parts,model,created,request,complete FROM messages WHERE id=$p0",
            r => new Message(r.GetString(0), Str(r, 1), r.GetString(2), Json(r.GetString(3)), Str(r, 4), r.GetInt64(5), Str(r, 6), r.GetBoolean(7)), draft).Single();
    });
}

static class HistoryApi
{
    public static void Map(WebApplication app, string path)
    {
        const string root = "/api/conversations";
        string file = Store.Playground(path);
        static long Owner(HttpContext ctx) => Access.Current(ctx)!.UserId;
        static string Id(HttpContext ctx) => ctx.Request.RouteValues["id"]!.ToString()!;
        app.MapGet(root, new RequestDelegate(async ctx =>
        {
            using var db = new Store(file);
            await ctx.Response.WriteAsJsonAsync(db.History(Owner(ctx)), Wire.Default.ConversationArray);
        }));
        app.MapGet(root + "/{id}", new RequestDelegate(async ctx =>
        {
            using var db = new Store(file);
            await ctx.Response.WriteAsJsonAsync(db.View(Owner(ctx), Id(ctx)), Wire.Default.ThreadView);
        }));
        app.MapDelete(root + "/{id}", new RequestDelegate(ctx =>
        {
            using var db = new Store(file);
            db.Delete(Owner(ctx), Id(ctx));
            ctx.Response.StatusCode = 204;
            return Task.CompletedTask;
        }));
        RequestDelegate edit = async ctx =>
        {
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.EditThread, ctx.RequestAborted) ?? throw new ArgumentException("Missing thread.");
            using var db = new Store(file);
            await ctx.Response.WriteAsJsonAsync(db.Edit(Owner(ctx), ctx.Request.RouteValues["id"]?.ToString(), input), Wire.Default.Conversation);
        };
        RequestDelegate append = async ctx =>
        {
            var input = await ctx.Request.ReadFromJsonAsync(Wire.Default.EditMessage, ctx.RequestAborted) ?? throw new ArgumentException("Missing message.");
            using var db = new Store(file);
            await ctx.Response.WriteAsJsonAsync(db.Append(Owner(ctx), Id(ctx), ctx.Request.RouteValues["draft"]?.ToString(), input), Wire.Default.Message);
        };
        app.MapPost(root, edit);
        app.MapPatch(root + "/{id}", edit);
        app.MapPost(root + "/{id}/messages", append);
        app.MapPatch(root + "/{id}/messages/{draft}", append);
    }
}
