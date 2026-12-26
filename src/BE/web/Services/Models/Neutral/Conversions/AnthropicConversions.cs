using System.Text.Json.Nodes;
using Chats.BE.Controllers.Chats.Chats;
using Chats.DB.Enums;

namespace Chats.BE.Services.Models.Neutral.Conversions;

/// <summary>
/// Conversion methods between Anthropic JSON messages and NeutralMessage.
/// </summary>
public static class AnthropicConversions
{
    /// <summary>
    /// Parses Anthropic messages JSON array to a list of NeutralMessages.
    /// </summary>
    public static IList<NeutralMessage> ParseAnthropicMessages(JsonNode? messagesNode)
    {
        List<NeutralMessage> messages = [];
        if (messagesNode == null) return messages;

        foreach (JsonNode? messageNode in messagesNode.AsArray())
        {
            if (messageNode == null) continue;

            string? role = (string?)messageNode["role"];
            JsonNode? content = messageNode["content"];

            if (role == null || content == null) continue;

            NeutralChatRole chatRole = role switch
            {
                "user" => NeutralChatRole.User,
                "assistant" => NeutralChatRole.Assistant,
                "system" => NeutralChatRole.System,
                _ => throw new ArgumentException($"Unknown role: {role}")
            };

            if (chatRole == NeutralChatRole.User)
            {
                ParseUserMessage(messages, content);
            }
            else
            {
                messages.Add(new NeutralMessage
                {
                    Role = chatRole,
                    Contents = ParseContent(content)
                });
            }
        }

        return messages;
    }

    private static void ParseUserMessage(List<NeutralMessage> messages, JsonNode content)
    {
        if (content is JsonValue stringValue && stringValue.TryGetValue(out string? text))
        {
            if (!string.IsNullOrEmpty(text))
            {
                messages.Add(NeutralMessage.FromUserText(text));
            }
            return;
        }

        if (content is not JsonArray contentArray)
        {
            return;
        }

        List<NeutralContent> userBuffer = [];
        void FlushUserBuffer()
        {
            if (userBuffer.Count == 0)
            {
                return;
            }

            messages.Add(new NeutralMessage
            {
                Role = NeutralChatRole.User,
                Contents = [.. userBuffer]
            });
            userBuffer.Clear();
        }

        foreach (JsonNode? blockNode in contentArray)
        {
            if (blockNode is not JsonObject block)
            {
                continue;
            }

            string? type = (string?)block["type"];
            if (type == "tool_result")
            {
                FlushUserBuffer();
                List<NeutralContent> toolResultContents = ParseToolResultBlock(block);
                if (toolResultContents.Count > 0)
                {
                    messages.Add(new NeutralMessage
                    {
                        Role = NeutralChatRole.Tool,
                        Contents = toolResultContents
                    });
                }
                continue;
            }

            NeutralContent? contentItem = ParseSingleContentBlock(block);
            if (contentItem != null)
            {
                userBuffer.Add(contentItem);
            }
        }

        FlushUserBuffer();
    }

    /// <summary>
    /// Parses Anthropic system prompt to a NeutralSystemMessage.
    /// </summary>
    public static NeutralSystemMessage? ParseAnthropicSystem(JsonNode? systemNode)
    {
        if (systemNode == null) return null;

        // Case 1: Simple string
        if (systemNode is JsonValue stringValue && stringValue.TryGetValue(out string? text))
        {
            return NeutralSystemMessage.FromText(text);
        }

        // Case 2: Array of content blocks [{"type": "text", "text": "...", "cache_control": {...}}]
        if (systemNode is JsonArray systemArray)
        {
            List<NeutralSystemContent> contents = [];
            foreach (JsonNode? block in systemArray)
            {
                if (block == null) continue;
                string? type = (string?)block["type"];
                if (type == "text")
                {
                    string? blockText = (string?)block["text"];
                    if (!string.IsNullOrEmpty(blockText))
                    {
                        NeutralCacheControl? cacheControl = ParseCacheControl(block["cache_control"]);
                        contents.Add(new NeutralSystemContent
                        {
                            Text = blockText,
                            CacheControl = cacheControl
                        });
                    }
                }
            }
            return contents.Count > 0 ? new NeutralSystemMessage { Contents = contents } : null;
        }

        return null;
    }

