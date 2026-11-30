using System.Text.Json;

namespace BrowsePocket.Data;

/// <summary>
/// The user's preferences. Names match the Android preference keys where the meaning is the same,
/// so a backup carries them across; Windows-only ones would use a "win." prefix.
/// </summary>
public sealed record Settings
{
    public long SearchEngineId { get; init; } = 1;
    public bool SearchSuggestions { get; init; }
    public bool Blocking { get; init; } = true;
    public bool HideCookieBanners { get; init; } = true;
    public bool HttpsOnly { get; init; }
    public bool SafeBrowsing { get; init; } = true;

    /// <summary>Hand every download to Internet Download Manager instead of BrowsePocket's own list (Windows, when IDM is installed).</summary>
    public bool SendDownloadsToIdm { get; init; }

    /// <summary>Offer "Download this video" for videos and audio a page plays (needs IDM).</summary>
    public bool IdmMediaBar { get; init; } = true;

    /// <summary>Show a Home button next to Reload (Windows only).</summary>
    public bool ShowHomeButton { get; init; } = true;

    /// <summary>Where Home goes: an http(s) address, or empty for the new-tab page.</summary>
    public string HomePage { get; init; } = "";

    /// <summary>TOP or BOTTOM: where the address bar and its buttons sit (Windows only).</summary>
    public string AddressBar { get; init; } = "TOP";

    /// <summary>Show the privacy dashboard (blocked ads and trackers, protections) on the new-tab page.</summary>
    public bool ShowPrivacyDashboard { get; init; } = true;

    /// <summary>Count blocked ads and trackers on this PC for the dashboard. Never in private windows.</summary>
    public bool KeepPrivacyStats { get; init; } = true;

    /// <summary>A theme from <c>Themes</c> (the new-tab background and the accent it came with), or NONE.</summary>
    public string ThemePreset { get; init; } = "NONE";

    /// <summary>A picture for the new-tab page, copied into the data folder; empty for none.</summary>
    public string HomeBackgroundImage { get; init; } = "";

    /// <summary>Colour the tab strip and toolbar with the accent instead of plain surfaces.</summary>
    public bool TintedChrome { get; init; }

    /// <summary>Card titles collapsed in Settings, so long sections stay out of the way.</summary>
    public string[] CollapsedSettings { get; init; } = [];

    /// <summary>The web proxy (see <c>ProxySettings</c>); applied when BrowsePocket starts.</summary>
    public BrowsePocket.Browser.ProxySettings Proxy { get; init; } = new();

    /// <summary>Secure DNS (see <c>SecureDnsSettings</c>); applied when BrowsePocket starts. Windows only, never in a backup.</summary>
    public BrowsePocket.Browser.SecureDnsSettings SecureDns { get; init; } = new();

    /// <summary>Let sites show notifications as Windows toasts (each site still has to be allowed). Windows only.</summary>
    public bool WebNotifications { get; init; } = true;

    /// <summary>Allow browser extensions (W-05). Off until chosen; the web engine reads it when BrowsePocket starts.</summary>
    public bool ExtensionsEnabled { get; init; }

    /// <summary>
    /// Open the tabs again next time (Windows only). Off by default: closing the last window closes its tabs and the next
    /// start shows the home page; after a crash or a Windows shutdown BrowsePocket asks whether to restore the tabs.
    /// After a restart BrowsePocket started itself, they come back either way.
    /// </summary>
    public bool ContinueWhereLeftOff { get; init; }

    /// <summary>
    /// Discard tabs that have been idle a long time (and sooner when Windows is short of memory), like Chrome's memory
    /// saver; a discarded tab reloads when you return to it. Off keeps every tab, which may use a lot of memory.
    /// </summary>
    public bool FreeIdleTabMemory { get; init; } = true;

    /// <summary>Pause hidden tabs sooner while the PC runs on battery or Windows' energy saver is on (Windows only).</summary>
    public bool SavePowerOnBattery { get; init; } = true;

