using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Fixtures;

public record Received(string Path, string Auth, string ApiKey, JsonNode Body);
public sealed class Upstream : IAsyncDisposable
{
    public static readonly byte[] Ok = """{"choices":[{"message":{"content":"Hello from Chats"}}],"usage":{"prompt_tokens":10,"completion_tokens":5},"vendor":true}"""u8.ToArray();
    public static readonly byte[] Stream = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\r\n\r\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":2,\"completion_tokens\":4}}\n\ndata: [DONE]\n\n");
    public const string Error = """{"error":{"message":"try later"}}""";
    readonly WebApplication host;
    public readonly ConcurrentQueue<Received> Seen = new();
    public Received Last => Seen.Last();
    public string Url => host.Urls.Single() + "/v1";
    public TaskCompletionSource Resume = Signal();
    public TaskCompletionSource Paused = Signal();
    public TaskCompletionSource Cancelled = Signal();
    public static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Func<HttpContext, JsonNode, Task>? Handler;
    public Func<HttpContext, Task>? Socket;
    public bool Protocols;
    public Upstream()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        host = builder.Build();
        host.UseWebSockets();
        host.Run(Handle);
    }
    public async Task Start() => await host.StartAsync();
    async Task Handle(HttpContext ctx)
    {
        var request = ctx.Request;
        var response = ctx.Response;
        var path = request.Path.Value!;
        if (ctx.WebSockets.IsWebSocketRequest && Socket != null) { await Socket(ctx); return; }
        var body = request.Method == "POST" ? await JsonNode.ParseAsync(request.Body) : new JsonObject();
        Seen.Enqueue(new(path, request.Headers.Authorization.ToString(), request.Headers["x-api-key"].ToString(), body!));
        response.ContentType = "application/json";
        bool stream = body!["stream"]?.GetValue<bool>() == true;
        if (stream) response.ContentType = "text/event-stream";
        if (Handler != null) { await Handler(ctx, body); return; }
        if (request.Method == "GET")
        {
            if (path != "/v1/models") { response.StatusCode = 405; return; }
            await response.WriteAsync("""{"data":[{"id":"draft-model"}]}""");
            return;
        }
        if (Protocols) { await Respond(ctx, body, stream); return; }
        if (body["model"]?.ToString() == "draft-model" && (stream || body["tools"] != null))
        {
            await Task.Delay(1500, ctx.RequestAborted);
            return;
        }
        string? mode = body["mode"]?.ToString();
        if (mode == "busy")
        {
            response.StatusCode = 429;
            response.Headers.RetryAfter = "2";
            await response.WriteAsync(Error);
        }
        else if (path == "/v1/responses")
            await response.WriteAsync("data: {\"type\":\"response.output_text.delta\",\"delta\":\"Responded\"}\n\ndata: {\"type\":\"response.completed\",\"response\":{\"usage\":{\"input_tokens\":10,\"output_tokens\":4}}}\n\n");
        else if (path == "/v1/messages")
            await response.WriteAsync("""{"content":[{"type":"text","text":"Message"}],"usage":{"input_tokens":10,"output_tokens":5}}""");
        else if (mode == "cancel")
        {
            using var registration = ctx.RequestAborted.Register(() => Cancelled.TrySetResult());
            await response.WriteAsync(": alive\n\n");
            await response.Body.FlushAsync();
            await Task.Delay(5000, ctx.RequestAborted);
        }
        else if (stream)
        {
            int cut = Array.IndexOf(Stream, (byte)0xe4) + 1;
            await response.Body.WriteAsync(Stream.AsMemory(0, cut));
            await response.Body.FlushAsync();
            if (mode == "pause") await Resume.Task.WaitAsync(TimeSpan.FromSeconds(6));
            await response.Body.WriteAsync(Stream.AsMemory(cut));
        }
        else
        {
            if (mode == "large") await response.WriteAsync(new string(' ', 1100000));
            await response.Body.WriteAsync(Ok);
        }
    }
    public async Task Respond(HttpContext ctx, JsonNode body, bool stream)
    {
        if (body["model"]?.ToString() == "busy") { ctx.Response.StatusCode = 503; return; }
        if (body["pause"]?.GetValue<bool>() == true)
        {
            Paused.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(8));
        }
        var path = ctx.Request.Path.Value!;
        var text = body["missing"] != null ? "{}" :
            body["broken"] != null ? "data: {\"type\":\"error\",\"error\":{\"message\":\"broken\"}}\n\n" :
            path.EndsWith("count_tokens") ? """{"input_tokens":9}""" :
            path.Contains("messages") ? "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":5,\"cache_read_input_tokens\":50,\"cache_creation_input_tokens\":2,\"output_tokens\":1}}}\n\ndata: {\"type\":\"content_block_delta\"}\n\ndata: {\"type\":\"message_delta\",\"usage\":{\"output_tokens\":3}}\n\n" :
            stream ? "data: {\"type\":\"response.output_text.delta\",\"delta\":\"OK\"}\n\ndata: {\"type\":\"response.completed\",\r\ndata: \"response\":{\"usage\":{\"input_tokens\":55,\"input_tokens_details\":{\"cached_tokens\":50},\"output_tokens\":3}}}\n\n" :
            """{"usage":{"input_tokens":55,"input_tokens_details":{"cached_tokens":50},"output_tokens":3}}""";
        await ctx.Response.WriteAsync(text);
    }
    public async ValueTask DisposeAsync()
    {
        Resume.TrySetResult();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await host.StopAsync(cts.Token);
        await host.DisposeAsync();
    }
}
