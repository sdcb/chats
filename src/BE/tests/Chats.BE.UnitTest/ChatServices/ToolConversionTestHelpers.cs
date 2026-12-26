using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Chats.BE.Controllers.Chats.Chats;
using Chats.BE.Services.Models;
using Chats.BE.Services.Models.ChatServices;
using Chats.BE.Services.Models.ChatServices.Anthropic;
using Chats.BE.Services.Models.ChatServices.GoogleAI;
using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.ChatServices.OpenAI.Special;
using Chats.BE.Services.Models.Dtos;
using Chats.BE.Services.Models.Neutral;
using Chats.DB;
using Chats.DB.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace Chats.BE.UnitTest.ChatServices;

internal static class ToolConversionTestHelpers
{
    public const string TinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public const string OpenAITwoToolsJson = """
        [
          {"type":"function","function":{"name":"tool_a","description":"tool a","parameters":{"type":"object","properties":{"value":{"type":"string"}},"required":["value"]}}},
          {"type":"function","function":{"name":"tool_b","description":"tool b","parameters":{"type":"object","properties":{"value":{"type":"string"}}}}}
        ]
        """;

    public sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    public sealed class TestableChatCompletionService(IHttpClientFactory httpClientFactory) : ChatCompletionService(httpClientFactory)
    {
        public JsonObject BuildBody(ChatRequest request) => BuildRequestBody(request, stream: false);
    }

    public sealed class TestChatService : ChatService
    {
        public override IAsyncEnumerable<ChatSegment> ChatStreamed(ChatRequest request, CancellationToken cancellationToken)
            => EmptySegments();

        public Task<IList<NeutralMessage>> FilterAsync(bool supportsVisionLink, bool allowVision, IList<NeutralMessage> messages, CancellationToken cancellationToken)
            => RewriteVisionMessages(supportsVisionLink, allowVision, messages, null!, cancellationToken);

        private static async IAsyncEnumerable<ChatSegment> EmptySegments()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    public static Model CreateModel(
        DBApiType apiType,
        DBModelProvider provider,
        bool allowVision = true,
        string deploymentName = "test-model")
    {
        DateTime now = DateTime.UtcNow;
        ModelKeySnapshot modelKeySnapshot = new()
        {
            Id = 11,
            ModelKeyId = 1,
            Name = "TestKey",
            Secret = "test-api-key",
            Host = "https://example.test/v1",
            ModelProviderId = (short)provider,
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
            Id = 21,
            ModelId = 1,
            Name = "Test Model",
            DeploymentName = deploymentName,
            ModelKeyId = modelKey.Id,
            ModelKeySnapshotId = modelKeySnapshot.Id,
            ModelKeySnapshot = modelKeySnapshot,
            AllowVision = allowVision,
            AllowToolCall = true,
            AllowStreaming = true,
            AllowSearch = false,
            AllowCodeExecution = false,
            MaxResponseTokens = 1024,
            ApiTypeId = (byte)apiType,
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
        return model;
    }

    public static Model GeminiModel(string deploymentName = "gemini-3.1-flash-lite")
        => CreateModel(DBApiType.OpenAIChatCompletion, DBModelProvider.GoogleAI, deploymentName: deploymentName);

    public static Model OpenAIChatModel(bool allowVision = true)
        => CreateModel(DBApiType.OpenAIChatCompletion, DBModelProvider.OpenAI, allowVision, "gpt-test");

    public static Model OpenAIResponsesModel(bool allowVision = true)
        => CreateModel(DBApiType.OpenAIResponse, DBModelProvider.OpenAI, allowVision, "gpt-test");

    public static Model AnthropicModel()
        => CreateModel(DBApiType.AnthropicMessages, DBModelProvider.Anthropic, deploymentName: "claude-test");

    public static ChatRequest CreateOpenAIRequest(string json, Model model)
    {
        JsonObject obj = JsonNode.Parse(json)!.AsObject();
        obj["model"] ??= model.CurrentSnapshot.DeploymentName;
        CcoWrapper cco = new(obj);
        return ChatRequest.FromOpenAI("test-user", model, false, cco.Messages, cco);
    }

    public static ChatRequest CreateAnthropicRequest(string json, Model model)
    {
        JsonObject obj = JsonNode.Parse(json)!.AsObject();
        obj["model"] ??= model.CurrentSnapshot.DeploymentName;
        obj["max_tokens"] ??= 64;
        AnthropicRequestWrapper wrapper = new(obj);
        return wrapper.ToChatRequest("test-user", model);
    }

    public static JsonObject BuildChatCompletionBody(ChatRequest request)
        => new TestableChatCompletionService(new DummyHttpClientFactory()).BuildBody(request);

    public static JsonObject BuildResponsesBody(ChatRequest request)
    {
        ResponseApiService service = new(new DummyHttpClientFactory(), NullLogger<ResponseApiService>.Instance);
        return InvokeJson(service, "BuildRequestBody", request, false, false);
    }

    public static JsonObject BuildAnthropicBody(ChatRequest request)
    {
        AnthropicChatService service = new(new DummyHttpClientFactory());
        return InvokeJson(service, "BuildRequestBody", request);
    }

    public static JsonObject BuildGeminiBody(ChatRequest request)
    {
        GoogleAI2ChatService service = new(new DummyHttpClientFactory());
        return InvokeJson(service, "BuildNativeRequestBody", request, false);
    }

    public static JsonObject BuildBodyForTarget(string target, ChatRequest request) => target switch
    {
        "openai-chat" => BuildChatCompletionBody(request),
        "responses" => BuildResponsesBody(request),
        "anthropic" => BuildAnthropicBody(request),
        "gemini" => BuildGeminiBody(request),
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
    };

    public static JsonObject InvokeJson(object target, string methodName, params object?[] args)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? typeof(ChatCompletionService).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new InvalidOperationException($"Method {methodName} not found on {target.GetType().Name}.");
        try
        {
            return (JsonObject)method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    public static CustomChatServiceException AssertBadParameter(Action action, params string[] expectedMessageParts)
    {
        CustomChatServiceException ex = Assert.Throws<CustomChatServiceException>(action);
        Assert.Equal(DBFinishReason.BadParameter, ex.ErrorCode);
        foreach (string part in expectedMessageParts)
        {
            Assert.True(ex.Message.Contains(part, StringComparison.OrdinalIgnoreCase),
                $"Expected BadParameter message to contain '{part}', actual: {ex.Message}");
        }
        return ex;
    }

    public static async Task<CustomChatServiceException> AssertBadParameterAsync(Func<Task> action, params string[] expectedMessageParts)
    {
        CustomChatServiceException ex = await Assert.ThrowsAsync<CustomChatServiceException>(action);
        Assert.Equal(DBFinishReason.BadParameter, ex.ErrorCode);
        foreach (string part in expectedMessageParts)
        {
            Assert.True(ex.Message.Contains(part, StringComparison.OrdinalIgnoreCase),
                $"Expected BadParameter message to contain '{part}', actual: {ex.Message}");
        }
        return ex;
    }
}
