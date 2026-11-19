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
/// Keeps memory in check with many tabs open (NFR-06): hidden tabs are suspended after a few
/// minutes, discarded to an address-only row after half an hour, and all discarded at once when
/// Windows runs short of memory. Pure, so it is unit-tested.
/// </summary>
public static class TabLifecycle
{
    public static readonly TimeSpan SuspendAfter = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DiscardAfter = TimeSpan.FromMinutes(30);

    /// <summary>Above this share of physical memory in use, hidden tabs are discarded early.</summary>
    public const int HighMemoryLoadPercent = 90;

    public static TabAction Decide(TabSnapshot tab, bool lowMemory)
    {
        // Nothing to save, or the user is looking at it, or it is busy: leave it alone.
        if (tab.State == TabState.None || tab.Visible || tab.PlayingAudio || tab.Loading || tab.Downloading) return TabAction.Keep;

        // Discarding a private tab would end its InPrivate session (and sign the user out of its
        // sites) when it is the last one, so private tabs are only ever suspended.
        var mayDiscard = !tab.IsPrivate;
        if (mayDiscard && (lowMemory || tab.HiddenFor >= DiscardAfter)) return TabAction.Discard;
        if (tab.State == TabState.Live && (lowMemory || tab.HiddenFor >= SuspendAfter)) return TabAction.Suspend;
        return TabAction.Keep;
    }
}
