using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.Neutral;
using Chats.BE.Services.Models.Neutral.Conversions;
using System.Text.Json.Nodes;
using Chats.BE.Controllers.Chats.Chats;
using Chats.BE.Controllers.Users.Usages.Dtos;
using Chats.DB;
using Chats.DB.Enums;

namespace Chats.BE.Services.Models;

public class AnthropicRequestWrapper(JsonObject json)
{
    public bool Streamed => (bool?)json["stream"] ?? false;

    public string? Model => (string?)json["model"];

    public int? MaxTokens => (int?)json["max_tokens"];

    public float? Temperature => (float?)json["temperature"];

    public float? TopP => (float?)json["top_p"];

    public int? TopK => (int?)json["top_k"];

    public JsonNode? MessagesNode => json["messages"];

    public JsonNode? SystemNode => json["system"];

    public JsonNode? Tools => json["tools"];

    public JsonNode? Thinking => json["thinking"];

    public bool SeemsValid()
    {
        return Model != null && MaxTokens != null && MessagesNode != null;
    }

    public ChatRequest ToChatRequest(string userId, Model model)
    {
        // Parse thinking config
        int? thinkingBudget = null;
        if (Thinking != null)
        {
            string? thinkingType = (string?)Thinking["type"];
            if (thinkingType == "enabled")
            {
                thinkingBudget = (int?)Thinking["budget_tokens"];
            }
        }

        // Parse system message with cache control support
        NeutralSystemMessage? systemMessage = AnthropicConversions.ParseAnthropicSystem(SystemNode);

        ChatConfig config = new()
        {
            Model = model,
            ModelId = model.Id,
            // Don't set SystemPrompt here - use the System property instead for cache control support
            SystemPrompt = null,
            Temperature = Temperature,
            MaxOutputTokens = MaxTokens,
            ThinkingBudget = thinkingBudget,
            WebSearchEnabled = false,
        };

        // Parse messages using neutral conversions
        IList<NeutralMessage> messages = AnthropicConversions.ParseAnthropicMessages(MessagesNode);
        List<ChatTool> tools = ParseTools();
        (NeutralToolChoice? toolChoice, bool? allowParallelToolCalls) = ParseToolChoice();

        ChatRequest request = new()
        {
            ChatConfig = config,
            EndUserId = userId,
            Streamed = Streamed,
            Messages = messages,
            System = systemMessage,
            Tools = tools,
            ToolChoice = toolChoice,
            AllowParallelToolCalls = allowParallelToolCalls,
            TopP = TopP,
            Source = UsageSource.Api,
        };
        ChatRequest.ValidateToolChoice(toolChoice, tools);
        return request;
    }

    private (NeutralToolChoice? ToolChoice, bool? AllowParallelToolCalls) ParseToolChoice()
    {
        JsonNode? node = json["tool_choice"];
        if (node == null)
        {
            return (null, null);
        }

        if (node is not JsonObject obj)
        {
            throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice must be an object.");
        }

        bool? allowParallel = null;
        if (obj["disable_parallel_tool_use"] is JsonValue parallelValue && parallelValue.TryGetValue(out bool disableParallel))
        {
            allowParallel = !disableParallel;
        }

        string? type = (string?)obj["type"];
        NeutralToolChoice? choice = type switch
        {
            "auto" => NeutralToolChoice.Auto(),
            "none" => NeutralToolChoice.None(),
            "any" => NeutralToolChoice.Required(),
            "tool" => string.IsNullOrWhiteSpace((string?)obj["name"])
                ? throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice tool is missing a tool name.")
                : NeutralToolChoice.Specific((string)obj["name"]!),
            _ => throw new CustomChatServiceException(
                DBFinishReason.BadParameter,
                $"Unsupported tool_choice type '{type ?? "<null>"}'."),
        };

        return (choice, allowParallel);
    }

    private List<ChatTool> ParseTools()
    {
        List<ChatTool> tools = [];

        if (Tools == null) return tools;

        foreach (JsonNode? toolNode in Tools.AsArray())
        {
            if (toolNode == null) continue;

            string? name = (string?)toolNode["name"];
            string? type = (string?)toolNode["type"];
            string? description = (string?)toolNode["description"];
            JsonNode? inputSchema = toolNode["input_schema"];
            bool? strict = (bool?)toolNode["strict"];
            List<string>? allowedCallers = null;
            if (toolNode["allowed_callers"] is JsonArray allowedCallersArray)
            {
                allowedCallers = [.. allowedCallersArray
                    .Select(item => (string?)item)
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Select(item => item!)];
            }

            if (string.IsNullOrEmpty(name)) continue;

            if (string.IsNullOrEmpty(type) || type.Equals("function", StringComparison.OrdinalIgnoreCase))
            {
                tools.Add(FunctionTool.Create(
                    name,
                    description,
                    inputSchema?.ToJsonString(),
                    strict,
                    allowedCallers
                ));
            }
            else
            {
                tools.Add(new AnthropicBuiltInTool
                {
                    Name = name,
                    Type = type,
                    Definition = (JsonObject)toolNode.DeepClone(),
                });
            }
        }

        return tools;
    }

    public string Serialize()
    {
        return json.ToJsonString(JSON.JsonSerializerOptions);
    }
}
