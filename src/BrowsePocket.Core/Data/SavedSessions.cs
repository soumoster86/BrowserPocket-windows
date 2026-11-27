using BrowsePocket.Browser;

namespace BrowsePocket.Data;

/// <summary>A set of tabs the person saved under a name, to open again later.</summary>
public sealed record SavedSession(string Name, long SavedAt, List<SessionWindow> Windows);

/// <summary>The file the saved sets are kept in. They are the person's own, like bookmarks: clearing history leaves them.</summary>
public sealed class SavedSessionFile
{
    public List<SavedSession> Sessions { get; set; } = [];
}

/// <summary>The rules for saved sets of tabs. Pure, so they are unit-tested.</summary>
public static class SavedSessions
{
    /// <summary>How many can be kept. A new one past this is refused rather than pushing an old one out.</summary>
    public const int Max = 50;
    public const int MaxNameLength = 60;

    /// <summary>One line without stray spaces; empty when there is nothing to call it.</summary>
    public static string CleanName(string? name)
    {
        var words = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return words.Length > MaxNameLength ? words[..MaxNameLength].TrimEnd() : words;
    }

    /// <summary>
    /// The windows worth keeping: their web pages only (not new tabs or BrowsePocket's own pages), with the selected tab
    /// and the groups still pointing at the right ones. A window left with no page is dropped.
    /// </summary>
    public static List<SessionWindow> Keepable(IEnumerable<SessionWindow> windows)
    {
        var kept = new List<SessionWindow>();
        foreach (var window in windows)
        {
            var pages = window.Tabs.Select((tab, index) => (tab, index)).Where(t => t.tab != null && Urls.IsWeb(t.tab.Url)).ToList();
            if (pages.Count == 0) continue;
            var used = pages.Select(p => p.tab.Group).ToHashSet();
            kept.Add(new SessionWindow
            {
                Tabs = pages.Select(p => p.tab).ToList(),
                Selected = Math.Max(0, pages.FindIndex(p => p.index == window.Selected)),
                Groups = (window.Groups ?? []).Where(g => used.Contains(g.Id)).ToList(),
            });
        }
        return kept;
    }

    public static SavedSession? Find(IEnumerable<SavedSession> list, string name) =>
        list.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>The list with this set first, taking the place of one with the same name; null when the list is full.</summary>
    public static List<SavedSession>? With(IReadOnlyList<SavedSession> list, SavedSession session)
    {
        var others = Without(list, session.Name);
        return others.Count >= Max ? null : [session, .. others];
    }

    public static List<SavedSession> Without(IEnumerable<SavedSession> list, string name) =>
        list.Where(s => !string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();

    /// <summary>A file read from disk with anything unusable (a hand edit) left out.</summary>
    public static List<SavedSession> Usable(SavedSessionFile file) =>
        (file.Sessions ?? [])
            .Where(s => s is { Windows: not null } && CleanName(s.Name).Length > 0)
            .Select(s => s with { Name = CleanName(s.Name), Windows = Keepable(s.Windows.Where(w => w is { Tabs: not null })) })
            .Where(s => s.Windows.Count > 0)
            .ToList();

    /// <summary>"3 tabs" or "7 tabs in 2 windows".</summary>
    public static string Describe(SavedSession session)
    {
        var tabs = session.Windows.Sum(w => w.Tabs.Count);
        var text = tabs == 1 ? "1 tab" : $"{tabs} tabs";
        return session.Windows.Count > 1 ? $"{text} in {session.Windows.Count} windows" : text;
    }
}
