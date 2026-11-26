namespace BrowsePocket.Data;

// The rows BrowsePocket keeps, with the same names and meanings as the Android Room entities.
// They are also the JSON shapes inside a .browsepocket backup, so property names must not change:
// System.Text.Json writes them in camelCase, exactly as kotlinx.serialization does on Android.

/// <summary>A bookmark or folder; the tree hangs off ParentId, with top-level items at null.</summary>
public sealed record Bookmark(long Id, long? ParentId, bool IsFolder, string Title, string? Url, int Position, long CreatedAt);

/// <summary>One row per address.</summary>
public sealed record HistoryEntry(long Id, string Url, string Title, int VisitCount, int TypedCount, long LastVisit);

/// <summary>A page saved for later; ArchiveFile is an MHTML offline copy named &lt;uuid&gt;.mht.</summary>
public sealed record ReadingItem(long Id, string Url, string Title, string Excerpt = "", string? ArchiveFile = null, long SavedAt = 0, long? ReadAt = null);

/// <summary>Per-site overrides. Null means "use the default"; Origin is scheme + host + port.</summary>
public sealed record SiteSettings(
    string Origin,
    bool? Javascript = null,
    bool? Cookies3p = null,
    bool? Blocking = null,
    // Android only: kept as-is so a Windows backup restored on the phone loses nothing.
    bool? DesktopMode = null,
    // Per cent. On Windows this is the page zoom factor × 100.
    int? TextZoom = null,
    bool? Darkening = null,
    bool? Camera = null,
    bool? Microphone = null,
    bool? Location = null,
    bool? ProtectedMedia = null,
    bool? Popups = null,
    bool? Autoplay = null,
    long UpdatedAt = 0,
    // Windows only: web notifications and clipboard access. Android ignores the extra keys in a backup.
    bool? Notifications = null,
    bool? Clipboard = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDefault => this with { Origin = "", UpdatedAt = 0 } == new SiteSettings("");
}

/// <summary>A new-tab tile the user pinned.</summary>
public sealed record PinnedSite(long Id, string Url, string Title, int Position);

/// <summary>A search engine as stored in a backup; SearchUrl and SuggestUrl carry a %s placeholder.</summary>
public sealed record SearchEngineRow(long Id, string Name, string SearchUrl, string? SuggestUrl, bool IsBuiltIn, int Position);

/// <summary>One preference in a backup: type is boolean, int, long or string.</summary>
public sealed record PreferenceValue(string Type, string Value);
