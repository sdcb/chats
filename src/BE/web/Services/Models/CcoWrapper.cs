using Chats.BE.Controllers.Chats.Chats;
using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.Neutral;
using Chats.DB.Enums;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Chats.BE.Services.Models;

public class CcoWrapper(JsonObject json)
{
    public bool Streamed
    {
        get => (bool?)json["stream"] ?? false;
        set => SetOrRemove("stream", value);
    }

    public string Model
    {
        get => (string)json["model"]!;
        set => SetOrRemove("model", value);
    }

    public JsonArray? MessagesJson => json["messages"]?.AsArray();

    public IList<NeutralMessage> Messages
    {
        get => NeutralConversions.ParseOpenAIMessages(MessagesJson);
    }

    public CcoCacheControl? CacheControl
    {
        get => CcoCacheControl.Parse(json["cache"]);
        set
        {
            if (value is null)
            {
                json.Remove("cache");
            }
            else
            {
                SetOrRemove("cache", value.ToJSON());
            }
        }
    }

    public bool SeemsValid()
    {
        return Model != null && MessagesJson != null;
    }

    public string? SystemPrompt => NeutralConversions.ExtractSystemPrompt(MessagesJson);

    public float? Temperature => (float?)json["temperature"];

    public int? MaxOutputTokens => (int?)json["max_tokens"] ?? (int?)json["max_completion_tokens"];

    public string? ReasoningEffort => (string?)json["reasoning_effort"];

    public bool? AllowParallelToolCalls => (bool?)json["parallel_tool_calls"];

    public NeutralToolChoice? ToolChoice => ParseToolChoice(json["tool_choice"]);

    private static NeutralToolChoice? ParseToolChoice(JsonNode? node)
    {
        if (node == null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue(out string? modeText))
        {
            return modeText switch
            {
                "auto" => NeutralToolChoice.Auto(),
                "none" => NeutralToolChoice.None(),
                "required" or "any" => NeutralToolChoice.Required(),
                _ => throw new CustomChatServiceException(
                    DBFinishReason.BadParameter,
                    $"Unsupported tool_choice '{modeText}'."),
            };
        }

        if (node is not JsonObject obj)
        {
            throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice must be a string or object.");
        }

        string? type = (string?)obj["type"];
        switch (type)
        {
            case "function":
            {
                string? name = (string?)obj["function"]?["name"] ?? (string?)obj["name"];
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice function is missing a tool name.");
                }
                return NeutralToolChoice.Specific(name);
            }
            case "tool":
            {
                string? name = (string?)obj["name"];
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice tool is missing a tool name.");
                }
                return NeutralToolChoice.Specific(name);
            }
            case "allowed_tools":
            {
                JsonNode? allowedNode = obj["allowed_tools"];
                if (allowedNode is not JsonObject allowedObj)
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice.allowed_tools must be an object.");
                }

                string mode = (string?)allowedObj["mode"] ?? "auto";
                NeutralToolChoiceMode choiceMode = mode switch
                {
                    "auto" => NeutralToolChoiceMode.Auto,
                    "none" => NeutralToolChoiceMode.None,
                    "required" or "any" => NeutralToolChoiceMode.Required,
                    _ => throw new CustomChatServiceException(
                        DBFinishReason.BadParameter,
                        $"Unsupported allowed_tools mode '{mode}'."),
                };