    /// <summary>Origins whose tabs stay active in the background on this PC.</summary>
    public string[] KeepActiveSites { get; init; } = [];

    /// <summary>The first-run welcome screens have been seen (or skipped).</summary>
    public bool IntroSeen { get; init; }

    /// <summary>A Windows voice for read aloud (its id), or empty to pick one that speaks the page's language.</summary>
    public string ReadAloudVoice { get; init; } = "";

    /// <summary>How fast read aloud speaks: 0.5 to 2.5, 1 is normal.</summary>
    public double ReadAloudRate { get; init; } = 1.0;

    /// <summary>Show the weather on the new-tab page (off until chosen: it asks Open-Meteo about the place below).</summary>
    public bool ShowWeather { get; init; }

    /// <summary>The place for the weather, found by name in Settings; never taken from the PC's location.</summary>
    public BrowsePocket.Feeds.WeatherPlace? WeatherPlace { get; init; }

    /// <summary>Show temperatures in Fahrenheit (and wind in mph); the default follows the PC's region.</summary>
    public bool WeatherFahrenheit { get; init; } = !System.Globalization.RegionInfo.CurrentRegion.IsMetric;

    /// <summary>Show headlines on the new-tab page (off until chosen: it asks the feeds below).</summary>
    public bool ShowNews { get; init; }

    /// <summary>The https feed addresses to read; empty means the default (BBC News · World).</summary>
    public string[] NewsFeeds { get; init; } = [];

    /// <summary>Show the tabs in a column down the left of the window instead of along the top (Windows only).</summary>
    public bool VerticalTabs { get; init; }

    /// <summary>The side column of tabs shows only their icons.</summary>
    public bool VerticalTabsNarrow { get; init; }

    /// <summary>Keyboard shortcuts the person changed: a command's id (see <c>Shortcuts</c>) and its keys, none for an empty list.</summary>
    public Dictionary<string, string[]> Shortcuts { get; init; } = [];

    /// <summary>The home page's widgets in the order they show (ids from <c>Widgets</c>); empty for the default order.</summary>
    public string[] WidgetOrder { get; init; } = [];

    /// <summary>Show the currency converter on the home page (off until added: it asks Frankfurter for the ECB's rates).</summary>
    public bool ShowCurrency { get; init; }

    /// <summary>The currencies the converter starts with: ISO codes, or empty to follow the PC's region.</summary>
    public string CurrencyFrom { get; init; } = "";
    public string CurrencyTo { get; init; } = "";

    /// <summary>Show this month's calendar on the home page.</summary>
    public bool ShowCalendar { get; init; }

    /// <summary>The calendar's first day of the week: AUTO (the PC's region), MONDAY or SUNDAY.</summary>
    public string CalendarWeekStart { get; init; } = "AUTO";

    /// <summary>Show a sticky note on the home page.</summary>
    public bool ShowNotes { get; init; }

    /// <summary>The sticky note's colour: YELLOW, GREEN, BLUE or PINK.</summary>
    public string NoteColor { get; init; } = "YELLOW";

    /// <summary>Show a tip of the day on the home page.</summary>
    public bool ShowTip { get; init; }

    /// <summary>Show the task list on the home page.</summary>
    public bool ShowTasks { get; init; }

    /// <summary>Keep ticked-off tasks in the list (struck through) instead of hiding them.</summary>
    public bool ShowDoneTasks { get; init; } = true;

    /// <summary>Warn before opening an address made to look like a well-known site (Windows only).</summary>
    public bool LookalikeWarnings { get; init; } = true;
    /// <summary>Strip tracking parameters (utm_*, fbclid, gclid…) from web addresses (Windows only).</summary>
    public bool StripTrackingParams { get; init; } = true;
    public bool Gpc { get; init; } = true;
    /// <summary>Block third-party cookies (FR-15). Same key as Android's block3pCookies.</summary>
    public bool Block3pCookies { get; init; } = true;
    /// <summary>Let WebView2 offer to save passwords (FR-42). Off by default: it is a built-in password store.</summary>
    public bool SavePasswords { get; init; }
    /// <summary>Allow WebView2 developer tools (F12 and Inspect) in release builds.</summary>
    public bool DevToolsEnabled { get; init; }
    public string Theme { get; init; } = "SYSTEM";

