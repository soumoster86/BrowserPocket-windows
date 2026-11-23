namespace BrowsePocket.Browser;

/// <summary>What a tab's engine is doing (design doc 7.2, NFR-06).</summary>
public enum TabState
{
    /// <summary>No WebView2: a new-tab page, a BrowsePocket page, a restored tab not yet shown, or a discarded one.</summary>
    None,
    /// <summary>WebView2 running.</summary>
    Live,
    /// <summary>WebView2 kept, its renderer frozen with TrySuspendAsync; it wakes when shown.</summary>
    Suspended,
}

/// <summary>What the lifecycle policy wants done with a tab now.</summary>
public enum TabAction { Keep, Suspend, Discard }

/// <summary>Everything the policy looks at, read from one tab at one moment.</summary>
public readonly record struct TabSnapshot(
    TabState State,
    bool Visible,
    TimeSpan HiddenFor,
    bool PlayingAudio,
    bool Loading,
    bool Downloading,
    bool IsPrivate);

/// <summary>
/// Keeps memory in check with many tabs open (NFR-06), the way Chrome's memory saver does, without making a tab you were
/// just using reload. A hidden tab is first suspended (frozen in place: it wakes when shown, with no reload), and only
/// much later discarded to an address-only row, which does reload when you come back. When Windows runs short of
/// memory this happens sooner, but never to a tab used in the last quarter of an hour, and by the caller one tab at a
/// time, the longest unused first. Pure, so it is unit-tested.
/// </summary>
public static class TabLifecycle
{
    public static readonly TimeSpan SuspendAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DiscardAfter = TimeSpan.FromMinutes(30);

    /// <summary>When memory is short: suspend after a minute, discard after a quarter of an hour.</summary>
    public static readonly TimeSpan LowMemorySuspendAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LowMemoryDiscardAfter = TimeSpan.FromMinutes(15);

    /// <summary>Above this share of physical memory in use, hidden tabs are discarded early.</summary>
    public const int HighMemoryLoadPercent = 90;

    /// <param name="allowDiscard">False when the person turned off freeing memory from idle tabs: tabs may then still be suspended, never discarded.</param>
    public static TabAction Decide(TabSnapshot tab, bool lowMemory, bool allowDiscard = true)
    {
        // Nothing to save, or the user is looking at it, or it is busy: leave it alone.
        if (tab.State == TabState.None || tab.Visible || tab.PlayingAudio || tab.Loading || tab.Downloading) return TabAction.Keep;

        // Discarding a private tab would end its InPrivate session (and sign the user out of its
        // sites) when it is the last one, so private tabs are only ever suspended.
        var mayDiscard = !tab.IsPrivate && allowDiscard;
        if (mayDiscard && tab.HiddenFor >= (lowMemory ? LowMemoryDiscardAfter : DiscardAfter)) return TabAction.Discard;
        if (tab.State == TabState.Live && tab.HiddenFor >= (lowMemory ? LowMemorySuspendAfter : SuspendAfter)) return TabAction.Suspend;
        return TabAction.Keep;
    }
}
