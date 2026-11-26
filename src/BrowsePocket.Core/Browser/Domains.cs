using System.Globalization;

namespace BrowsePocket.Browser;

/// <summary>
/// Host name knowledge the omnibox and the content blocker share, backed by the embedded Mozilla
/// Public Suffix List (both ICANN and private suffixes) plus local-network suffixes.
/// </summary>
public static class Domains
{
    /// <summary>Host endings that only exist on a local network; they load over http and are never "searched".</summary>
    private static readonly string[] LocalSuffixes = [".local", ".lan", ".internal", ".test", ".localhost", ".home.arpa"];

    private sealed class PslData
    {
        public readonly HashSet<string> Tlds = new(StringComparer.Ordinal);
        public readonly HashSet<string> Exact = new(StringComparer.Ordinal);
        public readonly HashSet<string> Wildcards = new(StringComparer.Ordinal);
        public readonly HashSet<string> Exceptions = new(StringComparer.Ordinal);
    }

    private static readonly Lazy<PslData> Psl = new(LoadPsl);

    private static PslData LoadPsl()
    {
        var data = new PslData();
        var idn = new IdnMapping();
        foreach (var raw in Assets.ReadLines("domains/psl.txt"))
        {
            var line = raw.Trim().ToLowerInvariant();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var isException = line.StartsWith('!');
            if (isException) line = line[1..];
            var isWildcard = line.StartsWith("*.", StringComparison.Ordinal);
            if (isWildcard) line = line[2..];

            var ascii = ToAscii(line, idn);
            if (ascii.Length == 0) continue;

            var dot = ascii.LastIndexOf('.');
            var tld = dot < 0 ? ascii : ascii[(dot + 1)..];
            if (tld.Length > 0) data.Tlds.Add(tld);

            if (isException) data.Exceptions.Add(ascii);
            else if (isWildcard) data.Wildcards.Add(ascii);
            else data.Exact.Add(ascii);
        }
        return data;
    }

    private static string ToAscii(string host, IdnMapping? idn = null)
    {
        if (host.All(c => c <= 127)) return host;
        try
        {
            return (idn ?? new IdnMapping()).GetAscii(host).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return host;
        }
    }

    public static bool HasKnownTld(string host)
    {
        var tld = ToAscii(host.SubstringAfterLast('.').ToLowerInvariant());
        return Psl.Value.Tlds.Contains(tld) || tld.StartsWith("xn--", StringComparison.Ordinal);
    }

    public static bool IsIpAddress(string host)
    {
        if (host.StartsWith('[') || host.Count(c => c == ':') > 1) return true;
        var parts = host.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p) <= 255);
    }

    /// <summary>localhost, an IP address, or a name that only resolves on a local network.</summary>
    public static bool IsLocal(string host)
    {
        var lower = host.ToLowerInvariant();
        return lower == "localhost" || IsIpAddress(lower) || LocalSuffixes.Any(s => lower.EndsWith(s, StringComparison.Ordinal));
    }

    /// <summary>Letters, digits and hyphens in dot-separated labels; a single label is allowed (localhost).</summary>
    public static bool IsValidHost(string host)
    {
        if (host.Length == 0 || host.Length > 253) return false;
        return host.Split('.').All(label =>
            label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-' &&
            label.All(c => char.IsLetterOrDigit(c) || c == '-'));
    }

    /// <summary>
    /// The part of a host a person registers: example.co.uk for a.b.example.co.uk, or
    /// someone.github.io for a.someone.github.io. Two requests are first-party to each other when this matches.
    /// </summary>
    public static string Registrable(string host)
    {
        var lower = host.ToLowerInvariant().TrimEnd('.');
        if (lower.Length == 0 || IsIpAddress(lower)) return lower;
        var labels = lower.Split('.');
        if (labels.Length <= 1) return lower;

        var idn = new IdnMapping();
        var asciiLabels = new string[labels.Length];
        for (var i = 0; i < labels.Length; i++) asciiLabels[i] = ToAscii(labels[i], idn);

        var psl = Psl.Value;
        var publicLen = 1; // PSL implicit "*" fallback when no rule matches
        var suffix = "";
        var matched = false;
        for (var k = 1; k <= asciiLabels.Length; k++)
        {
            var prevSuffix = suffix;
            suffix = k == 1 ? asciiLabels[^1] : asciiLabels[^k] + "." + suffix;
            if (psl.Exceptions.Contains(suffix))
            {
                publicLen = k - 1;
                matched = true;
            }
            else if (psl.Exact.Contains(suffix) || (k >= 2 && psl.Wildcards.Contains(prevSuffix)))
            {
                publicLen = k;
                matched = true;
            }
        }
        if (!matched && asciiLabels.Length <= 2) return lower;
        var keep = Math.Min(labels.Length, publicLen + 1);
        return string.Join('.', labels[^keep..]);
    }

    public static bool SameSite(string hostA, string hostB) => Registrable(hostA) == Registrable(hostB);
}
