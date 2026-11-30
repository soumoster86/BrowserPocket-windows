namespace BrowsePocket.Browser;

/// <summary>A key with Ctrl, Shift and Alt, written the way Windows menus write it: "Ctrl+Shift+T".</summary>
public sealed record KeyChord(bool Ctrl, bool Shift, bool Alt, string Key)
{
    /// <summary>Every key a shortcut can use, by the name it is written with.</summary>
    public static readonly IReadOnlyList<string> KeyNames =
    [
        .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString()),
        .. Enumerable.Range(0, 10).Select(d => d.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        .. Enumerable.Range(1, 12).Select(f => "F" + f),
        "Left", "Right", "Up", "Down", "Home", "End", "PageUp", "PageDown", "Insert", "Delete", "Tab", "Space",
        ",", ".", "/", ";", "'", "[", "]", "\\", "`", "=", "-", "Num+", "Num-", "Num0",
    ];

    /// <summary>Reads "Ctrl+Shift+T" (any case, spaces allowed); null for anything else.</summary>
    public static KeyChord? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Replace(" ", "");
        bool ctrl = false, shift = false, alt = false;
        while (true)
        {
            if (t.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)) { ctrl = true; t = t[5..]; }
            else if (t.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase)) { shift = true; t = t[6..]; }
            else if (t.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase)) { alt = true; t = t[4..]; }
            else break;
        }
        var key = KeyNames.FirstOrDefault(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase));
        return key == null ? null : new KeyChord(ctrl, shift, alt, key);
    }

    public bool IsFunctionKey => Key.Length >= 2 && Key[0] == 'F' && char.IsDigit(Key[1]);

    public override string ToString() => (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + Key;
}

/// <summary>Something BrowsePocket can do: a name, where it belongs, and the keys it has unless the person changes them.</summary>
/// <param name="Keywords">Other words someone might search for in the command palette.</param>
public sealed record CommandInfo(string Id, string Name, string Group, string[] Defaults, string Keywords = "");

