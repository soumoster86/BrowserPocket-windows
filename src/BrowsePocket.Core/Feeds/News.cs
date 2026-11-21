using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BrowsePocket.Feeds;

public sealed record NewsItem(string Title, string Url, string Source, DateTimeOffset? Published);

/// <summary>A news feed the person can switch on.</summary>
public sealed record NewsSource(string Name, string Url);

/// <summary>Ready-made feeds (RSS addresses the publishers offer for exactly this).</summary>
public static class NewsSources
{
    public static readonly IReadOnlyList<NewsSource> Presets =
    [
        new("BBC News · World", "https://feeds.bbci.co.uk/news/world/rss.xml"),
        new("BBC News · Technology", "https://feeds.bbci.co.uk/news/technology/rss.xml"),
        new("NPR News", "https://feeds.npr.org/1001/rss.xml"),
        new("The Hindu · National", "https://www.thehindu.com/news/national/feeder/default.rss"),
        new("Times of India · Top stories", "https://timesofindia.indiatimes.com/rssfeedstopstories.cms"),
        new("NDTV · Top stories", "https://feeds.feedburner.com/ndtvnews-top-stories"),
        new("Al Jazeera", "https://www.aljazeera.com/xml/rss/all.xml"),
        new("The New York Times · World", "https://rss.nytimes.com/services/xml/rss/nyt/World.xml"),
        new("The Verge", "https://www.theverge.com/rss/index.xml"),
        new("Ars Technica", "https://feeds.arstechnica.com/arstechnica/index"),
    ];

    /// <summary>What shows when news is on and nothing has been picked yet.</summary>
    public static readonly IReadOnlyList<string> Defaults = [Presets[0].Url];

    public const int MaxFeeds = 8;

    /// <summary>A feed address BrowsePocket will fetch: https, with a host, no sign-in details, no odd characters.</summary>
    public static bool IsAcceptableUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 500) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Host.Contains('.') && !BrowsePocket.Browser.Domains.IsLocal(uri.Host);
    }

    /// <summary>The feeds to fetch: the chosen ones that are acceptable, without repeats, or the defaults.</summary>
    public static IReadOnlyList<string> Effective(IEnumerable<string>? chosen)
    {
        var list = (chosen ?? []).Select(u => u.Trim()).Where(IsAcceptableUrl).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxFeeds).ToList();
        return list.Count > 0 ? list : [.. Defaults];
    }

    public static string NameFor(string url) =>
        Presets.FirstOrDefault(p => p.Url.Equals(url, StringComparison.OrdinalIgnoreCase))?.Name ?? (Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : url);
}

/// <summary>Reads RSS 2.0 and Atom feeds into headlines. Text only: no images, scripts or tracking pixels are ever read.</summary>
public static partial class FeedParser
{
    public const int MaxItemsPerFeed = 20;
    private const int MaxChars = 3_000_000;

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static IReadOnlyList<NewsItem> Parse(string xml, string fallbackSource)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaxChars) return [];
        XDocument document;
        try
        {
            // No DTDs and no outside resources: a feed can't make the app fetch anything or expand entities into a bomb.
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxChars });
            document = XDocument.Load(reader);
        }
        catch (Exception e) when (e is XmlException or InvalidOperationException)
        {
            return [];
        }
        var root = document.Root;
        if (root == null) return [];
        var items = new List<NewsItem>();
        var source = Clean(root.Descendants().FirstOrDefault(e => e.Name.LocalName == "title" && e.Parent == (root.Name.LocalName == "feed" ? root : root.Elements().FirstOrDefault(c => c.Name.LocalName == "channel")))?.Value ?? "");
        if (source.Length == 0 || source.Length > 60) source = fallbackSource;
        foreach (var entry in root.Descendants().Where(e => e.Name.LocalName is "item" or "entry"))
        {
            var title = Clean(Child(entry, "title"));
            var link = LinkOf(entry);
            if (title.Length == 0 || link == null) continue;
            items.Add(new NewsItem(title.Length > 220 ? title[..220].TrimEnd() + "…" : title, link, source, DateOf(entry)));
            if (items.Count == MaxItemsPerFeed) break;
        }
        return items;
    }

    private static string Child(XElement parent, string localName) => parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value ?? "";

    /// <summary>The article's address: an RSS link, or an Atom link whose rel is "alternate" (or missing). Web addresses only.</summary>
    private static string? LinkOf(XElement entry)
    {
        foreach (var link in entry.Elements().Where(e => e.Name.LocalName == "link"))
        {
            var rel = (string?)link.Attribute("rel");
            if (rel != null && rel != "alternate") continue;
            var url = ((string?)link.Attribute("href") ?? link.Value).Trim();
            if (BrowsePocket.Browser.Urls.IsWeb(url) && BrowsePocket.Browser.Urls.Host(url).Length > 0) return url;
        }
        var guid = Child(entry, "guid").Trim();
        return BrowsePocket.Browser.Urls.IsWeb(guid) ? guid : null;
    }

    private static DateTimeOffset? DateOf(XElement entry)
    {
        foreach (var name in new[] { "pubDate", "published", "updated", "date" })
        {
            var text = Child(entry, name).Trim();
            if (text.Length == 0) continue;
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) return date;
        }
        return null;
    }

    /// <summary>Plain one-line text: markup removed, entities decoded, spaces collapsed.</summary>
    public static string Clean(string text) => Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(text, " ")), " ").Trim();
}

public static class NewsMerge
{
    /// <summary>
    /// One list from many feeds: newest first, the same story once, and no single publisher taking
    /// more than <paramref name="perSource"/> of the places.
    /// </summary>
    public static IReadOnlyList<NewsItem> Combine(IEnumerable<IReadOnlyList<NewsItem>> feeds, int total, int perSource)
    {
        var all = feeds.SelectMany(f => f)
            .OrderByDescending(i => i.Published ?? DateTimeOffset.MinValue)
            .ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>();
        var result = new List<NewsItem>();
        foreach (var item in all)
        {
            var key = Key(item);
            if (!seen.Add(key)) continue;
            counts.TryGetValue(item.Source, out var taken);
            if (taken >= perSource) continue;
            counts[item.Source] = taken + 1;
            result.Add(item);
            if (result.Count == total) break;
        }
        return result;
    }

    /// <summary>The same article under a tracking-tagged address, or the same headline, counts once.</summary>
    private static string Key(NewsItem item)
    {
        var url = item.Url.Split('?', '#')[0].TrimEnd('/').ToLowerInvariant();
        return url;
    }

    /// <summary>"3 min ago", "2 h ago", "yesterday", or a short date.</summary>
    public static string Ago(DateTimeOffset? when, DateTimeOffset now)
    {
        if (when is not { } t) return "";
        var age = now - t;
        if (age < TimeSpan.Zero) return "";
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromHours(24)) return $"{(int)age.TotalHours} h ago";
        if (age < TimeSpan.FromHours(48)) return "yesterday";
        return t.ToString("d MMM", CultureInfo.InvariantCulture);
    }
}