    private static List<NeutralContent> ParseContent(JsonNode content)
    {
        List<NeutralContent> contents = [];

        // Content can be a string or an array
        if (content is JsonValue stringValue && stringValue.TryGetValue(out string? text))
        {
            if (!string.IsNullOrEmpty(text))
            {
                contents.Add(NeutralTextContent.Create(text));
            }
        }
        else if (content is JsonArray contentArray)
        {
            foreach (JsonNode? block in contentArray)
            {
                if (block is not JsonObject blockObject)
                {
                    continue;
                }

                if ((string?)blockObject["type"] == "tool_result")
                {
                    contents.AddRange(ParseToolResultBlock(blockObject));
                    continue;
                }

                NeutralContent? parsed = ParseSingleContentBlock(blockObject);
                if (parsed != null)
                {
                    contents.Add(parsed);
                }
            }
        }

        return contents;
    }

    private static NeutralContent? ParseSingleContentBlock(JsonObject block)
    {
        string? type = (string?)block["type"];
        NeutralCacheControl? cacheControl = ParseCacheControl(block["cache_control"]);

        switch (type)
        {
            case "text":
            {
                string? blockText = (string?)block["text"];
                return string.IsNullOrEmpty(blockText)
                    ? null
                    : NeutralTextContent.Create(blockText, cacheControl);
            }

            case "image":
                return ParseImageContent(block, cacheControl);

            case "tool_use":
            {
                string? toolId = (string?)block["id"];
                string? toolName = (string?)block["name"];
                JsonNode? input = block["input"];
                if (!string.IsNullOrEmpty(toolId) && !string.IsNullOrEmpty(toolName))
                {
                    string inputJson = input?.ToJsonString() ?? "{}";
                    return NeutralToolCallContent.Create(toolId, toolName, inputJson, cacheControl);
                }
                return null;
            }

            case "document":
                return ParseDocumentContent(block, cacheControl);

            case "container_upload":
            {
                JsonObject raw = (JsonObject)block.DeepClone();
                return NeutralRawBlockContent.Create("container_upload", raw, cacheControl);
            }

            case "thinking":
            {
                string? thinking = (string?)block["thinking"];
                string? signature = (string?)block["signature"];
                if (!string.IsNullOrEmpty(thinking))
                {
                    return NeutralThinkContent.Create(thinking, signature, cacheControl);
                }
                return null;
            }

            case "redacted_thinking":
            {
                string? redactedSig = (string?)block["data"];
                if (!string.IsNullOrEmpty(redactedSig))
                {
                    return NeutralThinkContent.Create("", redactedSig, cacheControl);
                }
                return null;
            }

            default:
                throw new CustomChatServiceException(
                    DBFinishReason.BadParameter,
                    $"Unsupported content block type '{type ?? "<null>"}'.");
        }
    }

    private static List<NeutralContent> ParseToolResultBlock(JsonObject block)
    {
        string? toolUseId = (string?)block["tool_use_id"];
        if (string.IsNullOrEmpty(toolUseId))
        {
            return [];
        }

        bool isError = (bool?)block["is_error"] ?? false;
        NeutralCacheControl? cacheControl = ParseCacheControl(block["cache_control"]);
        JsonNode? resultContent = block["content"];

        string response = "";
        List<NeutralContent> attachments = [];

        if (resultContent is JsonValue stringValue && stringValue.TryGetValue(out string? text))
        {
            response = text ?? "";
        }
        else if (resultContent is JsonArray resultArray)
        {
            List<string> texts = [];
            foreach (JsonNode? childNode in resultArray)
            {
                if (childNode is not JsonObject child)
                {
                    continue;
                }

                string? childType = (string?)child["type"];
                switch (childType)
                {
                    case "text":
                        string? childText = (string?)child["text"];
                        if (childText != null)
                        {
                            texts.Add(childText);
                        }
                        break;

                    case "image":
                    {
                        NeutralContent? image = ParseImageContent(child, ParseCacheControl(child["cache_control"]));
                        if (image != null)
                        {
                            attachments.Add(image);
                        }
                        break;
                    }

                    case "document":
                    {
                        NeutralContent? document = ParseDocumentContent(child, ParseCacheControl(child["cache_control"]));
                        if (document != null)
                        {
                            attachments.Add(document);
                        }
                        break;
                    }

                    default:
                        throw new CustomChatServiceException(
                            DBFinishReason.BadParameter,
                            $"Unsupported tool_result content block type '{childType ?? "<null>"}'.");
                }
            }
            response = string.Join("\n", texts);
        }
        else if (resultContent is JsonObject singleBlock)
        {
            // Only text is valid as a non-array shorthand; process it like a single block.
            string? singleType = (string?)singleBlock["type"];
            if (singleType == "text")
            {
                response = (string?)singleBlock["text"] ?? "";
            }
            else
            {
                NeutralContent? parsed = ParseSingleContentBlock(singleBlock);
                if (parsed != null)
                {
                    attachments.Add(parsed);
                }
            }
        }
        else if (resultContent != null)
        {
            response = resultContent.ToJsonString();
        }

        List<NeutralContent> contents =
        [
            NeutralToolCallResponseContent.Create(toolUseId, response, !isError, 0, cacheControl),
            .. attachments
        ];
        return contents;
    }

