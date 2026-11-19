namespace BrowsePocket.Blocking;

/// <summary>
/// Reads filter lists in Adblock Plus syntax. Lines it does not understand are skipped, never
/// guessed. A port of the Android FilterParser: both apps must accept and refuse the same lines.
/// </summary>
public static class FilterParser
{
    private static readonly Dictionary<string, ResourceType> TypeOptions = new()
    {
        ["script"] = ResourceType.Script,
        ["image"] = ResourceType.Image,
        ["stylesheet"] = ResourceType.Stylesheet,
        ["css"] = ResourceType.Stylesheet,
        ["xmlhttprequest"] = ResourceType.Xhr,
        ["xhr"] = ResourceType.Xhr,
        ["subdocument"] = ResourceType.Subdocument,
        ["frame"] = ResourceType.Subdocument,
        ["media"] = ResourceType.Media,
        ["font"] = ResourceType.Font,
        ["websocket"] = ResourceType.WebSocket,
        ["ping"] = ResourceType.Ping,
        ["beacon"] = ResourceType.Ping,
        ["other"] = ResourceType.Other,
        ["object"] = ResourceType.Other,
    };

    /// <summary>Procedural and scriptlet selectors that plain CSS cannot express.</summary>
    private static readonly string[] UnsupportedSelector =
    [
        ":has-text(", ":-abp-", ":xpath(", ":matches-", ":style(", ":remove(", "+js(", ":upward(", ":watch-attr(", ":min-text-length(", ":others(",
    ];

    /// <summary>Returns a <see cref="NetworkRule"/>, a <see cref="CosmeticRule"/>, or null for comments and unsupported lines.</summary>
    public static object? ParseLine(string raw)
    {
        var line = raw.Trim();
        if (line.Length == 0 || line[0] == '!' || line[0] == '[') return null;
        // Most lines are network rules with no '#': skip the cosmetic checks for them.
        if (line.Contains('#'))
        {
            if (line.Contains("#?#") || line.Contains("#$#") || line.Contains("#%#") || line.Contains("#@?#") || line.Contains("#@$#")) return null;
            var exceptionAt = line.IndexOf("#@#", StringComparison.Ordinal);
            if (exceptionAt >= 0) return Cosmetic(line[..exceptionAt], line[(exceptionAt + 3)..], true);
            var hideAt = line.IndexOf("##", StringComparison.Ordinal);
            if (hideAt >= 0) return Cosmetic(line[..hideAt], line[(hideAt + 2)..], false);
        }
        return Network(line);
    }

    public static List<object> Parse(IEnumerable<string> lines)
    {
        var result = new List<object>();
        foreach (var line in lines)
        {
            var rule = ParseLine(line);
            if (rule != null) result.Add(rule);
        }
        return result;
    }

    private static CosmeticRule? Cosmetic(string domainText, string selectorText, bool exception)
    {
        var selector = selectorText.Trim();
        // Braces would let a list inject arbitrary CSS; real selectors never need them.
        if (selector.Length == 0 || selector.Contains('{') || selector.Contains('}')) return null;
        foreach (var s in UnsupportedSelector) if (selector.Contains(s, StringComparison.Ordinal)) return null;
        var include = new List<string>();
        var exclude = new List<string>();
        foreach (var part in domainText.Split(','))
        {
            var domain = part.Trim().ToLowerInvariant();
            if (domain.Length == 0) continue;
            if (domain.Contains('*')) return null;
            if (domain.StartsWith('~')) exclude.Add(domain[1..]); else include.Add(domain);
        }
        return new CosmeticRule(include, exclude, selector, exception);
    }

