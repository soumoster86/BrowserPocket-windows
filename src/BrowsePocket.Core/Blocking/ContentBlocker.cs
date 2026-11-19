namespace BrowsePocket.Blocking;

/// <summary>One downloadable filter list (the Android filter_lists table).</summary>
public sealed record FilterList(long Id, string Name, string Url, bool Enabled = true, string? ETag = null, long LastUpdated = 0, int RuleCount = 0)
{
    public static readonly IReadOnlyList<FilterList> Defaults =
    [
        new(1, "EasyList", "https://easylist.to/easylist/easylist.txt"),
        new(2, "EasyPrivacy", "https://easylist.to/easylist/easyprivacy.txt"),
    ];
}

/// <summary>
/// Answers "should this request be dropped?" for every tab. The rule index is built off the UI
/// thread and swapped in whole, so lookups in WebView2's request handler never wait on a lock.
/// </summary>
public sealed class ContentBlocker(string directory)
{
    private volatile RuleIndex _index = RuleIndex.Empty;

    public RuleIndex Index => _index;

    public int RuleCount => _index.NetworkRuleCount + _index.CosmeticRuleCount;

    /// <summary>Where the weekly update stores each downloaded list.</summary>
    public string FileFor(FilterList list)
    {
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{list.Id}.txt");
    }

    /// <summary>
    /// Rebuilds the index from the starter list shipped in the app plus every enabled list that has
    /// been downloaded. Returns the rule count per list id.
    /// </summary>
    public async Task<Dictionary<long, int>> LoadAsync(IEnumerable<FilterList> lists)
    {
        // Lists are parsed in parallel (most of the load time), then added to the index in a fixed order.
        var starter = Task.Run(() => FilterParser.Parse(Assets.ReadLines("filters/starter.txt")));
        var parsed = lists.Where(l => l.Enabled).Select(list => (list.Id, Rules: Task.Run(() =>
        {
            var file = FileFor(list);
            if (!File.Exists(file)) return null;
            try
            {
                return FilterParser.Parse(File.ReadLines(file));
            }
            catch (IOException)
            {
                // A damaged list is skipped; the next weekly update replaces it.
                return null;
            }
        }))).ToList();
        var starterRules = await starter.ConfigureAwait(false);
        await Task.WhenAll(parsed.Select(p => p.Rules)).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var builder = new RuleIndex.Builder();
            var counts = new Dictionary<long, int>();
            builder.Add(starterRules, keepGenericCosmetic: true);
            foreach (var (id, task) in parsed)
            {
                if (task.Result is not { } rules) continue;
                builder.Add(rules, keepGenericCosmetic: false);
                counts[id] = rules.Count;
            }
            _index = builder.Build();
            return counts;
        }).ConfigureAwait(false);
    }

    public bool ShouldBlock(string url, string pageHost, ResourceType? type) => _index.ShouldBlock(url, pageHost, type);

    /// <summary>The CSS for a page on <paramref name="host"/>: ad slots, plus cookie banners when asked.</summary>
    public string CssFor(string host, bool hideCookieBanners)
    {
        var css = _index.CosmeticCss(host) ?? "";
        return hideCookieBanners ? css + CookieBanners.Css : css;
    }
}
