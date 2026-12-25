using Chats.BE.Controllers.Chats.Chats;
using Chats.BE.Controllers.Users.Usages.Dtos;
using Chats.BE.Services.Configs;
using Chats.BE.Services.Models;
using Chats.BE.Services.Models.ChatServices;
using Chats.BE.Services.Models.ChatServices.OpenAI.Special;
using Chats.BE.Services.Models.Dtos;
using Chats.BE.Services.Models.Neutral;
using Chats.BE.Services.RequestTracing;
using Chats.BE.Services.Sessions;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;
using Chats.DB.Enums;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Chats.BE.UnitTest.ChatServices.Response;

public class ResponseApiWebSocketTests
{
    private sealed class FakeWebSocketTransport : IResponseWebSocketTransport
    {
        public bool IsOpen { get; private set; }
        public Uri? ConnectedUri { get; private set; }
        public IReadOnlyDictionary<string, string>? ConnectedHeaders { get; private set; }
        public int ConnectCount { get; private set; }
        public Exception? ConnectException { get; init; }
        public List<string> SentBodies { get; } = [];
        public Queue<string[]> ScriptedResponses { get; } = new();
        private Queue<string>? _incoming;

        public Task ConnectAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
        {
            ConnectCount++;
            if (ConnectException != null)
            {
                return Task.FromException(ConnectException);
            }
            ConnectedUri = uri;
            ConnectedHeaders = headers;
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task SendTextAsync(string text, CancellationToken cancellationToken)
        {
            SentBodies.Add(text);
            _incoming = new Queue<string>(ScriptedResponses.Count > 0 ? ScriptedResponses.Dequeue() : []);
            return Task.CompletedTask;
        }

        public Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            if (_incoming == null || _incoming.Count == 0)
            {
                return Task.FromResult<string?>(null);
            }
            return Task.FromResult<string?>(_incoming.Dequeue());
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CapturingHttpClientFactory(HttpStatusCode statusCode, string responseBody, Action<HttpRequestMessage, string?> onRequest) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(new CapturingHandler(statusCode, responseBody, onRequest));
        }

