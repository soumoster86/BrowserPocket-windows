using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ReadAloudTextTests
{
    [Fact]
    public void Whitespace_is_cleaned_and_empty_paragraphs_dropped()
    {
        var result = ReadAloudText.FromParagraphs(["  Hello \t  there friend  ", "", "   ", "***", "Second   one."]);
        Assert.Equal(["Hello there friend", "Second one."], result.Pieces);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void A_selection_is_one_piece_per_line()
    {
        Assert.Equal(["First line.", "Second line."], ReadAloudText.FromText("First line.\r\n\r\nSecond line.\n").Pieces);
    }

    [Fact]
    public void Whole_page_text_leaves_out_short_lines_like_menus()
    {
        var text = "Home\nAbout\nSign in\nThis is a proper sentence that belongs to the article and is long enough to read.\nCart (2)";
        Assert.Equal(["This is a proper sentence that belongs to the article and is long enough to read."], ReadAloudText.FromPageText(text).Pieces);
    }

    [Fact]
    public void A_long_paragraph_is_cut_at_sentence_ends()
    {
        var sentence = "This is one sentence that has a fair number of words in it. ";
        var paragraph = string.Concat(Enumerable.Repeat(sentence, 40)).Trim();
        var pieces = ReadAloudText.Split(paragraph).ToList();
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, p => Assert.True(p.Length <= ReadAloudText.MaxPiece));
        Assert.All(pieces, p => Assert.EndsWith(".", p));
        Assert.Equal(paragraph, string.Join(" ", pieces));
    }

    [Fact]
    public void A_long_run_without_punctuation_is_cut_at_a_space_and_loses_nothing()
    {
        var paragraph = string.Join(" ", Enumerable.Range(0, 600).Select(i => "word" + i));
        var pieces = ReadAloudText.Split(paragraph).ToList();
        Assert.All(pieces, p => Assert.True(p.Length <= ReadAloudText.MaxPiece));
        Assert.Equal(paragraph, string.Join(" ", pieces));
    }

    [Fact]
    public void One_unbroken_string_is_still_cut()
    {
        var pieces = ReadAloudText.Split(new string('x', 2500)).ToList();
        Assert.All(pieces, p => Assert.True(p.Length <= ReadAloudText.MaxPiece));
        Assert.Equal(2500, pieces.Sum(p => p.Length));
    }

    [Fact]
    public void A_huge_page_stops_at_the_limit_and_says_so()
    {
        var paragraph = string.Concat(Enumerable.Repeat("A sentence of a reasonable length for reading aloud. ", 12)).Trim();
        var result = ReadAloudText.FromParagraphs(Enumerable.Repeat(paragraph, 400));
        Assert.True(result.Truncated);
        Assert.True(result.Pieces.Sum(p => p.Length) <= ReadAloudText.MaxTotal);
    }

    [Fact]
    public void Nothing_readable_gives_no_pieces()
    {
        Assert.Empty(ReadAloudText.FromText("   \n\n  ").Pieces);
        Assert.Empty(ReadAloudText.FromParagraphs([]).Pieces);
    }
}
