using BrowsePocket.Browser;

namespace BrowsePocket.Core.Tests;

public class TabLifecycleTests
{
    private static TabSnapshot Hidden(double minutes, TabState state = TabState.Live, bool isPrivate = false) =>
        new(state, Visible: false, TimeSpan.FromMinutes(minutes), PlayingAudio: false, Loading: false, Downloading: false, isPrivate);

    [Fact]
    public void HiddenTabsAreSuspendedThenDiscarded()
    {
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(2), lowMemory: false));
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(6), lowMemory: false));
        // Already suspended: nothing more until it is time to discard.
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(10, TabState.Suspended), lowMemory: false));
        Assert.Equal(TabAction.Discard, TabLifecycle.Decide(Hidden(31, TabState.Suspended), lowMemory: false));
    }

    [Fact]
    public void VisibleBusyOrEmptyTabsAreKept()
    {
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(60) with { Visible = true }, lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(60) with { PlayingAudio = true }, lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(60) with { Loading = true }, lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(60) with { Downloading = true }, lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(60, TabState.None), lowMemory: true));
    }

    [Fact]
    public void LowMemoryDiscardsAtOnce()
    {
        Assert.Equal(TabAction.Discard, TabLifecycle.Decide(Hidden(0.1), lowMemory: true));
    }

    [Fact]
    public void PrivateTabsAreNeverDiscarded()
    {
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(0.1, isPrivate: true), lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(120, TabState.Suspended, isPrivate: true), lowMemory: true));
    }
}
