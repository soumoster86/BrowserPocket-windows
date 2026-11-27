using BrowsePocket.Browser;

namespace BrowsePocket.Core.Tests;

public class TabLifecycleTests
{
    [Theory]
    [InlineData(TabState.Live)]
    [InlineData(TabState.Suspended)]
    public void ProtectedTabsStayActiveUnderMemoryPressure(TabState state)
    {
        var tab = Hidden(120, state) with { KeepActive = true };
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(tab, lowMemory: true));
        Assert.False(TabLifecycle.CanSuspend(tab));
        Assert.False(TabLifecycle.CanDiscard(tab));
    }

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
    public void LowMemoryNeverReloadsATabYouJustUsed()
    {
        // The case that made tabs reload on return: memory above the limit used to discard every hidden tab within seconds.
        Assert.NotEqual(TabAction.Discard, TabLifecycle.Decide(Hidden(0.1), lowMemory: true));
        Assert.NotEqual(TabAction.Discard, TabLifecycle.Decide(Hidden(10, TabState.Suspended), lowMemory: true));
        Assert.NotEqual(TabAction.Discard, TabLifecycle.Decide(Hidden(14.9, TabState.Suspended), lowMemory: true));
    }

    [Fact]
    public void LowMemorySuspendsSoonerAndDiscardsAfterAQuarterOfAnHour()
    {
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(0.5), lowMemory: true));
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(2), lowMemory: true));
        Assert.Equal(TabAction.Discard, TabLifecycle.Decide(Hidden(16, TabState.Suspended), lowMemory: true));
        // Not under pressure: the long times apply.
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(2), lowMemory: false));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(16, TabState.Suspended), lowMemory: false));
    }

    [Fact]
    public void WithDiscardingTurnedOffATabIsOnlyEverSuspended()
    {
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(120), lowMemory: true, allowDiscard: false));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(120, TabState.Suspended), lowMemory: true, allowDiscard: false));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(600, TabState.Suspended), lowMemory: false, allowDiscard: false));
    }

    [Fact]
    public void SavingPowerSuspendsSoonerButNeverDiscardsSooner()
    {
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(0.5), lowMemory: false, savePower: true));
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(1.5), lowMemory: false, savePower: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(1.5), lowMemory: false));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(29, TabState.Suspended), lowMemory: false, savePower: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(5) with { PlayingAudio = true }, lowMemory: false, savePower: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(5) with { KeepActive = true }, lowMemory: false, savePower: true));
    }

    [Theory]
    [InlineData(true, 0, 0, true)]     // on battery
    [InlineData(true, 1, 1, true)]     // plugged in, energy saver on
    [InlineData(true, 1, 0, false)]    // plugged in
    [InlineData(true, 255, 0, false)]  // unknown: carry on as usual
    [InlineData(false, 0, 1, false)]   // turned off
    public void PowerIsSavedOnBatteryOrWithEnergySaverWhenChosen(bool chosen, byte acLine, byte saver, bool expected) =>
        Assert.Equal(expected, TabLifecycle.ShouldSavePower(chosen, acLine, saver));

    [Fact]
    public void PrivateTabsAreNeverDiscarded()
    {
        Assert.Equal(TabAction.Suspend, TabLifecycle.Decide(Hidden(2, isPrivate: true), lowMemory: true));
        Assert.Equal(TabAction.Keep, TabLifecycle.Decide(Hidden(120, TabState.Suspended, isPrivate: true), lowMemory: true));
    }
}