        private sealed class CapturingHandler(HttpStatusCode statusCode, string responseBody, Action<HttpRequestMessage, string?> onRequest) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                onRequest(request, body);
                HttpResponseMessage response = new(statusCode)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, "text/event-stream")
                };
                return response;
            }
        }
    }

    private static ChatRequest CreateBaseChatRequest(ResponseWebSocketSession? session, string? systemPrompt = null, bool supportsWebSockets = true)
    {
        DateTime now = DateTime.UtcNow;
        ModelKeySnapshot modelKeySnapshot = new()
        {
            Id = 11,
            ModelKeyId = 16,
            Name = "TestKey",
            Secret = "test-api-key",
            Host = "https://redacted.openai.azure.com",
            ModelProviderId = (short)DBModelProvider.AzureAIFoundry,
            CreatedAt = now,
        };
        ModelKey modelKey = new()
        {
            Id = 16,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentSnapshotId = modelKeySnapshot.Id,
            CurrentSnapshot = modelKeySnapshot,
        };
        modelKeySnapshot.ModelKey = modelKey;

        ModelSnapshot modelSnapshot = new()
        {
            Id = 21,
            ModelId = 1,
            Name = "gpt-6.3-astra",
            DeploymentName = "gpt-6.3-astra",
            ModelKeyId = modelKey.Id,
            ModelKeySnapshotId = modelKeySnapshot.Id,
            ModelKeySnapshot = modelKeySnapshot,
            AllowStreaming = true,
            AllowVision = true,
            ApiTypeId = (byte)DBApiType.OpenAIResponse,
            UseAsyncApi = false,
            SupportsWebSockets = supportsWebSockets,
            MinTemperature = 0,
            MaxTemperature = 2,
            CreatedAt = now,
        };
        Model model = new()
        {
            Id = 1,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentSnapshotId = modelSnapshot.Id,
            CurrentSnapshot = modelSnapshot,
        };
        modelSnapshot.Model = model;

        ChatConfig chatConfig = new()
        {
            Id = 1,
            ModelId = 1,
            Model = model,
            Temperature = 1,
            Effort = ReasoningEfforts.Low,
        };

        return new ChatRequest
        {
            Messages = [NeutralMessage.FromUserText("hello")],
            ChatConfig = chatConfig,
            System = systemPrompt == null ? null : NeutralSystemMessage.FromText(systemPrompt),
            Source = UsageSource.WebChat,
            ResponseWebSocketSession = session,
        };
    }

    private static async Task<List<ChatSegment>> DrainAsync(ResponseApiService service, ChatRequest request)
    {
        List<ChatSegment> segments = [];
        await foreach (ChatSegment segment in service.ChatStreamed(request, CancellationToken.None))
        {
            segments.Add(segment);
        }
        return segments;
    }

    private static string[] Step1ToolCallEvents() =>
    [
        """{"type":"response.created","response":{"id":"resp_1","status":"in_progress"}}""",
        """{"type":"response.output_item.added","item":{"type":"function_call","call_id":"call_1","name":"get_secret_word"}}""",
        """{"type":"response.function_call_arguments.delta","delta":"{}"}""",
        """{"type":"response.output_item.done","item":{"type":"function_call","call_id":"call_1","name":"get_secret_word"}}""",
        """{"type":"response.completed","response":{"id":"resp_1","status":"completed","output":[],"usage":{"input_tokens":10,"output_tokens":5}}}""",
    ];

    private static string[] Step2TextEvents(string text = "flamingo", string responseId = "resp_2") =>
    [
        "{\"type\":\"response.created\",\"response\":{\"id\":\"" + responseId + "\",\"status\":\"in_progress\"}}",
        "{\"type\":\"response.output_text.delta\",\"delta\":\"" + text + "\"}",
        "{\"type\":\"response.completed\",\"response\":{\"id\":\"" + responseId + "\",\"status\":\"completed\",\"output\":[],\"usage\":{\"input_tokens\":12,\"output_tokens\":5}}}",
    ];

    [Fact]
    public async Task WebSocket_ShouldReuseConnectionAndSendIncrementalToolOutput()
    {
        // Arrange
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step1ToolCallEvents());
        transport.ScriptedResponses.Enqueue(Step2TextEvents());
        ResponseWebSocketSession session = new(() => transport);
        ChatRequest request = CreateBaseChatRequest(session, systemPrompt: "system prompt");
        ResponseApiService service = new(new ThrowingHttpClientFactory(), NullLogger<ResponseApiService>.Instance);

        // Act: step 1 (full input, tool call)
        List<ChatSegment> step1Segments = await DrainAsync(service, request);
        request = request with
        {
            Messages =
            [
                .. request.Messages,
                NeutralMessage.FromAssistant(NeutralToolCallContent.Create("call_1", "get_secret_word", "{}")),
                NeutralMessage.FromTool(NeutralToolCallResponseContent.Create("call_1", "flamingo")),
            ]
        };
        // Act: step 2 (incremental tool output on the same socket)
        List<ChatSegment> step2Segments = await DrainAsync(service, request);

        // Assert transport/session behavior
        Assert.Equal(1, transport.ConnectCount);
        Assert.Equal("wss://redacted.openai.azure.com/openai/v1/responses", transport.ConnectedUri?.ToString());
        Assert.Equal("Bearer test-api-key", transport.ConnectedHeaders?["Authorization"]);
        Assert.Equal(2, transport.SentBodies.Count);
        Assert.Contains(step1Segments.OfType<ToolCallSegment>(), x => x.Id == "call_1" && x.Name == "get_secret_word");
        Assert.Equal("flamingo", string.Concat(step2Segments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.Equal("resp_2", session.PreviousResponseId);
        Assert.Equal(request.Messages.Count, session.SentMessageCount);

        using JsonDocument first = JsonDocument.Parse(transport.SentBodies[0]);
        JsonElement firstRoot = first.RootElement;
        Assert.Equal("response.create", firstRoot.GetProperty("type").GetString());
        Assert.Equal("gpt-6.3-astra", firstRoot.GetProperty("model").GetString());
        Assert.False(firstRoot.GetProperty("store").GetBoolean());
        Assert.False(firstRoot.TryGetProperty("stream", out _));
        Assert.False(firstRoot.TryGetProperty("previous_response_id", out _));
        JsonElement[] firstInput = firstRoot.GetProperty("input").EnumerateArray().ToArray();
        Assert.Equal("system", firstInput[0].GetProperty("role").GetString());
        Assert.Equal("system prompt", firstInput[0].GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Contains(firstInput, item => item.GetProperty("role").GetString() == "user"
            && item.GetProperty("content")[0].GetProperty("text").GetString() == "hello");

        using JsonDocument second = JsonDocument.Parse(transport.SentBodies[1]);
        JsonElement secondRoot = second.RootElement;
        Assert.Equal("response.create", secondRoot.GetProperty("type").GetString());
        Assert.Equal("resp_1", secondRoot.GetProperty("previous_response_id").GetString());
        Assert.False(secondRoot.TryGetProperty("stream", out _));
        JsonElement[] secondInput = secondRoot.GetProperty("input").EnumerateArray().ToArray();
        JsonElement onlyInput = Assert.Single(secondInput);
        Assert.Equal("function_call_output", onlyInput.GetProperty("type").GetString());
        Assert.Equal("call_1", onlyInput.GetProperty("call_id").GetString());
        Assert.Equal("flamingo", onlyInput.GetProperty("output").GetString());
    }

    [Fact]
    public async Task WebSocket_ShouldFallBackToHttpWhenContinuationFailsBeforeOutput()
    {
        // Arrange: step 1 succeeds over WS; step 2 returns previous_response_not_found before any output.
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step1ToolCallEvents());
        transport.ScriptedResponses.Enqueue([
            """{"type":"error","status":400,"error":{"type":"invalid_request_error","code":"previous_response_not_found","message":"Previous response not found."}}""",
        ]);
        ResponseWebSocketSession session = new(() => transport);

        const string httpSse =
            "event: response.output_text.delta\n" +
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"http-fallback\"}\n\n" +
            "event: response.completed\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_http\",\"status\":\"completed\",\"usage\":{\"input_tokens\":5,\"output_tokens\":2}}}\n\n";
        List<string> httpBodies = [];
        CapturingHttpClientFactory httpFactory = new(HttpStatusCode.OK, httpSse, (_, body) => { if (body != null) httpBodies.Add(body); });
        ResponseApiService service = new(httpFactory, NullLogger<ResponseApiService>.Instance);
        ChatRequest request = CreateBaseChatRequest(session);

        // Act
        _ = await DrainAsync(service, request);
        request = request with
        {
            Messages =
            [
                .. request.Messages,
                NeutralMessage.FromAssistant(NeutralToolCallContent.Create("call_1", "get_secret_word", "{}")),
                NeutralMessage.FromTool(NeutralToolCallResponseContent.Create("call_1", "flamingo")),
            ]
        };
        List<ChatSegment> step2Segments = await DrainAsync(service, request);

        // Assert
        Assert.Equal(2, transport.SentBodies.Count);
        using (JsonDocument secondWs = JsonDocument.Parse(transport.SentBodies[1]))
        {
            Assert.Equal("resp_1", secondWs.RootElement.GetProperty("previous_response_id").GetString());
        }
        Assert.Equal("http-fallback", string.Concat(step2Segments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.True(session.Disabled);
        string httpBody = Assert.Single(httpBodies);
        using JsonDocument httpJson = JsonDocument.Parse(httpBody);
        Assert.True(httpJson.RootElement.TryGetProperty("stream", out JsonElement httpStream) && httpStream.GetBoolean());
        Assert.False(httpJson.RootElement.TryGetProperty("previous_response_id", out _));
        Assert.Contains(httpJson.RootElement.GetProperty("input").EnumerateArray(), item =>
            item.TryGetProperty("output", out JsonElement output) && output.GetString() == "flamingo");
    }

    [Fact]
    public async Task WebSocket_ShouldFallBackToHttpAndBackOffWhenConnectFails()
    {
        // Arrange
        FakeWebSocketTransport failingTransport = new() { ConnectException = new WebSocketException("WebSocket not supported") };
        ResponseWebSocketSession failingSession = new(() => failingTransport);

        const string httpSse =
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"http-answer\"}\n\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_http\",\"status\":\"completed\",\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}}\n\n";
        int httpCalls = 0;
        CapturingHttpClientFactory httpFactory = new(HttpStatusCode.OK, httpSse, (_, _) => httpCalls++);
        ResponseApiService service = new(httpFactory, NullLogger<ResponseApiService>.Instance);

        // Act: first call tries WS, fails to connect, falls back to HTTP
        List<ChatSegment> firstSegments = await DrainAsync(service, CreateBaseChatRequest(failingSession));

        // Assert
        Assert.Equal(1, failingTransport.ConnectCount);
        Assert.Equal("http-answer", string.Concat(firstSegments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.True(failingSession.Disabled);
        Assert.Equal(1, httpCalls);

        // Act: second call within backoff window should skip WS and use HTTP directly
        FakeWebSocketTransport secondTransport = new();
        ResponseWebSocketSession secondSession = new(() => secondTransport);
        List<ChatSegment> secondSegments = await DrainAsync(service, CreateBaseChatRequest(secondSession));

        // Assert
        Assert.Equal(0, secondTransport.ConnectCount);
        Assert.Equal("http-answer", string.Concat(secondSegments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.Equal(2, httpCalls);
    }

    [Fact]
    public async Task WebSocket_ShouldNotBeUsedWhenModelDisablesIt()
    {
        // Arrange: model checkbox is off; WS must not be attempted and HTTP SSE is used directly.
        FakeWebSocketTransport transport = new();
        ResponseWebSocketSession session = new(() => transport);
        const string httpSse =
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"http-only\"}\n\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_http\",\"status\":\"completed\",\"usage\":{\"input_tokens\":1,\"output_tokens\":1}}}\n\n";
        int httpCalls = 0;
        CapturingHttpClientFactory httpFactory = new(HttpStatusCode.OK, httpSse, (_, _) => httpCalls++);
        ResponseApiService service = new(httpFactory, NullLogger<ResponseApiService>.Instance);

        // Act
        List<ChatSegment> segments = await DrainAsync(service, CreateBaseChatRequest(session, supportsWebSockets: false));

        // Assert
        Assert.Equal(0, transport.ConnectCount);
        Assert.Empty(transport.SentBodies);
        Assert.Equal(1, httpCalls);
        Assert.Equal("http-only", string.Concat(segments.OfType<TextChatSegment>().Select(x => x.Text)));
    }

    private static ResponseWebSocketTraceRecorder CreateTraceRecorder(
        CapturingRequestTraceQueue queue,
        RequestTraceConfig? config = null,
        string? traceId = "trace-ws-test",
        int? userId = 42)
    {
        DefaultHttpContext httpContext = new();
        if (traceId != null)
        {
            httpContext.TraceIdentifier = traceId;
        }

        if (userId.HasValue)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(JwtPropertyKeys.UserId, userId.Value.ToString()),
            ]));
        }

        HttpContextAccessor accessor = new() { HttpContext = httpContext };
        return new ResponseWebSocketTraceRecorder(
            new StaticRequestTraceConfigProvider(config ?? new RequestTraceConfig { Enabled = true }),
            queue,
            accessor,
            new NoOpUrlEncryptionService(),
            NullLogger<ResponseWebSocketTraceRecorder>.Instance);
    }

    [Fact]
    public async Task WebSocket_RecordsIncrementalStepsInRequestTrace()
    {
        // Arrange
        CapturingRequestTraceQueue queue = new();
        ResponseWebSocketTraceRecorder recorder = CreateTraceRecorder(queue);
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step1ToolCallEvents());
        transport.ScriptedResponses.Enqueue(Step2TextEvents());
        ResponseWebSocketSession session = new(() => transport);
        ChatRequest request = CreateBaseChatRequest(session, systemPrompt: "system prompt");
        ResponseApiService service = new(new ThrowingHttpClientFactory(), NullLogger<ResponseApiService>.Instance, recorder);

        // Act: step 1 (full input) + step 2 (incremental tool output on same socket)
        List<ChatSegment> step1Segments = await DrainAsync(service, request);
        request = request with
        {
            Messages =
            [
                .. request.Messages,
                NeutralMessage.FromAssistant(NeutralToolCallContent.Create("call_1", "get_secret_word", "{}")),
                NeutralMessage.FromTool(NeutralToolCallResponseContent.Create("call_1", "flamingo")),
            ]
        };
        List<ChatSegment> step2Segments = await DrainAsync(service, request);

        // Assert: stream output unchanged
        Assert.Contains(step1Segments.OfType<ToolCallSegment>(), x => x.Id == "call_1" && x.Name == "get_secret_word");
        Assert.Equal("flamingo", string.Concat(step2Segments.OfType<TextChatSegment>().Select(x => x.Text)));

        RequestTraceRequestHeaderWriteModel[] headers = [.. queue.Items.OfType<RequestTraceRequestHeaderWriteModel>()];
        RequestTraceRequestBodyWriteModel[] requestBodies = [.. queue.Items.OfType<RequestTraceRequestBodyWriteModel>()];
        RequestTraceResponseHeaderWriteModel[] responseHeaders = [.. queue.Items.OfType<RequestTraceResponseHeaderWriteModel>()];
        RequestTraceResponseBodyWriteModel[] responseBodies = [.. queue.Items.OfType<RequestTraceResponseBodyWriteModel>()];

        Assert.Equal(2, headers.Length);
        Assert.All(headers, x =>
        {
            Assert.Equal(ResponseWebSocketTraceRecorder.WebSocketMethod, x.Method);
            Assert.Equal("wss://redacted.openai.azure.com/openai/v1/responses", x.Url);
            Assert.Equal(HttpClientNames.ChatServiceResponseApiWebSocket, x.Source);
            Assert.Equal(RequestTraceDirection.Outbound, x.Direction);
            Assert.Equal("trace-ws-test", x.TraceId);
            Assert.Equal(42, x.UserId);
            Assert.Contains("Authorization: ***", x.RequestHeaders);
            Assert.DoesNotContain("test-api-key", x.RequestHeaders);
        });

        Assert.Equal(2, requestBodies.Length);
        using (JsonDocument firstBody = JsonDocument.Parse(requestBodies[0].RequestBody!))
        {
            Assert.Equal("response.create", firstBody.RootElement.GetProperty("type").GetString());
            Assert.False(firstBody.RootElement.TryGetProperty("previous_response_id", out _));
        }
        using (JsonDocument secondBody = JsonDocument.Parse(requestBodies[1].RequestBody!))
        {
            Assert.Equal("resp_1", secondBody.RootElement.GetProperty("previous_response_id").GetString());
            Assert.Contains(secondBody.RootElement.GetProperty("input").EnumerateArray(), item =>
                item.TryGetProperty("output", out JsonElement output) && output.GetString() == "flamingo");
        }

        Assert.Equal(2, responseHeaders.Length);
        Assert.All(responseHeaders, x =>
        {
            Assert.Equal((short)101, x.StatusCode);
            Assert.Equal(ResponseWebSocketTraceRecorder.WebSocketMethod, x.Method);
        });

        Assert.Equal(2, responseBodies.Length);
        Assert.Contains("response.completed", responseBodies[0].ResponseBody);
        Assert.Contains("resp_2", responseBodies[1].ResponseBody);
    }

    [Fact]
    public async Task WebSocket_RecordsFallbackExceptionInRequestTrace()
    {
        // Arrange: step 1 succeeds; step 2 returns previous_response_not_found before output and falls back to HTTP.
        CapturingRequestTraceQueue queue = new();
        ResponseWebSocketTraceRecorder recorder = CreateTraceRecorder(queue);
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step1ToolCallEvents());
        transport.ScriptedResponses.Enqueue([
            """{"type":"error","status":400,"error":{"type":"invalid_request_error","code":"previous_response_not_found","message":"Previous response not found."}}""",
        ]);
        ResponseWebSocketSession session = new(() => transport);
        const string httpSse =
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"http-fallback\"}\n\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_http\",\"status\":\"completed\",\"usage\":{\"input_tokens\":5,\"output_tokens\":2}}}\n\n";
        CapturingHttpClientFactory httpFactory = new(HttpStatusCode.OK, httpSse, (_, _) => { });
        ResponseApiService service = new(httpFactory, NullLogger<ResponseApiService>.Instance, recorder);
        ChatRequest request = CreateBaseChatRequest(session);

        _ = await DrainAsync(service, request);
        request = request with
        {
            Messages =
            [
                .. request.Messages,
                NeutralMessage.FromAssistant(NeutralToolCallContent.Create("call_1", "get_secret_word", "{}")),
                NeutralMessage.FromTool(NeutralToolCallResponseContent.Create("call_1", "flamingo")),
            ]
        };
        List<ChatSegment> step2Segments = await DrainAsync(service, request);

        Assert.Equal("http-fallback", string.Concat(step2Segments.OfType<TextChatSegment>().Select(x => x.Text)));
        RequestTraceExceptionWriteModel exception = Assert.Single(queue.Items.OfType<RequestTraceExceptionWriteModel>());
        Assert.Equal(nameof(CustomChatServiceException), exception.ErrorType);
        Assert.Contains("previous_response_not_found", exception.ErrorMessage);
        Assert.Equal(ResponseWebSocketTraceRecorder.WebSocketMethod, exception.Method);
        Assert.Null(exception.StatusCode);
    }

    [Fact]
    public async Task WebSocket_TraceDoesNotBufferStreamingSegments()
    {
        // Arrange: the second incoming frame is gated. If tracing buffered the response before yielding,
        // the first text segment would not be available until the gate is released.
        CapturingRequestTraceQueue queue = new();
        ResponseWebSocketTraceRecorder recorder = CreateTraceRecorder(queue);
        GatedWebSocketTransport transport = new(
            [
                """{"type":"response.output_text.delta","delta":"first"}""",
                """{"type":"response.completed","response":{"id":"resp_gated","status":"completed","usage":{"input_tokens":1,"output_tokens":1}}}""",
            ],
            gateBeforeIndex: 1);
        ResponseWebSocketSession session = new(() => transport);
        ResponseApiService service = new(new ThrowingHttpClientFactory(), NullLogger<ResponseApiService>.Instance, recorder);
        ChatRequest request = CreateBaseChatRequest(session);

        // Act
        await using IAsyncEnumerator<ChatSegment> enumerator = service.ChatStreamed(request, CancellationToken.None).GetAsyncEnumerator();
        Task<bool> firstMove = enumerator.MoveNextAsync().AsTask();
        Task completed = await Task.WhenAny(firstMove, Task.Delay(TimeSpan.FromSeconds(2)));

        // Assert: first delta is yielded while the terminal frame is still blocked
        Assert.Same(firstMove, completed);
        Assert.True(await firstMove);
        Assert.Equal("first", Assert.IsType<TextChatSegment>(enumerator.Current).Text);
        Assert.False(transport.GateReleased);

        transport.ReleaseGate();
        while (await enumerator.MoveNextAsync())
        {
        }

        Assert.Single(queue.Items.OfType<RequestTraceRequestHeaderWriteModel>());
        Assert.Contains("resp_gated", Assert.Single(queue.Items.OfType<RequestTraceResponseBodyWriteModel>()).ResponseBody);
    }

    [Fact]
    public async Task WebSocket_TraceQueueFailureDoesNotBreakStreaming()
    {
        // Arrange: header enqueue succeeds, later trace enqueue calls throw; streaming must still work.
        FailingRequestTraceQueue queue = new();
        ResponseWebSocketTraceRecorder recorder = CreateTraceRecorder(queue, new RequestTraceConfig { Enabled = true });
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step2TextEvents("still-streamed"));
        ResponseWebSocketSession session = new(() => transport);
        ResponseApiService service = new(new ThrowingHttpClientFactory(), NullLogger<ResponseApiService>.Instance, recorder);

        // Act
        List<ChatSegment> segments = await DrainAsync(service, CreateBaseChatRequest(session));

        // Assert
        Assert.Equal("still-streamed", string.Concat(segments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.Single(queue.Items.OfType<RequestTraceRequestHeaderWriteModel>());
    }

    [Fact]
    public async Task WebSocket_DisabledTraceRecordsNothing()
    {
        CapturingRequestTraceQueue queue = new();
        ResponseWebSocketTraceRecorder recorder = CreateTraceRecorder(queue, new RequestTraceConfig { Enabled = false });
        FakeWebSocketTransport transport = new();
        transport.ScriptedResponses.Enqueue(Step2TextEvents("no-trace"));
        ResponseWebSocketSession session = new(() => transport);
        ResponseApiService service = new(new ThrowingHttpClientFactory(), NullLogger<ResponseApiService>.Instance, recorder);

        List<ChatSegment> segments = await DrainAsync(service, CreateBaseChatRequest(session));

        Assert.Equal("no-trace", string.Concat(segments.OfType<TextChatSegment>().Select(x => x.Text)));
        Assert.Empty(queue.Items);
    }

    private sealed class StaticRequestTraceConfigProvider(RequestTraceConfig config) : IRequestTraceConfigProvider
    {
        public DateTime LastRefreshAtUtc => DateTime.UtcNow;

        public RequestTraceConfig GetInboundConfig() => config;

        public RequestTraceConfig GetOutboundConfig() => config;

        public Task RefreshAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ForceRefreshAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private class CapturingRequestTraceQueue : IRequestTraceQueue
    {
        public List<RequestTraceWriteModel> Items { get; } = [];

        public long DroppedCount => 0;

        public long QueuedCount => Items.Count;

        public long QueueHighWatermark => Items.Count;

        public virtual bool TryEnqueueRequestHeader(RequestTraceRequestHeaderWriteModel item) => Add(item);

        public virtual bool TryEnqueueRequestBody(RequestTraceRequestBodyWriteModel item) => Add(item);

        public virtual bool TryEnqueueResponseHeader(RequestTraceResponseHeaderWriteModel item) => Add(item);

        public virtual bool TryEnqueueResponseBody(RequestTraceResponseBodyWriteModel item) => Add(item);

        public virtual bool TryEnqueueException(RequestTraceExceptionWriteModel item) => Add(item);

        public virtual bool TryEnqueueDelete(RequestTraceDeleteWriteModel item) => Add(item);

        public async IAsyncEnumerable<RequestTraceWriteModel> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }

        protected bool Add(RequestTraceWriteModel item)
        {
            Items.Add(item);
            return true;
        }
    }

    private sealed class FailingRequestTraceQueue : CapturingRequestTraceQueue
    {
        public override bool TryEnqueueRequestBody(RequestTraceRequestBodyWriteModel item) => throw new InvalidOperationException("trace queue failed");
        public override bool TryEnqueueResponseHeader(RequestTraceResponseHeaderWriteModel item) => throw new InvalidOperationException("trace queue failed");
        public override bool TryEnqueueResponseBody(RequestTraceResponseBodyWriteModel item) => throw new InvalidOperationException("trace queue failed");
        public override bool TryEnqueueException(RequestTraceExceptionWriteModel item) => throw new InvalidOperationException("trace queue failed");
        public override bool TryEnqueueDelete(RequestTraceDeleteWriteModel item) => throw new InvalidOperationException("trace queue failed");
    }

    private sealed class GatedWebSocketTransport(string[] scriptedResponses, int gateBeforeIndex) : IResponseWebSocketTransport
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _index = -1;

        public bool IsOpen { get; private set; }

        public bool GateReleased { get; private set; }

        public Task ConnectAsync(Uri uri, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
        {
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task SendTextAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            _index++;
            if (_index == gateBeforeIndex)
            {
                await _gate.Task.WaitAsync(cancellationToken);
            }

            return _index < scriptedResponses.Length ? scriptedResponses[_index] : null;
        }

        public void ReleaseGate()
        {
            GateReleased = true;
            _gate.TrySetResult();
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("HTTP should not be called when WebSocket succeeds.");
    }
}
