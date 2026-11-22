using System.Text;
using System.Text.RegularExpressions;

namespace BrowsePocket.Browser;

/// <summary>
/// Turns a page's text into pieces a voice can speak one after another (FR-23): paragraphs that aren't too long, cut at
/// sentence ends where they are, so a piece is quick to synthesise and "next" and "previous" move by paragraph.
/// </summary>
public static partial class ReadAloudText
{
    /// <summary>The longest piece. Synthesis of one piece has to finish before it plays, so shorter pieces start sooner.</summary>
    public const int MaxPiece = 900;

    /// <summary>The most text read in one go: a very long page is read up to here, and the person is told.</summary>
    public const int MaxTotal = 120_000;

    /// <summary>A line shorter than this is a menu item, a button or a label, not something to read, when text comes from a whole page.</summary>
    public const int MinPageLine = 40;

    public sealed record Prepared(IReadOnlyList<string> Pieces, bool Truncated);

    /// <summary>Pieces from paragraphs already separated (an article's), or from text with lines (a selection).</summary>
    public static Prepared FromParagraphs(IEnumerable<string> paragraphs) => Build(paragraphs, minLength: 1);

    /// <summary>Pieces from a selection or any text where lines are paragraphs.</summary>
    public static Prepared FromText(string text) => Build(Lines(text), minLength: 1);

    /// <summary>Pieces from a whole page's visible text: short lines (menus, buttons) are left out.</summary>
    public static Prepared FromPageText(string text) => Build(Lines(text), MinPageLine);

    private static IEnumerable<string> Lines(string text) => text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries);

    private static Prepared Build(IEnumerable<string> paragraphs, int minLength)
    {
        var pieces = new List<string>();
        var total = 0;
        foreach (var raw in paragraphs)
        {
            var paragraph = Clean(raw);
            if (paragraph.Length < minLength || !HasLetterOrDigit(paragraph)) continue;
            foreach (var piece in Split(paragraph))
            {
                if (total + piece.Length > MaxTotal) return new Prepared(pieces, Truncated: true);
                pieces.Add(piece);
                total += piece.Length;
            }
        }
        return new Prepared(pieces, Truncated: false);
    }

    /// <summary>One line of single spaces: a voice reads tabs, line breaks and runs of spaces as pauses or not at all.</summary>
    public static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsControl(c) && !char.IsWhiteSpace(c)) continue;
            if (char.IsWhiteSpace(c) || c == '­' || c == '​')
            {
                space = builder.Length > 0;
                continue;
            }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static bool HasLetterOrDigit(string text) => text.Any(char.IsLetterOrDigit);

    /// <summary>A paragraph as pieces of at most <see cref="MaxPiece"/> characters, cut at the end of a sentence, else at a space.</summary>
    public static IEnumerable<string> Split(string paragraph)
    {
        var rest = paragraph;
        while (rest.Length > MaxPiece)
        {
            var cut = SentenceCut(rest);
            yield return rest[..cut].Trim();
            rest = rest[cut..].TrimStart();
        }
        if (rest.Length > 0) yield return rest;
    }

    private static int SentenceCut(string text)
    {
        var window = text[..MaxPiece];
        var last = -1;
        foreach (Match m in SentenceEnd().Matches(window)) last = m.Index + m.Length;
        // A sentence end in the first quarter would leave a tiny piece: look for a space nearer the limit instead.
        if (last > MaxPiece / 4) return last;
        var space = window.LastIndexOf(' ');
        return space > MaxPiece / 4 ? space + 1 : MaxPiece;
    }

    [GeneratedRegex(@"[.!?…。！？][""'”’)\]]*\s")]
    private static partial Regex SentenceEnd();
}
