using BrowsePocket.Data;

namespace BrowsePocket.Browser;

public enum SuggestionKind { Tab, Bookmark, History, Search, Address }

/// <summary>One row in the address bar's drop-down.</summary>
public sealed record Suggestion(SuggestionKind Kind, string Title, string Url = "", object? Tab = null)
{
    public string Detail => Kind switch
    {
        SuggestionKind.Tab => "Switch to tab · " + Urls.Short(Url),
        SuggestionKind.Search => "Search",
        _ => Urls.Short(Url),
    };

    public string Glyph => Kind switch
    {
        SuggestionKind.Tab => "",
        SuggestionKind.Bookmark => "",
        SuggestionKind.History => "",
        SuggestionKind.Address => "",
        _ => "",
    };

    public override string ToString() => Title;
}

/// <summary>An open tab, as the suggester sees it.</summary>
public sealed record OpenTab(string Title, string Url, bool IsPrivate, object Handle);

/// <summary>
/// Builds the omnibox's suggestion list (Android design doc 9.1). Open tabs, bookmarks and history
/// come from this PC on every keystroke; the search engine is only asked when the user turned that
/// on, and never for text that looks like an address.
/// </summary>
public sealed class OmniboxSuggester(HistoryStore history, BookmarkStore bookmarks)
{
    private const int MaxTabs = 2;
    private const int MaxBookmarks = 3;
    private const int MaxHistory = 5;

    public List<Suggestion> Local(string input, IEnumerable<OpenTab> tabs, object? currentTab)
    {
        var text = input.Trim();
        if (text.Length == 0) return [];
        var seen = new HashSet<string>();
        var result = new List<Suggestion>();

        // What Enter would do comes first, so the list never hides it.
        var address = UrlInput.ToAddress(text);
        if (address != null && seen.Add(address)) result.Add(new Suggestion(SuggestionKind.Address, address, address));

        foreach (var tab in tabs.Where(t => !t.IsPrivate && t.Url.Length > 0 && !Equals(t.Handle, currentTab))
                     .Where(t => t.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || t.Url.Contains(text, StringComparison.OrdinalIgnoreCase))
                     .Take(MaxTabs))
        {
            if (seen.Add(tab.Url)) result.Add(new Suggestion(SuggestionKind.Tab, string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title, tab.Url, tab.Handle));
        }

        foreach (var b in bookmarks.Search(text, MaxBookmarks * 2).Where(b => b.Url != null && seen.Add(b.Url)).Take(MaxBookmarks))
            result.Add(new Suggestion(SuggestionKind.Bookmark, b.Title, b.Url!));

        foreach (var h in history.Suggest(text, MaxHistory * 2).Where(h => seen.Add(h.Url)).Take(MaxHistory))
            result.Add(new Suggestion(SuggestionKind.History, string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title, h.Url));

        return result;
    }

    /// <summary>Asks the engine for completions. Nothing when it has no suggest address, the text is an address, or the call fails.</summary>
    public static async Task<List<string>> RemoteAsync(HttpClient http, string input, SearchEngine engine, CancellationToken cancel)
    {
        var text = input.Trim();
        if (text.Length == 0 || engine.SuggestUrl == null || UrlInput.IsAddress(text)) return [];
        try
        {
            var body = await http.GetStringAsync(engine.SuggestUrl.Replace("%s", Urls.Encode(text)), cancel);
            return Suggestions.Parse(body);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return [];
        }
    }
}
