using BrowsePocket.Blocking;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class BlockPolicyTests
{
    [Theory]
    [InlineData("https://www.netflix.com/msl/playapi/cadmium/logblob/?session=fixture", "www.netflix.com")]
    [InlineData("https://logs.netflix.com/msl/playapi/cadmium/logblob/", "www.netflix.com")]
    public void The_netflix_player_log_goes_through(string url, string pageHost) =>
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, url, pageHost));

    [Theory]
    [InlineData("https://stats.example.co.uk/analytics/collect", "www.example.co.uk")]
    [InlineData("https://www.netflix.com/analytics/collect", "www.netflix.com")]
    [InlineData("https://www.netflix.com/msl/playapi/cadmium/logblob/extra", "www.netflix.com")]
    [InlineData("https://www.netflix.com.evil.example/msl/playapi/cadmium/logblob/", "www.netflix.com")]
    [InlineData("https://www.netflix.com/msl/playapi/cadmium/logblob/", "other.example")]
    [InlineData("https://www.netflix.com:8443/msl/playapi/cadmium/logblob/", "www.netflix.com")]
    [InlineData("http://www.netflix.com/msl/playapi/cadmium/logblob/", "www.netflix.com")]
    public void Other_matched_data_requests_are_blocked(string url, string pageHost) =>
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, url, pageHost));

    [Theory]
    [InlineData(ResourceType.Script)]
    [InlineData(ResourceType.Image)]
    [InlineData(ResourceType.Stylesheet)]
    [InlineData(ResourceType.Subdocument)]
    [InlineData(ResourceType.Media)]
    [InlineData(ResourceType.Font)]
    [InlineData(ResourceType.Ping)]
    [InlineData(ResourceType.WebSocket)]
    [InlineData(ResourceType.Other)]
    public void Other_kinds_of_resource_are_dropped_even_from_the_same_site(ResourceType type)
    {
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(type, "https://www.netflix.com/msl/playapi/cadmium/logblob/", "www.netflix.com"));
    }

    [Fact]
    public void An_unknown_kind_is_dropped()
    {
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(null, "https://www.example.com/script", "www.example.com"));
    }

    [Theory]
    [InlineData("OPTIONS")]
    [InlineData("options")]
    public void A_preflight_is_judged_as_the_xhr_it_belongs_to(string method)
    {
        Assert.Equal(ResourceType.Xhr, BlockPolicy.EffectiveType(method, ResourceType.Other));
        Assert.Equal(ResourceType.Xhr, BlockPolicy.EffectiveType(method, null));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public void Other_methods_keep_their_type(string method)
    {
        Assert.Equal(ResourceType.Script, BlockPolicy.EffectiveType(method, ResourceType.Script));
        Assert.Null(BlockPolicy.EffectiveType(method, null));
    }

    [Fact]
    public void The_preflight_of_the_sites_own_call_goes_through_with_the_call()
    {
        // logs.netflix.com is on netflix.com's site: both the OPTIONS preflight and the POST must reach it.
        var preflight = BlockPolicy.EffectiveType("OPTIONS", ResourceType.Other);
        var call = BlockPolicy.EffectiveType("POST", ResourceType.Xhr);
        const string playerLog = "https://logs.netflix.com/msl/playapi/cadmium/logblob/";
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(preflight, playerLog, "www.netflix.com"));
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(call, playerLog, "www.netflix.com"));
        // A tracker on another site is still stopped, preflight and call alike.
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(preflight, "https://stats.tracker.net/", "www.netflix.com"));
    }
}
