using Chats.BE.Controllers.Users.Usages.Dtos;
using Chats.BE.Services.Models;
using Chats.BE.Services.Models.ChatServices;
using Chats.BE.Services.Models.ChatServices.OpenAI.Special;
using Chats.BE.Services.Models.Dtos;
using Chats.BE.Services.Models.Neutral;
using Chats.DB;
using Chats.DB.Enums;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Chats.BE.UnitTest.ChatServices.ImageGeneration;

public class ImageGenerationServiceTests
{
    private sealed class CapturingHttpClientFactory(
        string responseBody,
        string contentType,
        HttpStatusCode statusCode = HttpStatusCode.OK,
        Action<HttpRequestMessage, string?, string?>? onRequest = null) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            return new HttpClient(new CapturingHandler(responseBody, contentType, statusCode, onRequest));
        }

        private sealed class CapturingHandler(
            string responseBody,
            string contentType,
            HttpStatusCode statusCode,
            Action<HttpRequestMessage, string?, string?>? onRequest) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string? body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                string? authorization = request.Headers.Authorization?.ToString();
                onRequest?.Invoke(request, body, authorization);

                return new HttpResponseMessage(statusCode)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, contentType)
                };
            }
        }
    }

    private static ChatRequest CreateImageRequest(int? n = 1)
    {
        DateTime now = DateTime.UtcNow;

        ModelKeySnapshot modelKeySnapshot = new()
        {
            Id = 1,
            ModelKeyId = 1,
            ModelProviderId = (short)DBModelProvider.OpenAI,
            Name = "TestKey",
            Host = "https://api.example.com/v1",
            Secret = "test-api-key",
            CreatedAt = now,
        };

        ModelKey modelKey = new()
        {
            Id = 1,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentSnapshotId = modelKeySnapshot.Id,
            CurrentSnapshot = modelKeySnapshot,
        };
        modelKeySnapshot.ModelKey = modelKey;

        ModelSnapshot modelSnapshot = new()
        {
            Id = 11,
            ModelId = 1,
            Name = "Test Image Model",
            DeploymentName = "gpt-image-2.6-flare",
            ModelKeyId = modelKey.Id,
            ModelKeySnapshotId = modelKeySnapshot.Id,
            ModelKeySnapshot = modelKeySnapshot,
            AllowVision = true,
            AllowStreaming = true,
            ApiTypeId = (byte)DBApiType.OpenAIImageGeneration,
            MinTemperature = 0,
            MaxTemperature = 2,
            ContextWindow = 0,
            MaxResponseTokens = 10,
            CreatedAt = now,
        };

        Model model = new()
        {
            Id = 1,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentSnapshotId = modelSnapshot.Id,
            CurrentSnapshot = modelSnapshot,
            Enabled = true,
        };
        modelSnapshot.Model = model;

        ChatConfig chatConfig = new()
        {
            Id = 1,
            ModelId = model.Id,
            Model = model,
            MaxOutputTokens = n,
            ImageSize = "1024x1024",
            Effort = "low",
            Format = "png",
        };

        return new ChatRequest
        {
            Messages = [NeutralMessage.FromUserText("Draw a cat")],
            ChatConfig = chatConfig,
            Source = UsageSource.Api,
            Streamed = true,
        };
    }

    private static async Task<List<ChatSegment>> DrainAsync(ImageGenerationService service, ChatRequest request)
    {
        List<ChatSegment> segments = [];
        await foreach (ChatSegment segment in service.ChatStreamed(request, CancellationToken.None))
        {
            segments.Add(segment);
        }
        return segments;
    }

    [Fact]
    public async Task ChatStreamed_StandardOpenAIStreamEvents_ShouldEmitPreviewFinalUsageAndFinishReason()
    {
        // Regression coverage for the standard OpenAI image stream format (e.g. gpt-image-2 on Azure).
        const string sse =
            "data: {\"type\":\"image_generation.partial_image\",\"b64_json\":\"cHJldmlldw==\",\"output_format\":\"png\",\"partial_image_index\":0}\n\n" +
            "data: {\"type\":\"image_generation.completed\",\"b64_json\":\"ZmluYWw=\",\"output_format\":\"png\",\"usage\":{\"input_tokens\":10,\"output_tokens\":20,\"total_tokens\":30}}\n\n" +
            "data: [DONE]\n\n";

        Uri? requestUri = null;
        string? requestBody = null;
        string? authorization = null;
        CapturingHttpClientFactory factory = new(sse, "text/event-stream", onRequest: (request, body, auth) =>
        {
            requestUri = request.RequestUri;
            requestBody = body;
            authorization = auth;
        });
        ImageGenerationService service = new(factory);

        List<ChatSegment> segments = await DrainAsync(service, CreateImageRequest(n: 1));

        Base64PreviewImage preview = Assert.Single(segments.OfType<Base64PreviewImage>());
        Assert.Equal("cHJldmlldw==", preview.Base64);
        Assert.Equal("image/png", preview.ContentType);

        Base64Image finalImage = Assert.Single(segments.OfType<Base64Image>(), x => x is not Base64PreviewImage);
        Assert.Equal("ZmluYWw=", finalImage.Base64);
        Assert.Equal("image/png", finalImage.ContentType);

        UsageChatSegment usage = Assert.Single(segments.OfType<UsageChatSegment>());
        Assert.Equal(10, usage.Usage.InputTokens);
        Assert.Equal(20, usage.Usage.OutputTokens);

        FinishReasonChatSegment finish = Assert.Single(segments.OfType<FinishReasonChatSegment>());
        Assert.Equal(DBFinishReason.Success, finish.FinishReason);

        Assert.Equal("https://api.example.com/v1/images/generations", requestUri?.ToString());
        Assert.Equal("Bearer test-api-key", authorization);
        Assert.NotNull(requestBody);
        using JsonDocument doc = JsonDocument.Parse(requestBody!);
        Assert.Equal("gpt-image-2.6-flare", doc.RootElement.GetProperty("model").GetString());
        Assert.True(doc.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(3, doc.RootElement.GetProperty("partial_images").GetInt32());
        Assert.Equal("1024x1024", doc.RootElement.GetProperty("size").GetString());
        Assert.Equal("low", doc.RootElement.GetProperty("quality").GetString());
        Assert.Equal("png", doc.RootElement.GetProperty("output_format").GetString());
    }

    [Fact]
    public async Task ChatStreamed_GatewayObjectStyleEvents_ShouldEmitFinalImageUsageAndFinishReason()
    {
        // Compatible gateway format where progress chunks use "object" instead of "type",
        // and the final image arrives in a single image.generation.result event.
        const string pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lk3Q6wAAAABJRU5ErkJggg==";
        const string sse =
            "data: {\"object\":\"image.generation.chunk\",\"created\":1798167500,\"model\":\"gpt-image-2.6-flare\",\"index\":1,\"total\":1,\"progress_text\":\"\",\"upstream_event_type\":\"\",\"data\":[]}\n\n" +
            "data: {\"object\":\"image.generation.chunk\",\"created\":1798167500,\"model\":\"gpt-image-2.6-flare\",\"index\":1,\"total\":1,\"progress_text\":\"\",\"upstream_event_type\":\"conversation.delta\",\"data\":[]}\n\n" +
            "data: {\"object\":\"image.generation.result\",\"created\":1798167500,\"model\":\"gpt-image-2.6-flare\",\"index\":1,\"total\":1,\"data\":[{\"b64_json\":\"" + pngBase64 + "\",\"revised_prompt\":\"A cat\"}],\"usage\":{\"prompt_tokens\":8,\"completion_tokens\":1056,\"total_tokens\":1064,\"input_tokens\":8,\"output_tokens\":1056,\"input_tokens_details\":{\"text_tokens\":8,\"image_tokens\":0},\"output_tokens_details\":{\"image_tokens\":1056}}}\n\n" +
            "data: [DONE]\n\n";

        CapturingHttpClientFactory factory = new(sse, "text/event-stream");
        ImageGenerationService service = new(factory);

        List<ChatSegment> segments = await DrainAsync(service, CreateImageRequest(n: 1));

        Base64Image image = Assert.Single(segments.OfType<Base64Image>());
        Assert.Equal(pngBase64, image.Base64);
        Assert.Equal("image/png", image.ContentType);

        UsageChatSegment usage = Assert.Single(segments.OfType<UsageChatSegment>());
        Assert.Equal(8, usage.Usage.InputTokens);
        Assert.Equal(1056, usage.Usage.OutputTokens);
        Assert.Equal(0, usage.Usage.ReasoningTokens);
        Assert.Equal(0, usage.Usage.CacheTokens);

        FinishReasonChatSegment finish = Assert.Single(segments.OfType<FinishReasonChatSegment>());
        Assert.Equal(DBFinishReason.Success, finish.FinishReason);
        Assert.Equal(3, segments.Count);
    }

    [Fact]
    public async Task ChatStreamed_GatewayResultWithoutUsage_ShouldDetectContentTypesAndStillFinish()
    {
        const string sse =
            "data: {\"object\":\"image.generation.result\",\"data\":[{\"b64_json\":\"/9j/4AAQSkZJRgABAQ==\"},{\"b64_json\":\"iVBORw0KGgoAAAANSUhEUg==\"}]}\n\n" +
            "data: [DONE]\n\n";

        CapturingHttpClientFactory factory = new(sse, "text/event-stream");
        ImageGenerationService service = new(factory);

        List<ChatSegment> segments = await DrainAsync(service, CreateImageRequest(n: 1));

        Base64Image[] images = segments.OfType<Base64Image>().ToArray();
        Assert.Equal(2, images.Length);
        Assert.Equal("/9j/4AAQSkZJRgABAQ==", images[0].Base64);
        Assert.Equal("image/jpeg", images[0].ContentType);
        Assert.Equal("iVBORw0KGgoAAAANSUhEUg==", images[1].Base64);
        Assert.Equal("image/png", images[1].ContentType);

        Assert.Empty(segments.OfType<UsageChatSegment>());
        FinishReasonChatSegment finish = Assert.Single(segments.OfType<FinishReasonChatSegment>());
        Assert.Equal(DBFinishReason.Success, finish.FinishReason);
    }

    [Fact]
    public async Task ChatStreamed_MultipleImages_ShouldUseNonStreamingJsonResponse()
    {
        const string json =
            "{\"created\":1798167000,\"data\":[{\"b64_json\":\"aW1nMQ==\"},{\"b64_json\":\"aW1nMg==\"}],\"usage\":{\"input_tokens\":14,\"output_tokens\":2112}}";

        string? requestBody = null;
        CapturingHttpClientFactory factory = new(json, "application/json", onRequest: (_, body, _) =>
        {
            requestBody = body;
        });
        ImageGenerationService service = new(factory);

        List<ChatSegment> segments = await DrainAsync(service, CreateImageRequest(n: 2));

        Base64Image[] images = segments.OfType<Base64Image>().ToArray();
        Assert.Equal(2, images.Length);
        Assert.Equal("aW1nMQ==", images[0].Base64);
        Assert.Equal("aW1nMg==", images[1].Base64);
        Assert.All(images, x => Assert.Equal("image/png", x.ContentType));

        UsageChatSegment usage = Assert.Single(segments.OfType<UsageChatSegment>());
        Assert.Equal(14, usage.Usage.InputTokens);
        Assert.Equal(2112, usage.Usage.OutputTokens);

        FinishReasonChatSegment finish = Assert.Single(segments.OfType<FinishReasonChatSegment>());
        Assert.Equal(DBFinishReason.Success, finish.FinishReason);

        Assert.NotNull(requestBody);
        using JsonDocument doc = JsonDocument.Parse(requestBody!);
        Assert.Equal(2, doc.RootElement.GetProperty("n").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("stream", out _));
    }
}