/// <summary>
/// The commands, their default keys, and the person's changes (Settings.Shortcuts: a command's id with the keys that
/// replace its defaults; an empty list means no keys).
/// </summary>
public static class Shortcuts
{
    public static readonly IReadOnlyList<CommandInfo> Commands =
    [
        new("newtab", "New tab", "Tabs and windows", ["Ctrl+T"], "open"),
        new("newwindow", "New window", "Tabs and windows", ["Ctrl+N"]),
        new("newprivate", "New private window", "Tabs and windows", ["Ctrl+Shift+N"], "incognito inprivate"),
        new("closetab", "Close tab", "Tabs and windows", ["Ctrl+W", "Ctrl+F4"]),
        new("reopentab", "Reopen closed tab", "Tabs and windows", ["Ctrl+Shift+T"], "undo restore"),
        new("nexttab", "Next tab", "Tabs and windows", ["Ctrl+Tab"]),
        new("prevtab", "Previous tab", "Tabs and windows", ["Ctrl+Shift+Tab"]),
        new("duplicatetab", "Duplicate tab", "Tabs and windows", [], "copy"),
        new("pintab", "Pin or unpin tab", "Tabs and windows", []),
        new("mutetab", "Mute or unmute tab", "Tabs and windows", [], "sound audio"),
        new("tabsearch", "Search tabs", "Tabs and windows", ["Ctrl+Shift+A"], "find"),
        new("verticaltabs", "Tabs on the side or on top", "Tabs and windows", ["Ctrl+Shift+,"], "vertical sidebar"),
        new("split", "Split view", "Tabs and windows", ["Ctrl+Shift+E"], "side by side"),
        new("sessions", "Saved sessions", "Tabs and windows", []),
        new("palette", "Command palette", "Tabs and windows", ["F2", "Ctrl+Shift+P"], "quick commands"),

        new("back", "Back", "Page", ["Alt+Left"]),
        new("forward", "Forward", "Page", ["Alt+Right"]),
        new("reload", "Reload", "Page", ["F5", "Ctrl+R"], "refresh"),
        new("home", "Home", "Page", ["Alt+Home"]),
        new("address", "Go to the address bar", "Page", ["Ctrl+L", "Alt+D", "F6"], "url location"),
        new("find", "Find on page", "Page", ["Ctrl+F"], "search"),
        new("findnext", "Find next", "Page", ["F3"]),
        new("findprev", "Find previous", "Page", ["Shift+F3"]),
        new("bookmark", "Bookmark this page", "Page", ["Ctrl+D"], "star favourite"),
        new("readinglist", "Add to reading list", "Page", []),
        new("reader", "Reader view", "Page", ["F9"], "article"),
        new("readaloud", "Read aloud", "Page", ["Ctrl+Shift+U"], "speak voice"),
        new("screenshot", "Take screenshot", "Page", ["Ctrl+Shift+S"], "capture"),
        new("print", "Print", "Page", ["Ctrl+P"]),
        new("pdf", "Save page as PDF", "Page", []),
        new("copylink", "Copy link", "Page", [], "address url"),
        new("share", "Share", "Page", []),
        new("qr", "Send to your phone (QR code)", "Page", []),
        new("edge", "Open in Microsoft Edge", "Page", []),
        new("zoomin", "Zoom in", "Page", ["Ctrl+=", "Ctrl+Shift+=", "Ctrl+Num+"], "bigger larger"),
        new("zoomout", "Zoom out", "Page", ["Ctrl+-", "Ctrl+Num-"], "smaller"),
        new("zoomreset", "Reset zoom", "Page", ["Ctrl+0", "Ctrl+Num0"], "100%"),
        new("fullscreen", "Full screen", "Page", ["F11"]),

        new("history", "History", "BrowsePocket", ["Ctrl+H"]),
        new("bookmarks", "Bookmarks", "BrowsePocket", ["Ctrl+Shift+O"], "favourites"),
        new("bookmarksbar", "Show or hide the bookmarks bar", "BrowsePocket", ["Ctrl+Shift+B"]),
        new("downloads", "Downloads", "BrowsePocket", ["Ctrl+J"]),
        new("settings", "Settings", "BrowsePocket", ["Ctrl+,"], "options preferences"),
        new("cleardata", "Clear browsing data", "BrowsePocket", ["Ctrl+Shift+Delete"], "delete history cookies cache"),
        new("about", "About BrowsePocket", "BrowsePocket", [], "version help"),
        new("lock", "Lock BrowsePocket", "BrowsePocket", []),
    ];

    /// <summary>Ctrl+1 to Ctrl+8 go to that tab and Ctrl+9 to the last; they can't be changed or given to another command.</summary>
    public static readonly IReadOnlyList<KeyChord> TabNumberKeys =
        [.. Enumerable.Range(1, 9).Select(n => new KeyChord(true, false, false, n.ToString(System.Globalization.CultureInfo.InvariantCulture)))];

    public static CommandInfo? Find(string id) => Commands.FirstOrDefault(c => c.Id == id);

    /// <summary>The keys a command has: the person's own when they changed them, otherwise its defaults.</summary>
    public static IReadOnlyList<KeyChord> For(IReadOnlyDictionary<string, string[]>? changed, string id)
    {
        var keys = changed != null && changed.TryGetValue(id, out var own) ? own : Find(id)?.Defaults ?? [];
        return keys.Select(KeyChord.Parse).Where(k => k != null).Select(k => k!).Distinct().ToList();
    }

    /// <summary>The keys as a menu writes them, "Ctrl+L, Alt+D, F6"; empty when there are none.</summary>
    public static string Text(IReadOnlyDictionary<string, string[]>? changed, string id) => string.Join(", ", For(changed, id));

