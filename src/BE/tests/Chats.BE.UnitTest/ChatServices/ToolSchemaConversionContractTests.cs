using System.Text.Json.Nodes;
using Chats.BE.Services.Models;
using Chats.BE.Services.Models.ChatServices.OpenAI;
using Chats.BE.Services.Models.Neutral;
using Chats.DB;
using Chats.DB.Enums;
using static Chats.BE.UnitTest.ChatServices.ToolConversionTestHelpers;

namespace Chats.BE.UnitTest.ChatServices;

/// <summary>
/// Contract tests for issue #144: tool schema keywords, tool metadata, tool_choice,
/// parallel tool calls, developer messages and vision-disabled input handling.
/// </summary>
public class ToolSchemaConversionContractTests
{
    // Case 1: Anthropic -> Gemini const schema must be carried via parametersJsonSchema.
    [Fact]
    public void Case01_AnthropicToGemini_ConstSchema_ShouldUseParametersJsonSchema()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"Use the tool."}],
              "tools": [{
                "name":"tool_a","description":"t",
                "input_schema":{"type":"object","properties":{"value":{"const":"alice"}},"required":["value"]}
              }]
            }
            """, AnthropicModel());
        JsonObject body = BuildGeminiBody(request);

        JsonObject declaration = body["tools"]![0]!["functionDeclarations"]![0]!.AsObject();
        Assert.Null(declaration["parameters"]);
        JsonObject schema = Assert.IsType<JsonObject>(declaration["parametersJsonSchema"]);
        Assert.Equal("alice", (string?)schema["properties"]?["value"]?["const"]);
        Assert.Equal("object", (string?)schema["type"]);
    }

    // Case 2: OpenAI -> Anthropic full JSON schema preservation.
    [Fact]
    public void Case02_OpenAIToAnthropic_AdditionalPropertiesAndOneOf_ShouldBePreserved()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "type":"function",
                "function":{
                  "name":"tool_a",
                  "description":"t",
                  "parameters":{
                    "type":"object",
                    "properties":{
                      "obj":{"type":"object","properties":{},"additionalProperties":false},
                      "choice":{"oneOf":[{"type":"string"},{"type":"number"}]}
                    },
                    "additionalProperties":false
                  }
                }
              }]
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject inputSchema = body["tools"]![0]!["input_schema"]!.AsObject();
        Assert.Equal(false, (bool?)inputSchema["additionalProperties"]);
        Assert.Equal(false, (bool?)inputSchema["properties"]?["obj"]?["additionalProperties"]);
        Assert.Equal(2, inputSchema["properties"]?["choice"]?["oneOf"]?.AsArray().Count);
    }

    // Case 3: strict parsing and provider-specific placement.
    [Fact]
    public void Case03a_OpenAIToOpenAI_StrictTool_ShouldMapToCorrectPlacement()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "type":"function",
                "function":{"name":"tool_a","description":"t","strict":true,"parameters":{"type":"object","properties":{},"additionalProperties":false}}
              }]
            }
            """, OpenAIChatModel());

        FunctionTool tool = Assert.Single(request.Tools.OfType<FunctionTool>());
        Assert.True(tool.FunctionSchemaIsStrict == true, "CcoWrapper dropped function.strict");

        JsonObject chatBody = BuildChatCompletionBody(request);
        JsonObject chatTool = chatBody["tools"]![0]!.AsObject();
        Assert.Equal(true, (bool?)chatTool["function"]?["strict"]);
        Assert.Null(chatTool["strict"]);

        JsonObject responsesBody = BuildResponsesBody(request);
        JsonObject responseTool = responsesBody["tools"]![0]!.AsObject();
        Assert.Equal(true, (bool?)responseTool["strict"]);
    }

    [Fact]
    public void Case03b_AnthropicToAnthropic_StrictTool_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "name":"tool_a","description":"t","strict":true,
                "input_schema":{"type":"object","properties":{"value":{"type":"string"}},"additionalProperties":false}
              }]
            }
            """, AnthropicModel());

        FunctionTool tool = Assert.Single(request.Tools.OfType<FunctionTool>());
        Assert.True(tool.FunctionSchemaIsStrict == true, "AnthropicRequestWrapper dropped tool.strict");

        JsonObject body = BuildAnthropicBody(request);
        JsonObject anthropicTool = body["tools"]![0]!.AsObject();
        Assert.Equal(true, (bool?)anthropicTool["strict"]);
    }

    [Fact]
    public void Case03c_OpenAIToGemini_StrictTool_ShouldUseJsonSchemaAndValidatedMode()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "type":"function",
                "function":{"name":"tool_a","description":"t","strict":true,"parameters":{"type":"object","properties":{"value":{"const":"alice"}},"additionalProperties":false}}
              }]
            }
            """, GeminiModel("gemini-3.1-flash-lite"));
        JsonObject body = BuildGeminiBody(request);

        JsonObject declaration = body["tools"]![0]!["functionDeclarations"]![0]!.AsObject();
        Assert.Null(declaration["parameters"]);
        JsonObject schema = Assert.IsType<JsonObject>(declaration["parametersJsonSchema"]);
        Assert.Equal("alice", (string?)schema["properties"]?["value"]?["const"]);
        Assert.Null(declaration["strict"]);
        Assert.Equal("VALIDATED", (string?)body["toolConfig"]?["functionCallingConfig"]?["mode"]);
    }

    [Fact]
    public void Case03d_OpenAIToGemini25_StrictTool_ShouldFallbackWithoutValidatedMode()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "type":"function",
                "function":{"name":"tool_a","description":"t","strict":true,"parameters":{"type":"object","properties":{"value":{"type":"string"}},"additionalProperties":false}}
              }]
            }
            """, GeminiModel("gemini-2.5-flash-lite"));
        JsonObject body = BuildGeminiBody(request);

        JsonObject declaration = body["tools"]![0]!["functionDeclarations"]![0]!.AsObject();
        Assert.NotNull(declaration["parametersJsonSchema"]);
        Assert.Null(declaration["strict"]);
        Assert.NotEqual("VALIDATED", (string?)body["toolConfig"]?["functionCallingConfig"]?["mode"]);
    }

    // Case 4: Anthropic tool_choice + disable_parallel_tool_use preserved to Anthropic.
    [Fact]
    public void Case04_AnthropicToAnthropic_ToolChoiceAndDisableParallel_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{"name":"tool_a","input_schema":{"type":"object","properties":{}}}],
              "tool_choice": {"type":"auto","disable_parallel_tool_use":true}
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject toolChoice = Assert.IsType<JsonObject>(body["tool_choice"]);
        Assert.Equal("auto", (string?)toolChoice["type"]);
        Assert.Equal(true, (bool?)toolChoice["disable_parallel_tool_use"]);
    }

    // Case 5: leading developer/system messages become system instructions for all targets.
    [Fact]
    public void Case05_LeadingDeveloperMessage_ShouldBecomeSystemInstructionForAllTargets()
    {
        const string payload = """
            {
              "messages": [{"role":"developer","content":"instruction text"}]
            }
            """;

        JsonObject chat = BuildChatCompletionBody(CreateOpenAIRequest(payload, OpenAIChatModel()));
        JsonArray chatMessages = Assert.IsType<JsonArray>(chat["messages"]);
        JsonObject chatSystem = Assert.IsType<JsonObject>(Assert.Single(chatMessages));
        Assert.Equal("system", (string?)chatSystem["role"]);
        Assert.Equal("instruction text", (string?)chatSystem["content"]);

        JsonObject responses = BuildResponsesBody(CreateOpenAIRequest(payload, OpenAIResponsesModel()));
        JsonObject responsesSystem = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(responses["input"])));
        Assert.Equal("system", (string?)responsesSystem["role"]);
        Assert.Equal("instruction text", (string?)responsesSystem["content"]?[0]?["text"]);

        JsonObject anthropic = BuildAnthropicBody(CreateAnthropicRequest("""
            {"model":"claude-test","max_tokens":64,"messages":[{"role":"user","content":"hi"}],"system":"instruction text"}
            """, AnthropicModel()));
        Assert.Equal("instruction text", (string?)anthropic["system"]);

        JsonObject gemini = BuildGeminiBody(CreateOpenAIRequest(payload, GeminiModel()));
        Assert.Equal("instruction text", (string?)gemini["systemInstruction"]?["parts"]?[0]?["text"]);
        Assert.NotNull(gemini["contents"]);
    }

    // Case 6: input_audio fails closed for every target, alone or mixed with text.
    [Theory]
    [InlineData("""{"messages":[{"role":"user","content":[{"type":"input_audio","input_audio":{"data":"AAAA","format":"wav"}}]}]}""")]
    [InlineData("""{"messages":[{"role":"user","content":[{"type":"text","text":"listen"},{"type":"input_audio","input_audio":{"data":"AAAA","format":"wav"}}]}]}""")]
    public void Case06_OpenAI_InputAudio_ShouldThrowBadParameter(string payload)
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateOpenAIRequest(payload, OpenAIChatModel());
            BuildChatCompletionBody(request);
        }, "input_audio");
    }

    // Case 7: tool_choice mappings.
    [Fact]
    public void Case07a_OpenAI_ToolChoiceNone_ToOpenAIChat_ShouldBePreserved()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": "none"
            }
            """, OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        Assert.Equal("none", (string?)body["tool_choice"]);
    }

    [Fact]
    public void Case07b_OpenAI_ToolChoiceNone_ToResponses_ShouldBePreserved()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": "none"
            }
            """, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        Assert.Equal("none", (string?)body["tool_choice"]);
    }

    [Fact]
    public void Case07c_Anthropic_ToolChoiceAny_ToGemini_ShouldBeMappedToAny()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{"name":"tool_a","input_schema":{"type":"object","properties":{}}}],
              "tool_choice": {"type":"any"}
            }
            """, GeminiModel());
        JsonObject body = BuildGeminiBody(request);

        Assert.Equal("ANY", (string?)body["toolConfig"]?["functionCallingConfig"]?["mode"]);
    }

    [Fact]
    public void Case07d_Anthropic_ToolChoiceSpecificTool_ToAnthropic_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{"name":"tool_a","input_schema":{"type":"object","properties":{}}}],
              "tool_choice": {"type":"tool","name":"tool_a"}
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        Assert.Equal("tool", (string?)body["tool_choice"]?["type"]);
        Assert.Equal("tool_a", (string?)body["tool_choice"]?["name"]);
    }

    [Fact]
    public void Case07e_Anthropic_ToolChoiceAny_ToOpenAIChat_ShouldMapToRequired()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{"name":"tool_a","input_schema":{"type":"object","properties":{}}}],
              "tool_choice": {"type":"any"}
            }
            """, OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        Assert.Equal("required", (string?)body["tool_choice"]);
    }

    [Fact]
    public void Case07f_OpenAI_ToolChoiceSpecificTool_ToResponses_ShouldUseResponsesShape()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": {"type":"function","function":{"name":"tool_a"}}
            }
            """, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        Assert.Equal("function", (string?)body["tool_choice"]?["type"]);
        Assert.Equal("tool_a", (string?)body["tool_choice"]?["name"]);
    }

    [Fact]
    public void Case07g_OpenAI_ToolChoiceSpecificTool_ToAnthropic_ShouldMapToToolChoice()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": {"type":"function","function":{"name":"tool_a"}}
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        Assert.Equal("tool", (string?)body["tool_choice"]?["type"]);
        Assert.Equal("tool_a", (string?)body["tool_choice"]?["name"]);
    }

    [Fact]
    public void Case07h_OpenAI_ToolChoiceAllowedTools_ShouldFilterToolsAndMapMode()
    {
        ChatRequest CreateRequest(Model model) => CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": {"type":"allowed_tools","allowed_tools":{"mode":"required","tools":[{"type":"function","function":{"name":"tool_a"}}]}}
            }
            """, model);

        JsonObject chatBody = BuildChatCompletionBody(CreateRequest(OpenAIChatModel()));
        Assert.Equal(["tool_a"], chatBody["tools"]!.AsArray().Select(t => (string?)t?["function"]?["name"] ?? "").ToArray());
        Assert.Equal("required", (string?)chatBody["tool_choice"]);

        JsonObject responsesBody = BuildResponsesBody(CreateRequest(OpenAIResponsesModel()));
        Assert.Equal(["tool_a"], responsesBody["tools"]!.AsArray().Select(t => (string?)t?["name"] ?? "").ToArray());
        Assert.Equal("required", (string?)responsesBody["tool_choice"]);

        JsonObject anthropicBody = BuildAnthropicBody(CreateRequest(AnthropicModel()));
        Assert.Equal(["tool_a"], anthropicBody["tools"]!.AsArray().Select(t => (string?)t?["name"] ?? "").ToArray());
        Assert.Equal("any", (string?)anthropicBody["tool_choice"]?["type"]);

        JsonObject geminiBody = BuildGeminiBody(CreateRequest(GeminiModel()));
        JsonArray declarations = Assert.IsType<JsonArray>(geminiBody["tools"]![0]?["functionDeclarations"]);
        Assert.Equal(["tool_a"], declarations.Select(t => (string?)t?["name"] ?? "").ToArray());
        Assert.Equal("ANY", (string?)geminiBody["toolConfig"]?["functionCallingConfig"]?["mode"]);
        Assert.Equal(["tool_a"], geminiBody["toolConfig"]!["functionCallingConfig"]!["allowedFunctionNames"]!.AsArray().Select(x => (string?)x ?? "").ToArray());
    }

    [Fact]
    public void Case07i_ToolChoiceUnknownTool_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateOpenAIRequest($$$"""
                {
                  "messages": [{"role":"user","content":"hi"}],
                  "tools": {{{OpenAITwoToolsJson}}},
                  "tool_choice": {"type":"function","function":{"name":"missing_tool"}}
                }
                """, OpenAIChatModel());
            BuildChatCompletionBody(request);
        }, "missing_tool");
    }

    // Case 8: Anthropic disable_parallel_tool_use -> OpenAI parallel_tool_calls:false.
    [Theory]
    [InlineData("openai-chat")]
    [InlineData("responses")]
    public void Case08_AnthropicDisableParallel_ToOpenAI_ShouldSetParallelToolCallsFalse(string target)
    {
        Model model = target == "responses" ? OpenAIResponsesModel() : OpenAIChatModel();
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{"name":"tool_a","input_schema":{"type":"object","properties":{}}}],
              "tool_choice": {"type":"auto","disable_parallel_tool_use":true}
            }
            """, model);
        JsonObject body = BuildBodyForTarget(target, request);

        Assert.Equal(false, (bool?)body["parallel_tool_calls"]);
    }

    // Case 9: OpenAI parallel_tool_calls:false -> Anthropic / Responses.
    [Fact]
    public void Case09a_OpenAIParallelFalse_NoToolChoice_ToAnthropic_ShouldAddAutoWithDisableFlag()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "parallel_tool_calls": false
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        Assert.Equal("auto", (string?)body["tool_choice"]?["type"]);
        Assert.Equal(true, (bool?)body["tool_choice"]?["disable_parallel_tool_use"]);
    }

    [Fact]
    public void Case09b_OpenAIParallelFalse_WithSpecificToolChoice_ToAnthropic_ShouldMergeDisableFlag()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "tool_choice": {"type":"function","function":{"name":"tool_a"}},
              "parallel_tool_calls": false
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        Assert.Equal("tool", (string?)body["tool_choice"]?["type"]);
        Assert.Equal("tool_a", (string?)body["tool_choice"]?["name"]);
        Assert.Equal(true, (bool?)body["tool_choice"]?["disable_parallel_tool_use"]);
    }

    [Fact]
    public void Case09c_OpenAIParallelFalse_ToResponses_ShouldSetParallelToolCallsFalse()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "parallel_tool_calls": false
            }
            """, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        Assert.Equal(false, (bool?)body["parallel_tool_calls"]);
    }

    // Case 10: Gemini cannot represent parallel_tool_calls:false; explicit rejection.
    [Fact]
    public void Case10a_OpenAIParallelFalse_ToGemini_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateOpenAIRequest($$$"""
                {
                  "messages": [{"role":"user","content":"hi"}],
                  "tools": {{{OpenAITwoToolsJson}}},
                  "parallel_tool_calls": false
                }
                """, GeminiModel());
            BuildGeminiBody(request);
        }, "parallel");
    }

    [Fact]
    public void Case10b_OpenAIParallelTrue_ToGemini_ShouldSucceedWithoutField()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": {{{OpenAITwoToolsJson}}},
              "parallel_tool_calls": true
            }
            """, GeminiModel());
        JsonObject body = BuildGeminiBody(request);

        Assert.Null(body["parallel_tool_calls"]);
    }

    // Case 11: allowed_callers is Anthropic-only metadata; strict is a separate tool flag.
    // Note: Anthropic rejects strict + allowed_callers containing code_execution on the same tool,
    // so the contract tests exercise them separately.
    [Fact]
    public void Case11a_Anthropic_AllowedCallers_ToAnthropic_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "name":"tool_a","description":"t",
                "allowed_callers":["code_execution_20260120"],
                "input_schema":{"type":"object","properties":{}}
              }]
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject tool = body["tools"]![0]!.AsObject();
        Assert.Equal(["code_execution_20260120"], tool["allowed_callers"]!.AsArray().Select(x => (string?)x ?? "").ToArray());
    }

    [Fact]
    public void Case11b_Anthropic_Strict_ToAnthropic_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "name":"tool_a","description":"t","strict":true,
                "input_schema":{"type":"object","properties":{},"additionalProperties":false}
              }]
            }
            """, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject tool = body["tools"]![0]!.AsObject();
        Assert.Equal(true, (bool?)tool["strict"]);
    }

    [Fact]
    public void Case11c_Anthropic_AllowedCallers_ToOpenAI_ShouldBeBestEffortOmitted()
    {
        ChatRequest request = CreateAnthropicRequest("""
            {
              "model": "claude-test",
              "max_tokens": 64,
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "name":"tool_a","description":"t",
                "allowed_callers":["code_execution_20260120"],
                "input_schema":{"type":"object","properties":{}}
              }]
            }
            """, OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        Assert.DoesNotContain("allowed_callers", body.ToJsonString());
    }

    // Case 12: Gemini schema keywords via parametersJsonSchema; Gemini metadata rejected by API is stripped.
    [Fact]
    public void Case12_OpenAIToGemini_SchemaKeywords_ShouldBePreservedViaParametersJsonSchema()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":"hi"}],
              "tools": [{
                "type":"function",
                "function":{
                  "name":"tool_a","description":"t",
                  "parameters":{
                    "$schema":"https://json-schema.org/draft/2020-12/schema",
                    "type":"object",
                    "properties":{
                      "obj":{"type":"object","properties":{},"additionalProperties":false},
                      "choice":{"oneOf":[{"type":"string"},{"type":"number"}]},
                      "value":{"const":"alice"}
                    }
                  }
                }
              }]
            }
            """, GeminiModel());
        JsonObject body = BuildGeminiBody(request);

        JsonObject declaration = body["tools"]![0]!["functionDeclarations"]![0]!.AsObject();
        Assert.Null(declaration["parameters"]);
        JsonObject schema = Assert.IsType<JsonObject>(declaration["parametersJsonSchema"]);
        Assert.Null(schema["$schema"]);
        Assert.Equal(false, (bool?)schema["properties"]?["obj"]?["additionalProperties"]);
        Assert.Equal(2, schema["properties"]?["choice"]?["oneOf"]?.AsArray().Count);
        Assert.Equal("alice", (string?)schema["properties"]?["value"]?["const"]);
    }

    // Case 16: vision disabled + user image must fail closed, never silently drop content.
    [Fact]
    public async Task Case16a_UserImageUrlWithVisionDisabled_ShouldThrowBadParameter()
    {
        ChatRequest request = CreateOpenAIRequest("""
            {
              "messages": [{"role":"user","content":[{"type":"image_url","image_url":{"url":"http://resource-probe:8081/resource/normal"}}]}]
            }
            """, OpenAIChatModel(allowVision: false));
        TestChatService service = new();

        await AssertBadParameterAsync(
            () => service.FilterAsync(false, false, request.Messages, CancellationToken.None),
            "image", "vision");
    }

    [Fact]
    public async Task Case16b_UserImageBlobWithVisionDisabled_ShouldThrowBadParameter()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png;base64,{{{TinyPngBase64}}}"}}]}]
            }
            """, OpenAIChatModel(allowVision: false));
        TestChatService service = new();

        await AssertBadParameterAsync(
            () => service.FilterAsync(false, false, request.Messages, CancellationToken.None),
            "image", "vision");
    }

    [Fact]
    public async Task Case16c_UserTextAndImageWithVisionDisabled_ShouldThrowBadParameter()
    {
        ChatRequest request = CreateOpenAIRequest($$$"""
            {
              "messages": [{"role":"user","content":[{"type":"text","text":"what is this"},{"type":"image_url","image_url":{"url":"data:image/png;base64,{{{TinyPngBase64}}}"}}]}]
            }
            """, OpenAIChatModel(allowVision: false));
        TestChatService service = new();

        await AssertBadParameterAsync(
            () => service.FilterAsync(false, false, request.Messages, CancellationToken.None),
            "image", "vision");
    }

    // Expanded: unknown content part / block types fail explicitly instead of being silently ignored.
    [Fact]
    public void Expanded_OpenAI_UnknownContentPart_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateOpenAIRequest("""
                {
                  "messages": [{"role":"user","content":[{"type":"mystery_part","data":"x"}]}]
                }
                """, OpenAIChatModel());
            BuildChatCompletionBody(request);
        }, "mystery_part");
    }

    [Fact]
    public void Expanded_Anthropic_UnknownContentBlock_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateAnthropicRequest("""
                {
                  "model":"claude-test","max_tokens":64,
                  "messages":[{"role":"user","content":[{"type":"mystery_block","value":"x"}]}]
                }
                """, AnthropicModel());
            BuildAnthropicBody(request);
        }, "mystery_block");
    }
}
