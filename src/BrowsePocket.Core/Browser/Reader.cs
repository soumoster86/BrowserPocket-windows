using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrowsePocket.Browser;

/// <summary>The readable part of a page, as Readability.js found it.</summary>
public sealed record Article(string Title, string Byline, string SiteName, string ContentHtml, IReadOnlyList<string> Paragraphs, string Lang, string Dir);

/// <summary>The Pocket reading themes (FR-22), as CSS colours, the same as Android's ReaderTheme.</summary>
public sealed record ReaderTheme(string Label, string Background, string Text, string Secondary, string Link, string Rule)
{
    public static readonly ReaderTheme Day = new("Day", "#FFFFFF", "#211A1D", "#6E6266", "#9C3A66", "#EADDE1");
    public static readonly ReaderTheme Sepia = new("Sepia", "#F4ECD8", "#4A3B2A", "#7A6650", "#8C3B2E", "#E2D5B8");
    public static readonly ReaderTheme Night = new("Night", "#141113", "#ECDFE3", "#A99CA1", "#FFB0CC", "#3A3135");

    public static readonly IReadOnlyList<ReaderTheme> All = [Day, Sepia, Night];

    /// <summary>"Auto" and unknown names follow the app: Night when it is dark, Day otherwise.</summary>
    public static ReaderTheme Resolve(string name, bool appDark) =>
        All.FirstOrDefault(t => t.Label == name) ?? (appDark ? Night : Day);
}

/// <summary>Runs Readability.js in a page and builds the reader view from its answer. A port of Android's ReaderHtml.</summary>
public static partial class Reader
{
    [GeneratedRegex("^[A-Za-z]{1,8}(-[A-Za-z0-9]{1,8})*$")]
    private static partial Regex Lang();

    private const string Extract = """
        try {
          var a = new Readability(document.cloneNode(true)).parse();
          if (!a || !a.content) return null;
          var d = document.implementation.createHTMLDocument('');
          d.body.innerHTML = a.content;
          var blocks = [];
          d.body.querySelectorAll('h1,h2,h3,h4,h5,h6,p,li,blockquote,pre,figcaption,dt,dd').forEach(function (e) {
            if (e.querySelector('p,li,blockquote,pre')) return;
            var t = (e.textContent || '').replace(/\s+/g, ' ').trim();
            if (t) blocks.push(t);
          });
          if (!blocks.length && a.textContent) blocks = a.textContent.split(/\n\s*\n/).map(function (t) { return t.replace(/\s+/g, ' ').trim(); }).filter(Boolean);
          return JSON.stringify({ title: a.title || '', byline: a.byline || '', siteName: a.siteName || '', content: a.content, paragraphs: blocks, lang: a.lang || '', dir: a.dir || '' });
        } catch (e) { return null; }
        """;

    private static readonly Lazy<string> Script = new(() =>
        "(function(){var module=undefined;\n" + Assets.ReadText("reader/Readability.js") + "\n" + Extract + "})()");

    private static readonly Lazy<string> ReaderableScript = new(() =>
        "(function(){var module=undefined;\n" + Assets.ReadText("reader/Readability-readerable.js") +
        "\ntry{return isProbablyReaderable(document);}catch(e){return false;}})()");

    /// <summary>The script that extracts the article; it returns a JSON string, or null.</summary>
    public static string ExtractScript => Script.Value;

    /// <summary>The script that answers whether the page looks like an article.</summary>
    public static string IsReaderableScript => ReaderableScript.Value;