                List<string> allowedNames = [];
                if (allowedObj["tools"] is JsonArray toolsArray)
                {
                    foreach (JsonNode? toolNode in toolsArray)
                    {
                        string? name = toolNode switch
                        {
                            JsonValue toolValue when toolValue.TryGetValue(out string? stringName) => stringName,
                            JsonObject toolObj => (string?)toolObj["function"]?["name"] ?? (string?)toolObj["name"],
                            _ => null,
                        };
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            allowedNames.Add(name);
                        }
                    }
                }

                if (allowedNames.Count == 0)
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "tool_choice.allowed_tools must contain at least one tool name.");
                }

                return new NeutralToolChoice
                {
                    Mode = choiceMode,
                    AllowedToolNames = allowedNames,
                };
            }
            case "auto":
                return NeutralToolChoice.Auto();
            case "none":
                return NeutralToolChoice.None();
            case "required":
            case "any":
                return NeutralToolChoice.Required();
            default:
                throw new CustomChatServiceException(
                    DBFinishReason.BadParameter,
                    $"Unsupported tool_choice type '{type ?? "<null>"}'.");
        }
    }

    public ChatResponseFormat? ResponseFormat
    {
        get
        {
            JsonNode? rf = json["response_format"];
            if (rf == null) return null;

            string? type = (string?)rf["type"];
            if (type == null || type == "text") return ChatResponseFormat.Text;
            if (type == "json_object") return ChatResponseFormat.JsonObject;
            if (type == "json_schema")
            {
                JsonNode? schemaNode = rf["json_schema"];
                if (schemaNode == null) return null;
                string? name = (string?)schemaNode["name"];
                JsonNode? schema = schemaNode["schema"];
                bool? strict = (bool?)schemaNode["strict"];
                if (name == null || schema == null) return null;
                return ChatResponseFormat.CreateJsonSchema(name, schema.AsObject(), strict);
            }
            return null;
        }
    }

    public IList<ChatTool> Tools
    {
        get
        {
            List<ChatTool> tools = [];
            JsonArray? toolsArray = json["tools"]?.AsArray();
            if (toolsArray == null) return tools;

            foreach (JsonNode? toolNode in toolsArray)
            {
                if (toolNode == null) continue;
                string? type = (string?)toolNode["type"];
                if (type != "function") continue;

                JsonNode? function = toolNode["function"];
                if (function == null) continue;

                string? name = (string?)function["name"];
                if (string.IsNullOrEmpty(name)) continue;

                string? description = (string?)function["description"];
                JsonNode? parameters = function["parameters"];
                bool? strict = (bool?)function["strict"];

                tools.Add(FunctionTool.Create(
                    name,
                    description,
                    parameters?.ToJsonString(),
                    strict
                ));
            }
            return tools;
        }
    }

    public float? TopP => (float?)json["top_p"];

    public long? Seed => (long?)json["seed"];

    public bool? EnableSearch => (bool?)json["enable_search"] ?? (HasHostedWebSearchTool() ? true : null);

    public string? ImageSize => (string?)json["image_size"];

    public bool? EnableCodeExecution => (bool?)json["enable_code_execution"];

    private void SetOrRemove(string key, JsonNode? value)
    {
        if (value is null)
        {
            json.Remove(key);
        }
        else
        {
            json[key] = value;
        }
    }

    private bool HasHostedWebSearchTool()
    {
        JsonArray? toolsArray = json["tools"]?.AsArray();
        if (toolsArray == null) return false;

        foreach (JsonNode? toolNode in toolsArray)
        {
            if (toolNode == null) continue;
            string? type = (string?)toolNode["type"];
            if (type == "web_search")
            {
                return true;
            }
        }
        return false;
    }

    public string Serialize()
    {
        return json.ToJsonString(JSON.JsonSerializerOptions);
    }

    /// <summary>
    /// Returns this wrapper - previously used for SDK-specific conversion but now just returns itself
    /// </summary>
    public CcoWrapper ToCleanCco() => this;
}

public record CcoCacheControl
{
    public required bool CreateOnly { get; init; }
    public required int Ttl { get; init; }   // 0 表示用默认 TTL

    public DateTime ExpiresAt
    {
        get
        {
            if (Ttl == 0) return DateTime.UtcNow.AddDays(30); // 默认 TTL: 30 天
            return DateTime.UtcNow.AddSeconds(Ttl);
        }
    }

    public static CcoCacheControl StaticCached { get; } = new CcoCacheControl
    {
        CreateOnly = false,
        Ttl = 0
    };

    public static CcoCacheControl? Parse(JsonNode? node)
    {
        // 1) null (或 JSON null) → 无配置
        if (node is null || node.GetValue<object?>() is null)
            return null;

        // 2) boolean
        if (node is JsonValue jvBool && jvBool.TryGetValue(out bool b))
        {
            return b
                 ? new CcoCacheControl { CreateOnly = false, Ttl = 0 }   // true
                 : null;                                                // false = 不使用缓存
        }

        // 3) string
        if (node is JsonValue jvStr && jvStr.TryGetValue(out string? raw))
        {
            raw = raw.Trim();

            // "createOnly"
            if (raw.Equals("createOnly", StringComparison.OrdinalIgnoreCase))
            {
                return new CcoCacheControl { CreateOnly = true, Ttl = 0 };
            }

            // "createOnly:3600"
            const string prefix = "createOnly:";
            if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string ttlPart = raw[prefix.Length..];

                if (!int.TryParse(ttlPart, NumberStyles.None, CultureInfo.InvariantCulture, out int ttl) || ttl <= 0)
                {
                    throw new FormatException($"Invalid TTL value in '{raw}'.");
                }

                return new CcoCacheControl { CreateOnly = true, Ttl = ttl };
            }

            throw new FormatException($"Unrecognized cache control string '{raw}'.");
        }

        // 4) 其它 JSON 形态一律视为非法
        throw new FormatException("Cache control must be null, boolean, or string.");
    }

    public JsonNode ToJSON()
    {
        if (CreateOnly)
        {
            return Ttl == 0 ? "createOnly" : $"createOnly:{Ttl}";
        }
        else
        {
            return true;
        }
    }
}
