using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrowsePocket.Browser;

/// <summary>Small URL helpers, ported from the Android Urls object so both apps parse addresses alike.</summary>
public static class Urls
{
    public static bool IsWeb(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public static string Scheme(string url) => url.SubstringBefore("://", "").ToLowerInvariant();

    /// <summary>Host in lower case, without user info or port; empty when the address has no authority.</summary>
    public static string Host(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i < 0) return "";
        var start = i + 3;
        var end = AuthorityEnd(url, start);
        var authority = url[start..end].SubstringAfterLast('@');
        if (authority.StartsWith('[')) return authority.SubstringBefore(']') + "]";
        return authority.SubstringBefore(':').ToLowerInvariant();
    }

    private static int AuthorityEnd(string url, int start)
    {
        for (var i = start; i < url.Length; i++)
        {
            if (url[i] is '/' or '?' or '#') return i;
        }
        return url.Length;
    }

    /// <summary>scheme + host + port: the key for per-site settings. Empty for non-web addresses.</summary>
    public static string Origin(string url)
    {
        if (!IsWeb(url)) return "";
        var start = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var authority = url[start..AuthorityEnd(url, start)].SubstringAfterLast('@').ToLowerInvariant();
        if (authority.Length == 0) return "";
        var scheme = Scheme(url);
        var trimmed = scheme == "https" && authority.EndsWith(":443", StringComparison.Ordinal) ? authority.RemoveSuffix(":443")
            : scheme == "http" && authority.EndsWith(":80", StringComparison.Ordinal) ? authority.RemoveSuffix(":80")
            : authority;
        return $"{scheme}://{trimmed}";
    }

    private static string PathAndQuery(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i < 0) return "";
        var slash = url.IndexOfAny(['/', '?', '#'], i + 3);
        return slash < 0 ? "" : url[slash..];
    }

    public static string Path(string url)
    {
        var p = PathAndQuery(url).SubstringBefore('#').SubstringBefore('?');
        return p.Length == 0 ? "/" : p;
    }

    public static string? QueryParam(string url, string name)
    {
        var query = PathAndQuery(url).SubstringBefore('#').SubstringAfter('?', "");
        if (query.Length == 0) return null;
        foreach (var pair in query.Split('&'))
        {
            if (pair.SubstringBefore('=') == name) return Decode(pair.SubstringAfter('=', ""));
        }
        return null;
    }

    /// <summary>Form encoding exactly as Java's URLEncoder does it, so search addresses match Android's.</summary>
    public static string Encode(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            var c = (char)b;
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '*' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>Form decoding as Java's URLDecoder; malformed text is returned unchanged.</summary>
    public static string Decode(string text)
    {
        var bytes = new List<byte>(text.Length);
        var sb = new StringBuilder(text.Length);
        void Flush()
        {
            if (bytes.Count == 0) return;
            sb.Append(Encoding.UTF8.GetString(bytes.ToArray()));
            bytes.Clear();
        }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '%')
            {
                if (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2])) return text;
                bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16));
                i += 2;
                continue;
            }
            Flush();
            sb.Append(c == '+' ? ' ' : c);
        }
        Flush();
        return sb.ToString();
    }

    /// <summary>What the address bar shows at rest: the host, without scheme or "www.".</summary>
    public static string DisplayHost(string url) => Host(url).RemovePrefix("www.");

    /// <summary>The address without its scheme, for list rows.</summary>
    public static string Short(string url) => url.SubstringAfter("://").RemovePrefix("www.").TrimEnd('/');
}

/// <summary>Decides whether omnibox text is an address or a search (Android design doc 9.1).</summary>
public static partial class UrlInput
{
    [GeneratedRegex("^[a-zA-Z][a-zA-Z0-9+.-]*://")]
    private static partial Regex SchemeRegex();

    /// <summary>
    /// The address to load when the text is one, or null when it should be searched instead.
    /// https is assumed when no scheme is typed; local names and IP addresses get http.
    /// Only http and https ever load: javascript:, file:, data: and intent: text is searched.
    /// </summary>
    public static string? ToAddress(string raw)
    {
        var input = raw.Trim();
        if (input.Length == 0 || input.Any(char.IsWhiteSpace)) return null;
        if (input.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return "about:blank";
        if (Urls.IsWeb(input)) return Urls.Host(input).Length > 0 ? input : null;
        if (SchemeRegex().IsMatch(input)) return null;

        var authority = input.SubstringBefore('/').SubstringBefore('?').SubstringBefore('#');
        if (authority.Contains('@')) return null;
        string host;
        if (authority.StartsWith('['))
        {
            if (!authority.Contains(']')) return null;
            host = authority.SubstringBefore(']') + "]";
        }
        else
        {
            var port = authority.SubstringAfterLast(':', "");
            if (authority.Contains(':') && (port.Length == 0 || !port.All(char.IsDigit))) return null;
            host = authority.SubstringBefore(':');
            if (!Domains.IsValidHost(host)) return null;
        }
        var local = Domains.IsLocal(host);
        if (!local && !(host.Contains('.') && Domains.HasKnownTld(host))) return null;
        return (local ? "http://" : "https://") + input;
    }

    public static bool IsAddress(string input) => ToAddress(input) != null;

    /// <summary>The page to load for omnibox text: the address itself, or a search with the template.</summary>
    public static string Resolve(string input, string searchTemplate) =>
        ToAddress(input) ?? SearchUrl(searchTemplate, input.Trim());

    public static string SearchUrl(string template, string query) => template.Replace("%s", Urls.Encode(query));

    /// <summary>
    /// The search words when the address is a results page of the engine with the template, so the
    /// address bar can show them instead of the address.
    /// </summary>
    public static string? SearchTerms(string url, string template)
    {
        if (Urls.Host(url).RemovePrefix("www.") != Urls.Host(template).RemovePrefix("www.")) return null;
        if (Urls.Path(url) != Urls.Path(template)) return null;
        var query = template.SubstringAfter('?', "");
        var param = query.Split('&').FirstOrDefault(p => p.SubstringAfter('=', "") == "%s")?.SubstringBefore('=');
        if (param == null) return null;
        var terms = Urls.QueryParam(url, param);
        return string.IsNullOrWhiteSpace(terms) ? null : terms;
    }
}

/// <summary>Ranks history by how often and how recently a page was visited; typed visits count double.</summary>
public static class Frecency
{
    private const double Day = 86_400_000.0;

