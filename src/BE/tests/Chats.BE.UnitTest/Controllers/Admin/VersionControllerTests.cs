using Chats.BE.Controllers.Admin.GlobalConfigs;

namespace Chats.BE.UnitTest.Controllers.Admin;

public class VersionControllerTests
{
    [Theory]
    [InlineData("v1.19.0", "1.18.0.818", true)]
    [InlineData("v1.19.0", "1.19.0", false)]
    [InlineData("v1.19.0", "1.19.0.0", false)]
    [InlineData("1.17.2.812", "1.18.0.818", false)]
    [InlineData("v1.18.1", "1.18.0.818", true)]
    [InlineData("v1.20.0-rc.1", "1.19.0", true)]
    [InlineData("v1.20.0", "v1.20.0-rc.1", true)]
    [InlineData("v1.20.0-rc.2", "v1.20.0-rc.1", true)]
    [InlineData("v1.20.0-rc.1", "v1.20.0-rc.1", false)]
    [InlineData("v1.20.0-rc.1", "v1.20.0-rc.2", false)]
    [InlineData("v1.20.0-rc.10", "v1.20.0-rc.2", true)]
    [InlineData("v1.19.0", "v1.19.0+build.42", false)]
    public void TryIsNewVersionAvailable_ShouldCompareSemanticVersions(
        string latestTagName,
        string currentVersion,
        bool expected)
    {
        bool parsed = VersionController.TryIsNewVersionAvailable(latestTagName, currentVersion, out bool hasNewVersion);

        Assert.True(parsed);
        Assert.Equal(expected, hasNewVersion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-version")]
    [InlineData("v1.19")]
    [InlineData("v1.19.0-")]
    public void TryIsNewVersionAvailable_ShouldRejectInvalidVersions(string? latestTagName)
    {
        bool parsed = VersionController.TryIsNewVersionAvailable(latestTagName, "1.19.0", out bool hasNewVersion);

        Assert.False(parsed);
        Assert.False(hasNewVersion);
    }

    [Theory]
    [InlineData("v1.19.0", "1.19.0")]
    [InlineData(" 1.19.0+build.42 ", "1.19.0")]
    [InlineData("V1.20.0-rc.1", "1.20.0-rc.1")]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    public void NormalizeCurrentVersion_ShouldRemovePrefixAndMetadata(string? input, string? expected)
    {
        Assert.Equal(expected, VersionController.NormalizeCurrentVersion(input));
    }
}