    private static NetworkRule? Network(string line)
    {
        var text = line;
        var exception = text.StartsWith("@@", StringComparison.Ordinal);
        if (exception) text = text[2..];

        var typeMask = 0;
        var negatedTypes = 0;
        bool? thirdParty = null;
        IReadOnlyList<string> include = [];
        IReadOnlyList<string> exclude = [];

        var dollar = text.LastIndexOf('$');
        // A "$" inside a regular expression or a path is not an option marker.
        if (dollar >= 0 && LooksLikeOptions(text[(dollar + 1)..]))
        {
            var options = text[(dollar + 1)..];
            text = text[..dollar];
            var unsupportedTypeOnly = false;
            foreach (var option in options.Split(','))
            {
                var name = option.Trim().ToLowerInvariant();
                switch (name)
                {
                    case "third-party" or "3p":
                        thirdParty = true;
                        break;
                    case "~third-party" or "1p" or "first-party":
                        thirdParty = false;
                        break;
                    case "~first-party":
                        thirdParty = true;
                        break;
                    case var _ when name.StartsWith("domain=", StringComparison.Ordinal) || name.StartsWith("from=", StringComparison.Ordinal):
                        var domains = name.SubstringAfter('=').Split('|').Select(d => d.Trim()).Where(d => d.Length > 0).ToList();
                        if (domains.Any(d => d.Contains('*') || d.Contains('/'))) return null;
                        include = domains.Where(d => !d.StartsWith('~')).ToList();
                        exclude = domains.Where(d => d.StartsWith('~')).Select(d => d[1..]).ToList();
                        break;
                    case "all":
                        typeMask = ResourceTypes.All;
                        break;
                    case "important" or "match-case" or "":
                        break;
                    // Main frames and pop-ups are never blocked here, so a rule for only them does nothing.
                    case "document" or "doc" or "popup":
                        unsupportedTypeOnly = true;
                        break;
                    case "~document" or "~popup":
                        break;
                    case var _ when TypeOptions.TryGetValue(name, out var type):
                        typeMask |= type.Bit();
                        break;
                    case var _ when name.StartsWith('~') && TypeOptions.TryGetValue(name[1..], out var negated):
                        negatedTypes |= negated.Bit();
                        break;
                    default:
                        // csp, redirect, removeparam, badfilter, generichide and friends change meaning
                        // in ways this engine does not implement; applying the rule without them would be wrong.
                        return null;
                }
            }
            if (unsupportedTypeOnly && typeMask == 0) return null;
        }
        var mask = typeMask != 0 ? typeMask & ~negatedTypes
            : negatedTypes != 0 ? ResourceTypes.All & ~negatedTypes
            : ResourceTypes.All;
        if (mask == 0) return null;

        // /…/ is a regular expression in this syntax; those are not supported.
        if (text.Length > 1 && text.StartsWith('/') && text.EndsWith('/')) return null;

        var hostAnchor = false;
        var startAnchor = false;
        var endAnchor = false;
        if (text.StartsWith("||", StringComparison.Ordinal))
        {
            hostAnchor = true;
            text = text[2..];
        }
        else if (text.StartsWith('|'))
        {
            startAnchor = true;
            text = text[1..];
        }
        if (text.EndsWith('|'))
        {
            endAnchor = true;
            text = text[..^1];
        }
        var body = text.ToLowerInvariant();
        // A leading or trailing wildcard cancels the anchor on that side.
        if (body.StartsWith('*'))
        {
            hostAnchor = false;
            startAnchor = false;
        }
        if (body.EndsWith('*')) endAnchor = false;
        var pattern = body.Trim('*');
        // A rule that matches every address is only safe when it is limited to named sites.
        // One pass, no allocations: these checks run for every one of ~100,000 rules at start-up.
        var literal = 0;
        foreach (var c in pattern)
        {
            if (char.IsWhiteSpace(c)) return null;
            if (c is not ('*' or '^')) literal++;
        }
        if (literal < 2 && include.Count == 0) return null;
        return new NetworkRule(pattern, hostAnchor, startAnchor, endAnchor, mask, thirdParty, include, exclude, exception);
    }

    /// <summary>True when the text after a "$" starts with an option name rather than being part of the address.</summary>
    private static bool LooksLikeOptions(string text)
    {
        var first = text.SubstringBefore(',').SubstringBefore('=');
        return first.Length > 0 && first.All(c => char.IsLetterOrDigit(c) || c is '~' or '-' or '_');
    }
}