    private static NeutralContent? ParseImageContent(JsonObject block, NeutralCacheControl? cacheControl)
    {
        JsonNode? source = block["source"];
        if (source is not JsonObject sourceObj)
        {
            return null;
        }

        string? sourceType = (string?)sourceObj["type"];
        if (sourceType == "base64")
        {
            string? mediaType = (string?)sourceObj["media_type"] ?? "image/jpeg";
            string? data = (string?)sourceObj["data"];
            if (!string.IsNullOrEmpty(data))
            {
                byte[] imageBytes = Convert.FromBase64String(data);
                return NeutralFileBlobContent.Create(imageBytes, mediaType, cacheControl);
            }
        }
        else if (sourceType == "url")
        {
            string? url = (string?)sourceObj["url"];
            if (!string.IsNullOrEmpty(url))
            {
                return NeutralFileUrlContent.Create(url, cacheControl);
            }
        }

        return null;
    }

    private static NeutralContent? ParseDocumentContent(JsonObject block, NeutralCacheControl? cacheControl)
    {
        JsonNode? sourceNode = block["source"];
        if (sourceNode is not JsonObject source)
        {
            throw new CustomChatServiceException(DBFinishReason.BadParameter, "Anthropic document block is missing a source object.");
        }

        string? title = (string?)block["title"];
        string? sourceType = (string?)source["type"];
        switch (sourceType)
        {
            case "base64":
            {
                string mediaType = (string?)source["media_type"] ?? "application/pdf";
                string? data = (string?)source["data"];
                if (string.IsNullOrEmpty(data))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "Anthropic document base64 source is missing data.");
                }
                byte[] bytes = Convert.FromBase64String(data);
                return NeutralDocumentContent.FromBlob(bytes, mediaType, title, cacheControl);
            }
            case "url":
            {
                string? url = (string?)source["url"];
                if (string.IsNullOrWhiteSpace(url))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "Anthropic document URL source is missing url.");
                }
                return NeutralDocumentContent.FromUrl(url, title, cacheControl: cacheControl);
            }
            case "file":
            {
                string? fileId = (string?)source["file_id"];
                if (string.IsNullOrWhiteSpace(fileId))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "Anthropic document file source is missing file_id.");
                }
                return NeutralDocumentContent.FromProviderFile(fileId, title, cacheControl: cacheControl);
            }
            case "text":
            {
                string? data = (string?)source["data"];
                if (string.IsNullOrEmpty(data))
                {
                    throw new CustomChatServiceException(DBFinishReason.BadParameter, "Anthropic document text source is missing data.");
                }
                string text = string.IsNullOrWhiteSpace(title) ? data : $"[{title}]\n{data}";
                return NeutralTextContent.Create(text, cacheControl);
            }
            default:
                throw new CustomChatServiceException(
                    DBFinishReason.BadParameter,
                    $"Unsupported Anthropic document source type '{sourceType ?? "<null>"}'.");
        }
    }

    private static NeutralCacheControl? ParseCacheControl(JsonNode? cacheControlNode)
    {
        if (cacheControlNode == null) return null;

        string? type = (string?)cacheControlNode["type"];
        if (string.IsNullOrEmpty(type)) return null;

        return new NeutralCacheControl { Type = type };
    }
}
