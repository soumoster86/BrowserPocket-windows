using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ProtectedVideoTests
{
    [Theory]
    [InlineData("https://www.netflix.com/watch/81705930?trackId=1", "Netflix")]
    [InlineData("https://netflix.com/", "Netflix")]
    [InlineData("https://www.primevideo.com/region/eu/detail/0NOR9X", "Prime Video")]
    [InlineData("https://WWW.DisneyPlus.com/", "Disney+")]
    [InlineData("https://www.hotstar.com/in", "JioHotstar")]
    [InlineData("https://tv.apple.com/show/x", "Apple TV")]
    public void Streaming_sites_are_named(string url, string name) => Assert.Equal(name, ProtectedVideo.SiteName(url));

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=1")]
    [InlineData("https://notnetflix.com/")]                 // a different site that ends in the same letters
    [InlineData("https://netflix.com.evil.example/")]      // the name inside another site's address
    [InlineData("https://www.apple.com/")]                 // Apple, but not Apple TV
    [InlineData("https://www.amazon.com/")]                // shopping, not Prime Video
    [InlineData("about:blank")]
    [InlineData("")]
    public void Other_pages_are_not(string url) => Assert.Null(ProtectedVideo.SiteName(url));

    [Fact]
    public void Edge_link_wraps_web_pages_only()
    {
        Assert.Equal("microsoft-edge:https://www.netflix.com/watch/1", ProtectedVideo.EdgeUri("https://www.netflix.com/watch/1"));
        Assert.Null(ProtectedVideo.EdgeUri("file:///C:/a.html"));
        Assert.Null(ProtectedVideo.EdgeUri("javascript:alert(1)"));
    }
}
