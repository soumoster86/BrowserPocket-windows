using System.Text;
using System.Text.RegularExpressions;

namespace BrowsePocket.Data;

/// <summary>A bookmark or folder read from, or written to, a bookmarks HTML file. Folders have no Url.</summary>
public sealed record BookmarkNode(string Title, string? Url = null, long AddDate = 0, IReadOnlyList<BookmarkNode>? Children = null, bool Toolbar = false)
{
    public IReadOnlyList<BookmarkNode> Items => Children ?? [];
    public bool IsFolder => Url == null;
}

/// <summary>
/// The "Netscape bookmark file" that Chrome, Firefox, Edge and Safari all import and export (FR-12).
/// A port of the Android BookmarksHtml: reading is forgiving, and only http and https links are kept.
/// </summary>
public static partial class BookmarksHtml
{
    private const int MaxDepth = 64;
    private const int MaxNodes = 100_000;

    [GeneratedRegex(@"<(/?)(dl|h3|a)\b([^>]*)>", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex("""([A-Za-z_:-]+)\s*=\s*("([^"]*)"|'([^']*)'|([^\s>]+))""")]
    private static partial Regex Attribute();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex InnerTag();

    [GeneratedRegex("&(#[0-9]+|#[xX][0-9a-fA-F]+|[a-zA-Z]+);")]
    private static partial Regex Entity();

    [GeneratedRegex(@"[ \t\n\x0B\f\r]+")]
    private static partial Regex Whitespace();

    public static string Export(IEnumerable<BookmarkNode> roots)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n");
        sb.Append("<!-- This is an automatically generated file.\n     It will be read and overwritten.\n     DO NOT EDIT! -->\n");
        sb.Append("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n");
        sb.Append("<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n");
        sb.Append("<DL><p>\n");
        foreach (var root in roots) Write(sb, root, 1);
        sb.Append("</DL><p>\n");
        return sb.ToString();
    }

    private static void Write(StringBuilder sb, BookmarkNode node, int depth)
    {
        var indent = new string(' ', 4 * depth);
        var date = node.AddDate / 1000;
        if (node.IsFolder)
        {
            sb.Append(indent).Append("<DT><H3 ADD_DATE=\"").Append(date).Append('"');
            if (node.Toolbar) sb.Append(" PERSONAL_TOOLBAR_FOLDER=\"true\"");
            sb.Append('>').Append(Escape(node.Title)).Append("</H3>\n");
            sb.Append(indent).Append("<DL><p>\n");
            foreach (var child in node.Items) Write(sb, child, depth + 1);
            sb.Append(indent).Append("</DL><p>\n");
        }
        else
        {
            sb.Append(indent).Append("<DT><A HREF=\"").Append(Escape(node.Url ?? "")).Append("\" ADD_DATE=\"").Append(date).Append("\">");
            sb.Append(Escape(node.Title)).Append("</A>\n");
        }
    }

    private sealed class Draft(string title, string? url, long addDate, bool toolbar)
    {
        public readonly List<Draft> Children = [];
        public BookmarkNode Build() => new(title, url, addDate, Children.Select(c => c.Build()).ToList(), toolbar);
    }

    /// <summary>Reads every folder and link in the file, as a tree.</summary>
    public static List<BookmarkNode> Parse(string html)
    {
        var root = new List<Draft>();
        var stack = new List<List<Draft>> { root };
        Draft? pendingFolder = null;
        var count = 0;
        var position = 0;
        var tag = Tag();
        while (count < MaxNodes)
        {
            var match = tag.Match(html, position);
            if (!match.Success) break;
            position = match.Index + match.Length;
            var closing = match.Groups[1].Value == "/";
            switch (match.Groups[2].Value.ToLowerInvariant())
            {
                case "dl":
                    if (closing)
                    {
                        if (stack.Count > 1) stack.RemoveAt(stack.Count - 1);
                    }
                    else
                    {
                        // The list right after a folder heading holds that folder's contents. The
                        // outermost list, or a stray one, stays at the level it is found at.
                        var folder = pendingFolder;
                        pendingFolder = null;
                        if (folder != null && stack.Count < MaxDepth) stack.Add(folder.Children);
                        else if (stack.Count > 1 || folder != null) stack.Add(stack[^1]);
                    }
                    break;
                case "h3" when !closing:
                {
                    var end = html.IndexOf("</h3", position, StringComparison.OrdinalIgnoreCase);
                    if (end < 0) end = html.Length;
                    var attributes = Attributes(match.Groups[3].Value);
                    var folder = new Draft(TextOf(html[position..end]), null, Date(attributes.GetValueOrDefault("add_date")),
                        string.Equals(attributes.GetValueOrDefault("personal_toolbar_folder"), "true", StringComparison.OrdinalIgnoreCase));
                    stack[^1].Add(folder);
                    pendingFolder = folder;
                    count++;
                    position = end;
                    break;
                }
                case "a" when !closing:
                {
                    var end = html.IndexOf("</a", position, StringComparison.OrdinalIgnoreCase);
                    if (end < 0) end = html.Length;
                    var attributes = Attributes(match.Groups[3].Value);
                    var href = Unescape(attributes.GetValueOrDefault("href") ?? "").Trim();
                    if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        var title = TextOf(html[position..end]);
                        stack[^1].Add(new Draft(string.IsNullOrWhiteSpace(title) ? href : title, href, Date(attributes.GetValueOrDefault("add_date")), false));
                        count++;
                    }
                    pendingFolder = null;
                    position = end;
                    break;
                }
            }
        }
        return root.Select(d => d.Build()).ToList();
    }

    private static Dictionary<string, string> Attributes(string text)
    {
        var map = new Dictionary<string, string>();
        foreach (Match m in Attribute().Matches(text))
        {
            var value = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : m.Groups[5].Value;
            map[m.Groups[1].Value.ToLowerInvariant()] = value;
        }
        return map;
    }

    private static string TextOf(string html) =>
        Whitespace().Replace(Unescape(InnerTag().Replace(html, "")), " ").Trim().Take(2_000);

    /// <summary>ADD_DATE is in seconds; some exporters write microseconds.</summary>
    private static long Date(string? value)
    {
        if (!long.TryParse(value?.Trim(), out var number)) return 0;
        return number switch
        {
            <= 0 => 0,
            > 100_000_000_000_000 => number / 1000,
            > 100_000_000_000 => number,
            _ => number * 1000,
        };
    }

    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                _ => c.ToString(),
            });
        }
        return sb.ToString();
    }

    public static string Unescape(string text) => Entity().Replace(text, m =>
    {
        var name = m.Groups[1].Value;
        string? result;
        if (name.StartsWith("#x") || name.StartsWith("#X"))
            result = int.TryParse(name[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex) ? CodePoint(hex) : null;
        else if (name.StartsWith('#'))
            result = int.TryParse(name[1..], out var dec) ? CodePoint(dec) : null;
        else
            result = name.ToLowerInvariant() switch
            {
                "amp" => "&",
                "lt" => "<",
                "gt" => ">",
                "quot" => "\"",
                "apos" => "'",
                "nbsp" => " ",
                _ => null,
            };
        return result ?? m.Value;
    });

    private static string? CodePoint(int value) =>
        value is >= 1 and <= 0x10FFFF && value is not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(value) : null;
}
