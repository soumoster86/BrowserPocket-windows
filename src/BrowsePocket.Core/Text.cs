namespace BrowsePocket;

/// <summary>The Kotlin string helpers the ported code leans on, with the same semantics.</summary>
internal static class Text
{
    public static string SubstringBefore(this string s, char c, string? missing = null)
    {
        var i = s.IndexOf(c);
        return i < 0 ? missing ?? s : s[..i];
    }

    public static string SubstringBefore(this string s, string d, string? missing = null)
    {
        var i = s.IndexOf(d, StringComparison.Ordinal);
        return i < 0 ? missing ?? s : s[..i];
    }

    public static string SubstringAfter(this string s, char c, string? missing = null)
    {
        var i = s.IndexOf(c);
        return i < 0 ? missing ?? s : s[(i + 1)..];
    }

    public static string SubstringAfter(this string s, string d, string? missing = null)
    {
        var i = s.IndexOf(d, StringComparison.Ordinal);
        return i < 0 ? missing ?? s : s[(i + d.Length)..];
    }

    public static string SubstringAfterLast(this string s, char c, string? missing = null)
    {
        var i = s.LastIndexOf(c);
        return i < 0 ? missing ?? s : s[(i + 1)..];
    }

    public static string SubstringBeforeLast(this string s, char c, string? missing = null)
    {
        var i = s.LastIndexOf(c);
        return i < 0 ? missing ?? s : s[..i];
    }

    public static string RemovePrefix(this string s, string prefix) =>
        s.StartsWith(prefix, StringComparison.Ordinal) ? s[prefix.Length..] : s;

    public static string RemoveSuffix(this string s, string suffix) =>
        s.EndsWith(suffix, StringComparison.Ordinal) ? s[..^suffix.Length] : s;

    public static string Take(this string s, int n) => s.Length <= n ? s : s[..n];
}
