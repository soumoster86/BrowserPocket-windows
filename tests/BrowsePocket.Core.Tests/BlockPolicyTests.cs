using BrowsePocket.Blocking;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class BlockPolicyTests
{
    [Fact]
    public void The_sites_own_data_calls_are_never_answered_with_a_fake_empty_reply()
    {
        // Netflix: www.netflix.com calling its own player-log endpoint, or a sibling host on the same site.
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "www.netflix.com", "www.netflix.com"));
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "ichnaea-web.netflix.com", "www.netflix.com"));
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "api.example.co.uk", "www.example.co.uk"));
    }

    [Fact]
    public void Third_party_calls_are_still_dropped_and_fail_like_a_network_error()
    {
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "stats.tracker.net", "www.netflix.com"));
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "www.netflix.com.evil.example", "www.netflix.com"));
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(ResourceType.Xhr, "127.0.0.1", "localhost"));
    }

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
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(type, "www.example.com", "www.example.com"));
    }

    [Fact]
    public void An_unknown_kind_is_dropped()
    {
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(null, "www.example.com", "www.example.com"));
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
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(preflight, "logs.netflix.com", "www.netflix.com"));
        Assert.False(BlockPolicy.ShouldAnswerWithEmptyReply(call, "logs.netflix.com", "www.netflix.com"));
        // A tracker on another site is still stopped, preflight and call alike.
        Assert.True(BlockPolicy.ShouldAnswerWithEmptyReply(preflight, "stats.tracker.net", "www.netflix.com"));
    }
}