    public static double Score(int visitCount, int typedCount, long ageMillis)
    {
        var days = Math.Max(ageMillis, 0) / Day;
        var recency = days switch
        {
            < 1 => 100,
            < 4 => 70,
            < 14 => 50,
            < 31 => 30,
            < 90 => 10,
            _ => 3,
        };
        return (visitCount + 2.0 * typedCount) * recency;
    }
}

/// <summary>Search engines (FR-03): the same built-in list as Android, DuckDuckGo first.</summary>
public sealed record SearchEngine(long Id, string Name, string SearchUrl, string? SuggestUrl, bool IsBuiltIn, int Position)
{
    public static readonly IReadOnlyList<SearchEngine> BuiltIn =
    [
        new(1, "DuckDuckGo", "https://duckduckgo.com/?q=%s", "https://duckduckgo.com/ac/?q=%s&type=list", true, 0),
        new(2, "Google", "https://www.google.com/search?q=%s", "https://suggestqueries.google.com/complete/search?client=firefox&q=%s", true, 1),
        new(3, "Bing", "https://www.bing.com/search?q=%s", "https://api.bing.com/osjson.aspx?query=%s", true, 2),
        new(4, "Ecosia", "https://www.ecosia.org/search?q=%s", "https://ac.ecosia.org/autocomplete?q=%s&type=list", true, 3),
        new(5, "Brave Search", "https://search.brave.com/search?q=%s", "https://search.brave.com/api/suggest?q=%s", true, 4),
        new(6, "Startpage", "https://www.startpage.com/sp/search?query=%s", null, true, 5),
    ];

    /// <summary>The engine the user chose, or the first one when nothing is chosen or it was deleted.</summary>
    public static SearchEngine Current(IReadOnlyList<SearchEngine> engines, long id) =>
        engines.FirstOrDefault(e => e.Id == id) ?? engines.FirstOrDefault() ?? BuiltIn[0];

    public static bool IsValidTemplate(string url) =>
        (url.StartsWith("https://", StringComparison.Ordinal) || url.StartsWith("http://", StringComparison.Ordinal)) && url.Contains("%s");
}

/// <summary>Omnibox helpers that need no database: the FTS query and engine suggestion parsing.</summary>
public static partial class Suggestions
{
    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();

    /// <summary>A prefix match per word, at most six words, or null when nothing searchable is left.</summary>
    public static string? FtsQuery(string input)
    {
        var tokens = NonWord().Split(input.ToLowerInvariant()).Where(t => t.Length > 0).Take(6).ToList();
        return tokens.Count == 0 ? null : string.Join(' ', tokens.Select(t => t + "*"));
    }

    /// <summary>Reads an OpenSearch suggestions answer: ["query", ["s1", "s2"]]. At most five.</summary>
    public static List<string> Parse(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement[1].EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText()).Take(5).ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IndexOutOfRangeException)
        {
            return [];
        }
    }
}

/// <summary>Strips known pure-tracking query parameters from web addresses without altering functional parameters.</summary>
public static class TrackingParams
{
    private static readonly HashSet<string> ExactKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "gbraid", "wbraid", "dclid", "msclkid",
        "mc_cid", "mc_eid", "yclid", "_hsenc", "_hsmi", "hsCtaTracking",
        "igshid", "igsh", "vero_id", "oly_enc_id", "oly_anon_id",
        "wickedid", "twclid", "ttclid", "mkt_tok", "s_kwcid",
    };

    public static bool IsTrackingKey(string key) =>
        key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || ExactKeys.Contains(key);

    /// <summary>Returns <paramref name="url"/> unchanged if no tracking parameters are present; otherwise returns the cleaned address.</summary>
    public static string Strip(string url)
    {
        if (!Urls.IsWeb(url)) return url;
        var hash = url.IndexOf('#');
        var withoutFragment = hash < 0 ? url : url[..hash];
        var fragment = hash < 0 ? "" : url[hash..];
        var q = withoutFragment.IndexOf('?');
        if (q < 0) return url;
        var baseUrl = withoutFragment[..q];
        var query = withoutFragment[(q + 1)..];
        if (query.Length == 0) return url;

        var kept = new List<string>();
        var stripped = false;
        foreach (var pair in query.Split('&'))
        {
            if (pair.Length == 0) continue;
            var key = pair.SubstringBefore('=');
            if (IsTrackingKey(key)) stripped = true;
            else kept.Add(pair);
        }
        if (!stripped) return url;
        return kept.Count == 0 ? baseUrl + fragment : $"{baseUrl}?{string.Join('&', kept)}{fragment}";
    }
}
