using System.Text.Json;

namespace BrowsePocket.Browser;

/// <summary>What an unpacked extension's manifest.json says about it, for the confirmation before it is added (W-05).</summary>
public sealed record ExtensionInfo(
    string Name, string Version, string Description, int ManifestVersion,
    IReadOnlyList<string> Permissions, IReadOnlyList<string> Hosts, bool AllSites, bool HasToolbarAction = false);

/// <summary>
/// Reads an extension's manifest and says, in plain words, what it can do. An extension runs inside every page it
/// matches and can be given a great deal of power, so the person sees this before BrowsePocket adds it and is told
/// when it asks for the most (every website, or something that reaches outside the browser).
/// </summary>
public static class ExtensionManifest
{
    /// <summary>The most a manifest may be: a real one is a few KB; a huge file is not one worth reading.</summary>
    public const int MaxBytes = 512 * 1024;

    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["tabs"] = "See the addresses and titles of your open tabs",
        ["activeTab"] = "Use the page you're on, when you click its button",
        ["history"] = "Read and change your browsing history",
        ["bookmarks"] = "Read and change your bookmarks",
        ["cookies"] = "Read and change cookies",
        ["webRequest"] = "See the requests pages make",
        ["webRequestBlocking"] = "Block or change the requests pages make",
        ["declarativeNetRequest"] = "Block or change requests by rules",
        ["declarativeNetRequestWithHostAccess"] = "Block or change requests by rules",
        ["webNavigation"] = "See which pages you visit",
        ["storage"] = "Save its own settings",
        ["unlimitedStorage"] = "Save a lot of its own data",
        ["downloads"] = "Start and manage downloads",
        ["clipboardRead"] = "Read what you copied",
        ["clipboardWrite"] = "Change what you copied",
        ["nativeMessaging"] = "Talk to programs installed on this PC",
        ["management"] = "Manage your other extensions",
        ["proxy"] = "Control how the browser connects",
        ["privacy"] = "Change privacy settings",
        ["debugger"] = "Take full control of pages (a debugger)",
        ["geolocation"] = "Know your location",
        ["notifications"] = "Show notifications",
        ["scripting"] = "Run code in pages it can reach",
        ["contextMenus"] = "Add items to the right-click menu",
        ["alarms"] = "Run things on a timer",
        ["idle"] = "Know when you're away from the PC",
        ["identity"] = "Sign in to accounts",
        ["offscreen"] = "Run in a hidden page",
        ["sidePanel"] = "Show a side panel",
        ["topSites"] = "See your most visited sites",
        ["browsingData"] = "Clear browsing data",
        ["contentSettings"] = "Change site settings",
        ["pageCapture"] = "Save pages",
        ["tabCapture"] = "Capture what a tab shows and plays",
        ["desktopCapture"] = "Capture your screen",
        ["system.cpu"] = "See details of this PC",
        ["system.memory"] = "See details of this PC",
        ["system.storage"] = "See details of this PC's storage",
    };

    /// <summary>Permissions that reach outside the page or see across everything: shown as a warning.</summary>
    private static readonly HashSet<string> Sensitive = new(StringComparer.Ordinal)
    {
        "nativeMessaging", "history", "cookies", "webRequestBlocking", "management", "proxy", "privacy", "debugger", "desktopCapture",
        "tabCapture", "browsingData", "contentSettings", "clipboardRead", "downloads",
    };

    /// <summary>
    /// The extension's details, or null when this isn't a usable manifest (not JSON, no name, no manifest version, too big).
    /// <paramref name="localise"/> turns "__MSG_name__" into the text from the extension's _locales, or null when unknown.
    /// </summary>
    public static ExtensionInfo? Parse(string json, string fallbackName, Func<string, string?>? localise = null)
    {
        if (json.Length > MaxBytes) return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("manifest_version", out var mv) || mv.ValueKind != JsonValueKind.Number || !mv.TryGetInt32(out var manifestVersion) || manifestVersion is < 2 or > 3) return null;

            string Text(string key)
            {
                if (!root.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.String) return "";
                var text = v.GetString() ?? "";
                if (text.StartsWith("__MSG_", StringComparison.Ordinal) && text.EndsWith("__", StringComparison.Ordinal))
                    text = localise?.Invoke(text[6..^2]) ?? "";
                return Clean(text);
            }

            var name = Text("name");
            if (name.Length == 0) name = Clean(fallbackName);
            if (name.Length == 0) return null;

            var permissions = new List<string>();
            var hosts = new List<string>();
            void Add(string key, List<string> into)
            {
                if (!root.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array) return;
                foreach (var item in list.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 and <= 300 } text) into.Add(text);
            }
            Add("permissions", permissions);
            Add("optional_permissions", permissions);
            Add("host_permissions", hosts);
            Add("optional_host_permissions", hosts);
            // In manifest version 2, addresses are in "permissions"; split them out.
            hosts.AddRange(permissions.Where(LooksLikeHost));
            permissions.RemoveAll(LooksLikeHost);
            // Pages a content script runs on are access too.
            if (root.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            {
                foreach (var script in scripts.EnumerateArray())
                {
                    if (script.ValueKind != JsonValueKind.Object || !script.TryGetProperty("matches", out var matches) || matches.ValueKind != JsonValueKind.Array) continue;
                    foreach (var match in matches.EnumerateArray())
                        if (match.ValueKind == JsonValueKind.String && match.GetString() is { Length: > 0 and <= 300 } m) hosts.Add(m);
                }
            }
            var distinctHosts = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return new ExtensionInfo(name, Text("version"), Text("description"), manifestVersion,
                permissions.Distinct(StringComparer.Ordinal).ToList(), distinctHosts, distinctHosts.Any(IsAllSites),
                new[] { "action", "browser_action", "page_action" }.Any(key =>
                    root.TryGetProperty(key, out var action) && action.ValueKind == JsonValueKind.Object));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Clean(string text) => WebNotifications.Clean(text, 120);

    private static bool LooksLikeHost(string text) =>
        text == "<all_urls>" || text.Contains("://", StringComparison.Ordinal) || text.StartsWith("*.", StringComparison.Ordinal);

    /// <summary>True for a match pattern that covers every website.</summary>
    public static bool IsAllSites(string pattern)
    {
        var p = pattern.Trim();
        return p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*" or "*://*/" or "http://*/" or "https://*/" or "file:///*";
    }

    /// <summary>Plain-words lines for the confirmation, most worrying first.</summary>
    public static IReadOnlyList<string> Describe(ExtensionInfo info)
    {
        var lines = new List<string>();
        if (info.AllSites) lines.Add("Read and change what you see on every website you visit");
        else if (info.Hosts.Count > 0)
            lines.Add("Read and change what you see on: " + string.Join(", ", info.Hosts.Take(5)) + (info.Hosts.Count > 5 ? $" and {info.Hosts.Count - 5} more" : ""));
        var ordered = info.Permissions.OrderByDescending(Sensitive.Contains).ThenBy(p => p, StringComparer.Ordinal);
        foreach (var permission in ordered)
        {
            var words = Words.TryGetValue(permission, out var known) ? known : $"Use “{WebNotifications.Clean(permission, 40)}”";
            if (!lines.Contains(words)) lines.Add(words);
        }
        return lines;
    }

    /// <summary>True when the extension asks for the most: every website, or something that reaches beyond the page.</summary>
    public static bool IsPowerful(ExtensionInfo info) => info.AllSites || info.Permissions.Any(Sensitive.Contains);
}
