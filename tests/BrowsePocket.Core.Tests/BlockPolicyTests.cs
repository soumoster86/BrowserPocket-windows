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
}