    /// <summary>Why a key can't be a shortcut, or null when it can.</summary>
    public static string? Problem(KeyChord chord)
    {
        if (!chord.Ctrl && !chord.Alt && !chord.IsFunctionKey)
        {
            return chord.Shift ? "Shift with a key types a character. Add Ctrl or Alt." : "A key on its own would stop you typing it. Add Ctrl or Alt, or use F1 to F12.";
        }
        if (chord.Ctrl && chord.Alt) return "Ctrl+Alt is how some keyboards type characters such as @ or €. Use Ctrl or Alt alone.";
        if (chord is { Ctrl: true, Shift: false, Alt: false } && chord.Key is "C" or "V" or "X" or "A" or "Z" or "Y")
            return $"Ctrl+{chord.Key} is for editing text, so it stays as it is.";
        if (chord is { Alt: true, Ctrl: false, Key: "F4" }) return "Alt+F4 closes the window in Windows.";
        if (chord is { Alt: true, Ctrl: false, Key: "Tab" or "Space" }) return $"Alt+{chord.Key} belongs to Windows.";
        if (TabNumberKeys.Contains(chord)) return $"{chord} goes to a tab by its number.";
        return null;
    }

    /// <summary>The command, other than <paramref name="exceptId"/>, that already uses <paramref name="chord"/>.</summary>
    public static CommandInfo? UsedBy(IReadOnlyDictionary<string, string[]>? changed, KeyChord chord, string? exceptId = null) =>
        Commands.FirstOrDefault(c => c.Id != exceptId && For(changed, c.Id).Contains(chord));

    /// <summary>
    /// Gives <paramref name="id"/> exactly <paramref name="keys"/>, taking each of them away from any other command that
    /// had it. A command left with its defaults is no longer listed as changed.
    /// </summary>
    public static Dictionary<string, string[]> Set(IReadOnlyDictionary<string, string[]>? changed, string id, IReadOnlyList<KeyChord> keys)
    {
        var result = changed?.ToDictionary(p => p.Key, p => p.Value) ?? [];
        foreach (var chord in keys)
        {
            while (UsedBy(result, chord, id) is { } other)
                Store(result, other.Id, For(result, other.Id).Where(k => k != chord).ToList());
        }
        Store(result, id, keys.Distinct().ToList());
        return result;
    }

    /// <summary>Puts a command back to its default keys (taking them from any command they were given to).</summary>
    public static Dictionary<string, string[]> Reset(IReadOnlyDictionary<string, string[]>? changed, string id)
    {
        var defaults = (Find(id)?.Defaults ?? []).Select(KeyChord.Parse).Where(k => k != null).Select(k => k!).ToList();
        return Set(changed, id, defaults);
    }

    private static void Store(Dictionary<string, string[]> changed, string id, IReadOnlyList<KeyChord> keys)
    {
        var defaults = Find(id)?.Defaults.Select(KeyChord.Parse).ToList() ?? [];
        if (keys.SequenceEqual(defaults!)) changed.Remove(id);
        else changed[id] = [.. keys.Select(k => k.ToString())];
    }
}

/// <summary>Finding things in the command palette by what was typed.</summary>
public static class PaletteSearch
{
    /// <summary>
    /// How well <paramref name="text"/> answers <paramref name="query"/>: null when it doesn't. Every typed word has to be in
    /// the text; a word found at the start of the text, or of one of its words, counts most. Initials work too ("nt" finds
    /// "New tab").
    /// </summary>
    public static int? Score(string query, string text, string keywords = "")
    {
        var words = query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        var haystack = text.ToLowerInvariant();
        var extra = keywords.ToLowerInvariant();
        var score = 0;
        var all = true;
        foreach (var word in words)
        {
            var at = haystack.IndexOf(word, StringComparison.Ordinal);
            if (at == 0) score += 100;
            else if (at > 0 && !char.IsLetterOrDigit(haystack[at - 1])) score += 60;
            else if (at > 0) score += 20;
            else if (extra.Contains(word, StringComparison.Ordinal)) score += 30;
            else { all = false; break; }
        }
        if (all) return score - Math.Min(haystack.Length, 60) / 10;
        // Initials: the letters typed start the text's words, in order.
        if (words.Length == 1 && words[0].Length >= 2)
        {
            var initials = string.Concat(haystack.Split([' ', '-', '(', ')', '/'], StringSplitOptions.RemoveEmptyEntries).Select(w => w[0]));
            if (initials.StartsWith(words[0], StringComparison.Ordinal)) return 50;
        }
        return null;
    }
}
