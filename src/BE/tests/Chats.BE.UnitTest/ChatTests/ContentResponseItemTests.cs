using Chats.BE.Controllers.Chats.Messages.Dtos;
using Chats.BE.Services.UrlEncryption;
using Chats.DB;

namespace Chats.BE.UnitTest.ChatTests;

public sealed class ContentResponseItemTests
{
    [Fact]
    public void FromContent_ToolCallResponse_ShouldMapSuccessAndDuration()
    {
        StepContent content = StepContent.FromToolResponse(
            toolCallId: "call_1",
            response: "tool failed",
            durationMs: 842,
            isSuccess: false);
        content.Id = 42;

        ContentResponseItem item = ContentResponseItem.FromContent(
            content,
            fup: null!,
            new NoOpUrlEncryptionService());

        ToolCallResponseItem response = Assert.IsType<ToolCallResponseItem>(item);
        Assert.Equal("call_1", response.ToolCallId);
        Assert.Equal("tool failed", response.Response);
        Assert.False(response.IsSuccess);
        Assert.Equal(842, response.DurationMs);
    }
}
