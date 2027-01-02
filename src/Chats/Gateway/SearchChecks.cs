using System.Text.Json;
using System.Text.Json.Nodes;

namespace Chats;

static class SearchChecks
{
    static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static void Require(string family, JsonElement body, List<string> needs)
    {
        if (!body.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) return;
        foreach (var tool in tools.EnumerateArray())
        {
            string? type = Text(tool, "type");
            string? search = family == "messages" ? type switch
            {
                string t when t.StartsWith("web_search_", StringComparison.Ordinal) => "messages-web-search",
                string t when t.StartsWith("tool_search_tool_", StringComparison.Ordinal) => "messages-tool-search",
                _ => null
            } : type switch
            {
                "web_search" or "web_search_preview" or "web_search_preview_2025_03_11" => "responses-web-search",
                "tool_search" when Text(tool, "execution") != "client" => "responses-tool-search",
                _ => null
            };
            if (search != null && !needs.Contains(search)) needs.Add(search);
        }
    }

    const string Target = "lookup_station";
    public static void Configure(JsonObject body, bool messages, bool web)
    {
        var tools = new JsonArray();
        body["tools"] = tools;
        if (!messages) body["store"] = false;
        if (web)
        {
            tools.Add((JsonNode)(messages
                ? new JsonObject { ["type"] = "web_search_20250305", ["name"] = "web_search", ["max_uses"] = 1 }
                : new JsonObject { ["type"] = "web_search" }));
            if (!messages) body["tool_choice"] = "required";
            return;
        }
        tools.Add((JsonNode)(messages
            ? new JsonObject { ["type"] = "tool_search_tool_regex_20251119", ["name"] = "tool_search_tool_regex" }
            : new JsonObject { ["type"] = "tool_search" }));
        var functions = tools;
        if (!messages)
        {
            functions = new JsonArray();
            tools.Add((JsonNode)new JsonObject { ["type"] = "namespace", ["name"] = "directory", ["description"] = "Train stations and books", ["tools"] = functions });
        }
        foreach (string name in new[] { Target, "lookup_book" })
        {
            var tool = new JsonObject
            {
                ["name"] = name, ["description"] = name == Target ? "Look up a train station" : "Look up a book",
                ["defer_loading"] = true,
                [messages ? "input_schema" : "parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }
            };
            if (!messages) tool["type"] = "function";
            functions.Add((JsonNode)tool);
        }
    }

    static IEnumerable<JsonElement> Items(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : [];

    public static bool Confirmed(JsonElement root, bool messages, bool web)
    {
        if (messages)
        {
            foreach (var block in Items(root, "content"))
            {
                if (Text(block, "type") != (web ? "web_search_tool_result" : "tool_search_tool_result")
                    || !block.TryGetProperty("content", out var content)) continue;
                if (web && content.ValueKind == JsonValueKind.Array &&
                    content.EnumerateArray().Any(x => Text(x, "type") == "web_search_result")) return true;
                if (!web && Text(content, "type") == "tool_search_tool_search_result" &&
                    Items(content, "tool_references").Any(x => Text(x, "type") == "tool_reference" && Text(x, "tool_name") == Target)) return true;
            }
            return false;
        }
        var output = Items(root, "output");
        if (web) return output.Any(x => Text(x, "type") == "web_search_call" && Text(x, "status") == "completed");
        bool Hosted(JsonElement x, string type) => Text(x, "type") == type && Text(x, "execution") == "server" && Text(x, "status") == "completed";
        return output.Any(x => Hosted(x, "tool_search_call")) && output.Any(x => Hosted(x, "tool_search_output") &&
            Items(x, "tools").Any(t => Text(t, "name") == Target || Items(t, "tools").Any(f => Text(f, "name") == Target)));
    }
}
