namespace BrowsePocket.Blocking;

/// <summary>What a request is for, as far as filter rules care. Same order as the Android enum.</summary>
public enum ResourceType
{
    Script, Image, Stylesheet, Xhr, Subdocument, Media, Font, WebSocket, Ping, Other,
}

public static class ResourceTypes
{
    public static int Bit(this ResourceType type) => 1 << (int)type;

    public static readonly int All = (1 << Enum.GetValues<ResourceType>().Length) - 1;

    private static readonly Dictionary<string, ResourceType> ByExtension = BuildExtensions();

    private static Dictionary<string, ResourceType> BuildExtensions()
    {
        var map = new Dictionary<string, ResourceType>();
        foreach (var e in new[] { "js", "mjs" }) map[e] = ResourceType.Script;
        map["css"] = ResourceType.Stylesheet;
        foreach (var e in new[] { "png", "jpg", "jpeg", "gif", "webp", "svg", "ico", "avif", "bmp" }) map[e] = ResourceType.Image;
        foreach (var e in new[] { "woff", "woff2", "ttf", "otf", "eot" }) map[e] = ResourceType.Font;
        foreach (var e in new[] { "mp4", "webm", "m3u8", "mp3", "ogg", "m4a", "mov", "m4s" }) map[e] = ResourceType.Media;
        return map;
    }

    /// <summary>
    /// Guesses the type from the file extension and the Accept header. WebView2 reports the real
    /// type for almost every request; this is the fallback for "Other". Null means "could be
    /// anything": such a request matches every type option, which errs on the side of blocking.
    /// </summary>
    public static ResourceType? Infer(string url, string? accept, bool isXhr)
    {
        if (isXhr) return ResourceType.Xhr;
        var path = url.SubstringBefore('#').SubstringBefore('?');
        var lastSegment = path.SubstringAfterLast('/');
        var dot = lastSegment.LastIndexOf('.');
        var extension = dot < 0 ? "" : lastSegment[(dot + 1)..].ToLowerInvariant();
        if (ByExtension.TryGetValue(extension, out var type)) return type;
        if (accept == null) return null;
        if (accept.StartsWith("text/css", StringComparison.Ordinal)) return ResourceType.Stylesheet;
        if (accept.StartsWith("image/", StringComparison.Ordinal)) return ResourceType.Image;
        if (accept.Contains("text/html", StringComparison.Ordinal)) return ResourceType.Subdocument;
        return null;
    }
}

/// <summary>
/// One network rule from the EasyList subset BrowsePocket understands: plain and wildcard patterns,
/// the | and || anchors, the ^ separator, and the options third-party, domain= and resource types.
/// A line-by-line port of the Android NetworkRule.
/// </summary>
public sealed class NetworkRule
{
    public NetworkRule(string pattern, bool hostAnchor, bool startAnchor, bool endAnchor, int typeMask, bool? thirdParty,
        IReadOnlyList<string> includeDomains, IReadOnlyList<string> excludeDomains, bool exception)
    {
        Pattern = pattern;
        HostAnchor = hostAnchor;
        StartAnchor = startAnchor;
        EndAnchor = endAnchor;
        TypeMask = typeMask;
        ThirdParty = thirdParty;
        IncludeDomains = includeDomains;
        ExcludeDomains = excludeDomains;
        Exception = exception;
        _segments = pattern.Split('*');
    }

    /// <summary>Lower case, with anchors and options removed.</summary>
    public string Pattern { get; }
    public bool HostAnchor { get; }
    public bool StartAnchor { get; }
    public bool EndAnchor { get; }
    public int TypeMask { get; }
    /// <summary>True = third-party requests only, false = first-party only, null = both.</summary>
    public bool? ThirdParty { get; }
    public IReadOnlyList<string> IncludeDomains { get; }
    public IReadOnlyList<string> ExcludeDomains { get; }
    public bool Exception { get; }

