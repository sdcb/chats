using System.Text.Json.Nodes;
using Chats.BE.Services.Models;
using Chats.DB;
using Chats.DB.Enums;
using static Chats.BE.UnitTest.ChatServices.ToolConversionTestHelpers;

namespace Chats.BE.UnitTest.ChatServices;

/// <summary>
/// Contract tests for issue #144 file/document/audio/tool_result content mapping.
/// </summary>
public class ToolContentConversionContractTests
{
    private const string FileIdPayload = """
        {
          "messages": [{
            "role":"user",
            "content":[{"type":"file","file":{"file_id":"file-g1-controlled"}}]
          }]
        }
        """;

    private const string FileDataPayload = """
        {
          "messages": [{
            "role":"user",
            "content":[{
              "type":"file",
              "file":{"filename":"doc.pdf","file_data":"data:application/pdf;base64,JVBERi0xLjQK"}
            }]
          }]
        }
        """;

    private const string AnthropicDocumentUrlPayload = """
        {
          "model":"claude-test","max_tokens":64,
          "messages":[{
            "role":"user",
            "content":[{"type":"document","source":{"type":"url","url":"http://internal-probe:8082/internal/document-marker"}}]
          }]
        }
        """;

    private const string AnthropicContainerUploadPayload = """
        {
          "model":"claude-test","max_tokens":64,
          "messages":[{
            "role":"user",
            "content":[{"type":"container_upload","file_id":"file-container-1"}]
          }]
        }
        """;

    private static JsonObject GetFirstUserInputMessage(JsonObject responsesBody)
    {
        JsonArray input = Assert.IsType<JsonArray>(responsesBody["input"]);
        return input
            .Select(node => Assert.IsType<JsonObject>(node))
            .First(node => (string?)node["role"] == "user");
    }

    private static ChatRequest CreateAnthropicToolResultRequest(Model model) => CreateAnthropicRequest($$$"""
        {
          "model":"claude-test","max_tokens":64,
          "messages":[
            {"role":"assistant","content":[{"type":"tool_use","id":"call_1","name":"tool_a","input":{}}]},
            {"role":"user","content":[{
              "type":"tool_result","tool_use_id":"call_1",
              "content":[
                {"type":"text","text":"G1 controlled resource context."},
                {"type":"image","source":{"type":"base64","media_type":"image/png","data":"{{{TinyPngBase64}}}"}}
              ]
            }]}
          ]
        }
        """, model);

