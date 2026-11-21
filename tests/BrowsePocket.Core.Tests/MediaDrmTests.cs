using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class MediaDrmTests
{
    [Theory]
    [InlineData("com.microsoft.playready")]
    [InlineData("com.microsoft.playready.recommendation")]
    [InlineData("com.microsoft.playready.recommendation.3000")]
    [InlineData("com.microsoft.playready.hardware")]
    [InlineData(" COM.Microsoft.PlayReady.recommendation ")]
    public void PlayReady_is_hidden(string keySystem) => Assert.True(MediaDrm.IsHidden(keySystem));

    [Theory]
    [InlineData("com.widevine.alpha")]
    [InlineData("org.w3.clearkey")]
    [InlineData("")]
    [InlineData(null)]
    public void Everything_else_is_offered(string? keySystem) => Assert.False(MediaDrm.IsHidden(keySystem));

    [Fact]
    public void The_page_script_hides_the_same_names()
    {
        Assert.Contains($"'{MediaDrm.HiddenPrefix}'", MediaDrm.PageScript);
        Assert.Contains("NotSupportedError", MediaDrm.PageScript);
    }
}
