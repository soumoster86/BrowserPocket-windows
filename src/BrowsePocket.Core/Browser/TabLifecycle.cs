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
    bool IsPrivate,
    bool KeepActive = false);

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

    /// <summary>
    /// Saving power (on battery, or Windows' energy saver on): a hidden tab is suspended after a minute, so its page
    /// stops running. Nothing is discarded any sooner, since reloading a page costs power too.
    /// </summary>
    public static readonly TimeSpan PowerSaveSuspendAfter = TimeSpan.FromMinutes(1);

    /// <summary>Whether to save power now, from what Windows reports (GetSystemPowerStatus).</summary>
    /// <param name="acLine">0 on battery, 1 plugged in, 255 unknown.</param>
    /// <param name="energySaver">1 while Windows' energy (battery) saver is on.</param>
    public static bool ShouldSavePower(bool chosen, byte acLine, byte energySaver) => chosen && (acLine == 0 || energySaver == 1);

    private static bool IsIdle(TabSnapshot tab) =>
        !tab.Visible && !tab.PlayingAudio && !tab.Loading && !tab.Downloading && !tab.KeepActive;

    public static bool CanSuspend(TabSnapshot tab) => tab.State == TabState.Live && IsIdle(tab);

    public static bool CanDiscard(TabSnapshot tab) => tab.State != TabState.None && !tab.IsPrivate && IsIdle(tab);

    /// <param name="allowDiscard">False when the person turned off freeing memory from idle tabs: tabs may then still be suspended, never discarded.</param>
    public static TabAction Decide(TabSnapshot tab, bool lowMemory, bool allowDiscard = true, bool savePower = false)
    {
        if (allowDiscard && CanDiscard(tab) && tab.HiddenFor >= (lowMemory ? LowMemoryDiscardAfter : DiscardAfter)) return TabAction.Discard;
        var suspendAfter = lowMemory ? LowMemorySuspendAfter : SuspendAfter;
        if (savePower && PowerSaveSuspendAfter < suspendAfter) suspendAfter = PowerSaveSuspendAfter;
        if (CanSuspend(tab) && tab.HiddenFor >= suspendAfter) return TabAction.Suspend;
        return TabAction.Keep;
    }
}
