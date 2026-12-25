using Chats.BE.Controllers.Api.OpenAICompatible;
using Chats.DB;
using Xunit;

namespace Chats.BE.UnitTest.Controllers.Api.OpenAICompatible;

public class OpenAIImageControllerTests
{
    [Theory]
    [InlineData("low", ReasoningEfforts.Low)]
    [InlineData("medium", ReasoningEfforts.Medium)]
    [InlineData("high", ReasoningEfforts.High)]
    [InlineData("xhigh", ReasoningEfforts.XHigh)]
    [InlineData("max", ReasoningEfforts.Max)]
    [InlineData("XHIGH", ReasoningEfforts.XHigh)]
    [InlineData(" max ", ReasoningEfforts.Max)]
    [InlineData("auto", null)]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("unknown", null)]
    public void ParseQualityToEffort_ShouldMapQualityValues(string? quality, string? expected)
    {
        Assert.Equal(expected, OpenAIImageController.ParseQualityToEffort(quality));
    }
}