    private readonly string[] _segments;

    /// <summary>The host of a rule that is exactly "||host^", which a hash lookup can answer.</summary>
    public string? PlainHost
    {
        get
        {
            if (!HostAnchor || EndAnchor || !Pattern.EndsWith('^')) return null;
            var host = Pattern[..^1];
            if (host.Length == 0) return null;
            foreach (var c in host)
            {
                if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-')) return null;
            }
            return host;
        }
    }

    public bool HasDomainLimits => IncludeDomains.Count > 0 || ExcludeDomains.Count > 0;

    /// <summary>Checks the options; the pattern is checked separately by <see cref="Matches"/>.</summary>
    public bool Applies(ResourceType? type, bool isThirdParty, string pageHost)
    {
        if (ThirdParty != null && ThirdParty != isThirdParty) return false;
        if (type != null && (TypeMask & type.Value.Bit()) == 0) return false;
        foreach (var d in ExcludeDomains) if (HostMatches(pageHost, d)) return false;
        if (IncludeDomains.Count > 0)
        {
            var any = false;
            foreach (var d in IncludeDomains) if (HostMatches(pageHost, d)) { any = true; break; }
            if (!any) return false;
        }
        return true;
    }

    /// <summary><paramref name="url"/> must be lower case; hostStart and hostEnd bound its host.</summary>
    public bool Matches(string url, int hostStart, int hostEnd)
    {
        if (Pattern.Length == 0) return true;
        var position = 0;
        for (var index = 0; index < _segments.Length; index++)
        {
            var segment = _segments[index];
            if (segment.Length == 0) continue;
            var first = index == 0;
            var last = index == _segments.Length - 1;
            var mustEndAtEnd = last && EndAnchor;
            var end = -1;
            if (first && StartAnchor)
            {
                end = MatchSegment(url, 0, segment);
                if (mustEndAtEnd && end != url.Length) end = -1;
            }
            else if (first && HostAnchor)
            {
                // "||" matches at the start of the host or after any dot inside it.
                var candidate = hostStart;
                while (candidate >= hostStart && candidate < hostEnd)
                {
                    var found = MatchSegment(url, candidate, segment);
                    if (found >= 0 && (!mustEndAtEnd || found == url.Length)) { end = found; break; }
                    var dot = url.IndexOf('.', candidate);
                    candidate = dot < 0 || dot >= hostEnd ? -1 : dot + 1;
                }
            }
            else
            {
                var candidate = position;
                while (candidate <= url.Length)
                {
                    var found = MatchSegment(url, candidate, segment);
                    if (found >= 0 && (!mustEndAtEnd || found == url.Length)) { end = found; break; }
                    candidate++;
                }
            }
            if (end < 0) return false;
            position = end;
        }
        return true;
    }

    /// <summary>Matches <paramref name="segment"/> at <paramref name="start"/>; returns the index after the match, or -1.</summary>
    private static int MatchSegment(string url, int start, string segment)
    {
        var position = start;
        foreach (var c in segment)
        {
            if (c == '^')
            {
                // The separator also matches the end of the address, taking no characters.
                if (position >= url.Length) continue;
                if (!IsSeparator(url[position])) return -1;
                position++;
            }
            else
            {
                if (position >= url.Length || url[position] != c) return -1;
                position++;
            }
        }
        return position;
    }

    public static bool IsSeparator(char c) =>
        !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.' or '%');

    /// <summary>True when <paramref name="host"/> is <paramref name="domain"/> or one of its subdomains.</summary>
    public static bool HostMatches(string host, string domain) =>
        host == domain || (host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[host.Length - domain.Length - 1] == '.');
}

/// <summary>An element-hiding rule: the selector is hidden on Domains, or everywhere when the list is empty.</summary>
public sealed record CosmeticRule(IReadOnlyList<string> Domains, IReadOnlyList<string> ExcludedDomains, string Selector, bool Exception);