    /// <summary>
    /// Reads what <see cref="ExtractScript"/> returned through WebView2's ExecuteScriptAsync, which
    /// JSON-encodes the script's value: a JSON string holding the article's JSON, or "null".
    /// </summary>
    public static Article? Parse(string executeScriptResult, string fallbackTitle)
    {
        try
        {
            using var outer = JsonDocument.Parse(executeScriptResult);
            if (outer.RootElement.ValueKind != JsonValueKind.String) return null;
            using var doc = JsonDocument.Parse(outer.RootElement.GetString()!);
            var root = doc.RootElement;
            string Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var content = Get("content");
            if (string.IsNullOrWhiteSpace(content)) return null;
            var paragraphs = root.TryGetProperty("paragraphs", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => !string.IsNullOrWhiteSpace(s)).ToList()
                : [];
            var title = Get("title");
            return new Article(string.IsNullOrWhiteSpace(title) ? fallbackTitle : title, Get("byline"), Get("siteName"), content, paragraphs, Get("lang"), Get("dir"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The reader page. Scripts are off in the view that shows it, and its CSP keeps it that way.</summary>
    public static string BuildHtml(Article article, ReaderTheme theme, int fontSize, bool serif)
    {
        var lang = Lang().IsMatch(article.Lang) ? article.Lang : "";
        var dir = article.Dir.ToLowerInvariant() is "ltr" or "rtl" ? article.Dir.ToLowerInvariant() : "auto";
        var family = serif ? "Georgia, 'Noto Serif', serif" : "'Segoe UI Variable Text', 'Segoe UI', sans-serif";
        var size = Math.Max(fontSize, 16);
        var meta = string.Join(" · ", new[] { article.SiteName, article.Byline }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html");
        if (lang.Length > 0) sb.Append(" lang=\"").Append(lang).Append('"');
        sb.Append(" dir=\"").Append(dir).Append("\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"script-src 'none'; object-src 'none'; frame-src 'none'; form-action 'none'\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<style>");
        sb.Append("html{background:").Append(theme.Background).Append(";}");
        sb.Append("body{margin:0;background:").Append(theme.Background).Append(";color:").Append(theme.Text);
        sb.Append(";font-family:").Append(family).Append(";font-size:").Append(size).Append("px;line-height:1.65;overflow-wrap:break-word;}");
        sb.Append("main{max-width:42em;margin:0 auto;padding:40px 24px 120px;}");
        sb.Append(".meta{color:").Append(theme.Secondary).Append(";font-family:'Segoe UI',sans-serif;font-size:0.8em;margin:0 0 8px;}");
        sb.Append("h1.title{font-size:1.6em;line-height:1.25;margin:0 0 24px;}");
        sb.Append("h1,h2,h3,h4{line-height:1.3;}");
        sb.Append("a{color:").Append(theme.Link).Append(";}");
        sb.Append("img,video,svg{max-width:100%;height:auto;}");
        sb.Append("figure{margin:1.2em 0;}figcaption{color:").Append(theme.Secondary).Append(";font-size:0.85em;}");
        sb.Append("blockquote{margin:1em 0;padding-left:1em;border-left:3px solid ").Append(theme.Rule).Append(";color:").Append(theme.Secondary).Append(";}");
        sb.Append("pre,code{font-family:Consolas,monospace;font-size:0.85em;}pre{overflow-x:auto;padding:12px;border:1px solid ").Append(theme.Rule).Append(";border-radius:8px;}");
        sb.Append("table{display:block;overflow-x:auto;border-collapse:collapse;}td,th{border:1px solid ").Append(theme.Rule).Append(";padding:4px 8px;}");
        sb.Append("hr{border:0;border-top:1px solid ").Append(theme.Rule).Append(";}");
        sb.Append("</style></head><body><main>");
        if (meta.Length > 0) sb.Append("<p class=\"meta\">").Append(Escape(meta)).Append("</p>");
        if (!string.IsNullOrWhiteSpace(article.Title)) sb.Append("<h1 class=\"title\">").Append(Escape(article.Title)).Append("</h1>");
        sb.Append("<article>").Append(article.ContentHtml).Append("</article>");
        sb.Append("</main></body></html>");
        return sb.ToString();
    }

    /// <summary>Escapes text for HTML element content and attribute values.</summary>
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
                '\'' => "&#39;",
                _ => c.ToString(),
            });
        }
        return sb.ToString();
    }
}