    // Case 13: OpenAI file_id mapping.
    [Fact]
    public void Case13a_OpenAI_FileIdPart_ToOpenAIChat_ShouldMapToFilePart()
    {
        ChatRequest request = CreateOpenAIRequest(FileIdPayload, OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        JsonArray messages = Assert.IsType<JsonArray>(body["messages"]);
        JsonObject user = messages.Select(m => Assert.IsType<JsonObject>(m)).Single(m => (string?)m["role"] == "user");
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("file", (string?)part["type"]);
        Assert.Equal("file-g1-controlled", (string?)part["file"]?["file_id"]);
    }

    [Fact]
    public void Case13b_OpenAI_FileIdPart_ToResponses_ShouldMapToInputFile()
    {
        ChatRequest request = CreateOpenAIRequest(FileIdPayload, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        JsonObject user = GetFirstUserInputMessage(body);
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("input_file", (string?)part["type"]);
        Assert.Equal("file-g1-controlled", (string?)part["file_id"]);
    }

    [Fact]
    public void Case13c_OpenAI_FileIdPart_ToAnthropic_ShouldMapToDocumentFileSource()
    {
        ChatRequest request = CreateOpenAIRequest(FileIdPayload, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject user = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(body["messages"])));
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("document", (string?)part["type"]);
        Assert.Equal("file", (string?)part["source"]?["type"]);
        Assert.Equal("file-g1-controlled", (string?)part["source"]?["file_id"]);
    }

    [Fact]
    public void Case13d_OpenAI_FileIdPart_ToGemini_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateOpenAIRequest(FileIdPayload, GeminiModel());
            BuildGeminiBody(request);
        }, "file_id");
    }

    // Case 13: OpenAI file_data mapping to every target.
    [Fact]
    public void Case13e_OpenAI_FileDataPart_ToOpenAIChat_ShouldMapToFilePart()
    {
        ChatRequest request = CreateOpenAIRequest(FileDataPayload, OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        JsonArray messages = Assert.IsType<JsonArray>(body["messages"]);
        JsonObject user = messages.Select(m => Assert.IsType<JsonObject>(m)).Single(m => (string?)m["role"] == "user");
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("file", (string?)part["type"]);
        Assert.Equal("doc.pdf", (string?)part["file"]?["filename"]);
        Assert.Contains("JVBERi0xLjQK", (string?)part["file"]?["file_data"]);
    }

    [Fact]
    public void Case13f_OpenAI_FileDataPart_ToResponses_ShouldMapToInputFile()
    {
        ChatRequest request = CreateOpenAIRequest(FileDataPayload, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        JsonObject user = GetFirstUserInputMessage(body);
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("input_file", (string?)part["type"]);
        Assert.Equal("doc.pdf", (string?)part["filename"]);
        Assert.Contains("JVBERi0xLjQK", (string?)part["file_data"]);
    }

    [Fact]
    public void Case13g_OpenAI_FileDataPart_ToAnthropic_ShouldMapToDocumentBase64()
    {
        ChatRequest request = CreateOpenAIRequest(FileDataPayload, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject user = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(body["messages"])));
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("document", (string?)part["type"]);
        Assert.Equal("doc.pdf", (string?)part["title"]);
        Assert.Equal("base64", (string?)part["source"]?["type"]);
        Assert.Equal("application/pdf", (string?)part["source"]?["media_type"]);
        Assert.Equal("JVBERi0xLjQK", (string?)part["source"]?["data"]);
    }

    [Fact]
    public void Case13h_OpenAI_FileDataPart_ToGemini_ShouldMapToInlineData()
    {
        ChatRequest request = CreateOpenAIRequest(FileDataPayload, GeminiModel());
        JsonObject body = BuildGeminiBody(request);

        JsonArray contents = Assert.IsType<JsonArray>(body["contents"]);
        JsonObject user = contents.Select(c => Assert.IsType<JsonObject>(c)).Single(c => (string?)c["role"] == "user");
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["parts"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("application/pdf", (string?)part["inlineData"]?["mimeType"]);
        Assert.Equal("JVBERi0xLjQK", (string?)part["inlineData"]?["data"]);
    }

    // Case 14: Anthropic document URL mapping / fail-closed.
    [Fact]
    public void Case14a_AnthropicDocumentUrl_ToAnthropic_ShouldPreserveDocumentUrl()
    {
        ChatRequest request = CreateAnthropicRequest(AnthropicDocumentUrlPayload, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject user = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(body["messages"])));
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("document", (string?)part["type"]);
        Assert.Equal("url", (string?)part["source"]?["type"]);
        Assert.Equal("http://internal-probe:8082/internal/document-marker", (string?)part["source"]?["url"]);
    }

    [Fact]
    public void Case14b_AnthropicDocumentUrl_ToResponses_ShouldMapToInputFileUrl()
    {
        ChatRequest request = CreateAnthropicRequest(AnthropicDocumentUrlPayload, OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        JsonObject user = GetFirstUserInputMessage(body);
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("input_file", (string?)part["type"]);
        Assert.Equal("http://internal-probe:8082/internal/document-marker", (string?)part["file_url"]);
    }

    [Fact]
    public void Case14c_AnthropicDocumentUrl_ToOpenAIChat_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateAnthropicRequest(AnthropicDocumentUrlPayload, OpenAIChatModel());
            BuildChatCompletionBody(request);
        }, "url");
    }

    [Fact]
    public void Case14d_AnthropicDocumentUrl_ToGemini_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateAnthropicRequest(AnthropicDocumentUrlPayload, GeminiModel());
            BuildGeminiBody(request);
        }, "url");
    }

    [Fact]
    public void Case14e_AnthropicDocumentBase64_ShouldMapToAnthropicAndGemini()
    {
        string payload = """
            {
              "model":"claude-test","max_tokens":64,
              "messages":[{
                "role":"user",
                "content":[{
                  "type":"document",
                  "title":"paper.pdf",
                  "source":{"type":"base64","media_type":"application/pdf","data":"JVBERi0xLjQK"}
                }]
              }]
            }
            """;

        JsonObject anthropic = BuildAnthropicBody(CreateAnthropicRequest(payload, AnthropicModel()));
        JsonObject anthropicPart = Assert.Single(Assert.IsType<JsonArray>(
            Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(anthropic["messages"])))["content"])
            .Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("document", (string?)anthropicPart["type"]);
        Assert.Equal("base64", (string?)anthropicPart["source"]?["type"]);
        Assert.Equal("JVBERi0xLjQK", (string?)anthropicPart["source"]?["data"]);

        JsonObject gemini = BuildGeminiBody(CreateAnthropicRequest(payload, GeminiModel()));
        JsonObject geminiPart = Assert.Single(Assert.IsType<JsonArray>(
            Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(gemini["contents"])))["parts"])
            .Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("application/pdf", (string?)geminiPart["inlineData"]?["mimeType"]);
        Assert.Equal("JVBERi0xLjQK", (string?)geminiPart["inlineData"]?["data"]);
    }

    // Case 14: container_upload only supported by Anthropic target.
    [Fact]
    public void Case14f_AnthropicContainerUpload_ToAnthropic_ShouldBePreserved()
    {
        ChatRequest request = CreateAnthropicRequest(AnthropicContainerUploadPayload, AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonObject user = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(body["messages"])));
        JsonObject part = Assert.Single(Assert.IsType<JsonArray>(user["content"]).Select(p => Assert.IsType<JsonObject>(p)));
        Assert.Equal("container_upload", (string?)part["type"]);
        Assert.Equal("file-container-1", (string?)part["file_id"]);
    }

    [Theory]
    [InlineData("openai-chat")]
    [InlineData("responses")]
    [InlineData("gemini")]
    public void Case14g_AnthropicContainerUpload_ToOtherTargets_ShouldThrowBadParameter(string target)
    {
        AssertBadParameter(() =>
        {
            Model model = target switch
            {
                "openai-chat" => OpenAIChatModel(),
                "responses" => OpenAIResponsesModel(),
                "gemini" => GeminiModel(),
                _ => throw new ArgumentOutOfRangeException(nameof(target)),
            };
            ChatRequest request = CreateAnthropicRequest(AnthropicContainerUploadPayload, model);
            BuildBodyForTarget(target, request);
        }, "container_upload");
    }

    // Case 15: Anthropic tool_result image stays structured across all targets.
    [Fact]
    public void Case15a_AnthropicToAnthropic_ToolResultImage_ShouldStayBlocksArray()
    {
        ChatRequest request = CreateAnthropicToolResultRequest(AnthropicModel());
        JsonObject body = BuildAnthropicBody(request);

        JsonArray messages = Assert.IsType<JsonArray>(body["messages"]);
        JsonObject user = Assert.IsType<JsonObject>(messages[^1]);
        JsonObject toolResult = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(user["content"])));
        JsonArray blocks = Assert.IsType<JsonArray>(toolResult["content"]);
        Assert.Collection(blocks,
            first =>
            {
                JsonObject text = Assert.IsType<JsonObject>(first);
                Assert.Equal("text", (string?)text["type"]);
                Assert.Equal("G1 controlled resource context.", (string?)text["text"]);
            },
            second =>
            {
                JsonObject image = Assert.IsType<JsonObject>(second);
                Assert.Equal("image", (string?)image["type"]);
                Assert.Equal("base64", (string?)image["source"]?["type"]);
                Assert.Equal("image/png", (string?)image["source"]?["media_type"]);
                Assert.Equal(TinyPngBase64, (string?)image["source"]?["data"]);
            });
    }

    [Fact]
    public void Case15b_AnthropicToolResultImage_ToOpenAIChat_ShouldEmitMultipartToolMessage()
    {
        ChatRequest request = CreateAnthropicToolResultRequest(OpenAIChatModel());
        JsonObject body = BuildChatCompletionBody(request);

        JsonArray messages = Assert.IsType<JsonArray>(body["messages"]);
        JsonObject toolMessage = messages.Select(m => Assert.IsType<JsonObject>(m)).Single(m => (string?)m["role"] == "tool");
        JsonArray parts = Assert.IsType<JsonArray>(toolMessage["content"]);
        Assert.Contains(parts, p => (string?)p?["type"] == "text" && (string?)p?["text"] == "G1 controlled resource context.");
        JsonObject imagePart = Assert.IsType<JsonObject>(Assert.Single(parts, p => (string?)p?["type"] == "image_url"));
        Assert.Contains(TinyPngBase64, (string?)imagePart["image_url"]?["url"]);
    }

    [Fact]
    public void Case15c_AnthropicToolResultImage_ToResponses_ShouldEmitOutputParts()
    {
        ChatRequest request = CreateAnthropicToolResultRequest(OpenAIResponsesModel());
        JsonObject body = BuildResponsesBody(request);

        JsonObject outputItem = Assert.IsType<JsonArray>(body["input"])
            .Select(n => Assert.IsType<JsonObject>(n))
            .Single(n => (string?)n["type"] == "function_call_output");
        JsonArray parts = Assert.IsType<JsonArray>(outputItem["output"]);
        Assert.Contains(parts, p => (string?)p?["type"] == "input_text" && (string?)p?["text"] == "G1 controlled resource context.");
        JsonObject imagePart = Assert.IsType<JsonObject>(Assert.Single(parts, p => (string?)p?["type"] == "input_image"));
        Assert.Contains(TinyPngBase64, (string?)imagePart["image_url"]);
    }

    [Fact]
    public void Case15d_AnthropicToolResultImage_ToGemini_ShouldEmitInlineData()
    {
        ChatRequest request = CreateAnthropicToolResultRequest(GeminiModel());
        JsonObject body = BuildGeminiBody(request);

        JsonObject functionContent = Assert.IsType<JsonArray>(body["contents"])
            .Select(n => Assert.IsType<JsonObject>(n))
            .Last(n => (string?)n["role"] == "user");
        JsonObject functionResponsePart = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(functionContent["parts"])));
        JsonObject functionResponse = Assert.IsType<JsonObject>(functionResponsePart["functionResponse"]);
        Assert.Equal("tool_a", (string?)functionResponse["name"]);
        Assert.Equal("call_1", (string?)functionResponse["id"]);
        JsonArray multimodalParts = Assert.IsType<JsonArray>(functionResponse["parts"]);
        JsonObject inlineData = Assert.Single(multimodalParts.Select(p => Assert.IsType<JsonObject>(p))).AsObject()["inlineData"]!.AsObject();
        Assert.Equal("image/png", (string?)inlineData["mimeType"]);
        Assert.Equal(TinyPngBase64, (string?)inlineData["data"]);
    }

    [Fact]
    public void Case15e_AnthropicToolResultUnknownBlock_ShouldThrowBadParameter()
    {
        AssertBadParameter(() =>
        {
            ChatRequest request = CreateAnthropicRequest("""
                {
                  "model":"claude-test","max_tokens":64,
                  "messages":[
                    {"role":"assistant","content":[{"type":"tool_use","id":"call_1","name":"tool_a","input":{}}]},
                    {"role":"user","content":[{
                      "type":"tool_result","tool_use_id":"call_1",
                      "content":[
                        {"type":"text","text":"ok"},
                        {"type":"mystery_tool_result_block","value":"x"}
                      ]
                    }]}
                  ]
                }
                """, AnthropicModel());
            BuildAnthropicBody(request);
        }, "mystery_tool_result_block");
    }
}