    /// <summary>The accent colour: a preset key, "WINDOWS", or "#RRGGBB" (see <c>Accents</c>).</summary>
    public string AccentColor { get; init; } = "ROSE";
    /// <summary>Day, Sepia, Night or Auto (follows the app theme).</summary>
    public string ReaderTheme { get; init; } = "Auto";
    public int ReaderFontSize { get; init; } = 20;
    public bool ReaderSerif { get; init; } = true;
    /// <summary>Ask where to save each download instead of using the Downloads folder.</summary>
    public bool AskWhereToSave { get; init; }
    public bool ClearHistoryOnExit { get; init; }
    public bool ClearCookiesOnExit { get; init; }
    public bool ClearCacheOnExit { get; init; }
    public long LastBackup { get; init; }
    /// <summary>When the bookmarks bar shows (W-06): NEWTAB (new-tab page only), ALWAYS or NEVER. Windows only: "win.bookmarksBar" in a backup.</summary>
    public string BookmarksBar { get; init; } = "NEWTAB";
    /// <summary>The app lock (FR-37). Never part of a backup.</summary>
    public bool AppLock { get; init; }
    /// <summary>HELLO (Windows Hello, with the PIN as the way out when Hello isn't set up) or PIN.</summary>
    public string LockMethod { get; init; } = "HELLO";
    /// <summary>Lock again when Windows locks.</summary>
    public bool LockOnWindowsLock { get; init; } = true;
}

/// <summary>A small JSON file, written atomically so a crash mid-write never leaves it half-written.</summary>
public sealed class JsonStore<T>(string path) where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public T Load() => TryLoad(out var value) ? value : new T();

    /// <summary>
    /// Like <see cref="Load"/>, but says when a file that is there couldn't be read, so a caller keeping the person's own
    /// data doesn't write an empty list over it. A file that doesn't exist yet reads as empty.
    /// </summary>
    public bool TryLoad(out T value)
    {
        value = new T();
        try
        {
            if (File.Exists(path)) value = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
            return true;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Save(T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>The open normal windows and their tabs, for restore after a restart. Private windows are never saved.</summary>
public sealed class Session
{
    public List<SessionWindow> Windows { get; set; } = [];

    /// <summary>Windows from a run that ended unexpectedly, which the person hasn't yet chosen to restore or not.</summary>
    public List<SessionWindow> Unanswered { get; set; } = [];

    /// <summary>BrowsePocket is restarting itself, so <see cref="Windows"/> come back without asking.</summary>
    public bool Resume { get; set; }

    /// <summary>
    /// What start-up does with the saved session: the windows to open straight away, and those to ask about first.
    /// A normal close saves no windows unless the person chose to continue where they left off, so windows found
    /// otherwise were left by a crash or a Windows shutdown.
    /// </summary>
    public (List<SessionWindow> Open, List<SessionWindow> Ask) AtStart(bool continueWhereLeftOff)
    {
        var saved = Windows.Where(w => w.Tabs.Count > 0).ToList();
        var unanswered = Unanswered.Where(w => w.Tabs.Count > 0).ToList();
        return Resume || continueWhereLeftOff ? (saved, unanswered) : ([], [.. unanswered, .. saved]);
    }
}

public sealed class SessionWindow
{
    public List<SessionTab> Tabs { get; set; } = [];
    public int Selected { get; set; }

    /// <summary>The window's tab groups (FR-07); a tab names its group by Id.</summary>
    public List<BrowsePocket.Browser.TabGroup> Groups { get; set; } = [];
}

public sealed record SessionTab(string Url, string Title, string? Group = null, bool Pinned = false);
