using BrowsePocket.Browser;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ShortcutsTests
{
    private static KeyChord K(string text) => KeyChord.Parse(text)!;

    [Theory]
    [InlineData("Ctrl+Shift+T", "Ctrl+Shift+T")]
    [InlineData("shift + ctrl + t", "Ctrl+Shift+T")]
    [InlineData("Alt+Left", "Alt+Left")]
    [InlineData("Ctrl+,", "Ctrl+,")]
    [InlineData("F5", "F5")]
    [InlineData("Ctrl+Num+", "Ctrl+Num+")]
    public void Keys_are_read_and_written_one_way(string text, string written) => Assert.Equal(written, K(text).ToString());

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Win+T")]
    [InlineData("Ctrl+TT")]
    public void Anything_else_is_not_a_key(string text) => Assert.Null(KeyChord.Parse(text));

    [Fact]
    public void Every_default_is_a_valid_key_used_once()
    {
        var seen = new HashSet<KeyChord>();
        foreach (var command in Shortcuts.Commands)
        {
            foreach (var text in command.Defaults)
            {
                var chord = KeyChord.Parse(text);
                Assert.NotNull(chord);
                Assert.True(seen.Add(chord!), $"{text} is used twice");
                Assert.DoesNotContain(chord!, Shortcuts.TabNumberKeys);
            }
        }
        Assert.Equal(Shortcuts.Commands.Count, Shortcuts.Commands.Select(c => c.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("T")]
    [InlineData("Shift+T")]
    [InlineData("Ctrl+Alt+T")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+V")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+3")]
    public void Keys_that_would_get_in_the_way_are_refused(string text) => Assert.NotNull(Shortcuts.Problem(K(text)));

    [Theory]
    [InlineData("F2")]
    [InlineData("Ctrl+Shift+C")]
    [InlineData("Alt+K")]
    [InlineData("Ctrl+Shift+F12")]
    public void Ordinary_shortcuts_are_fine(string text) => Assert.Null(Shortcuts.Problem(K(text)));

    [Fact]
    public void Defaults_apply_until_changed()
    {
        Assert.Equal([K("Ctrl+L"), K("Alt+D"), K("F6")], Shortcuts.For(null, "address"));
        Assert.Equal("Ctrl+L, Alt+D, F6", Shortcuts.Text(null, "address"));
        Assert.Empty(Shortcuts.For(null, "pdf"));
    }

    [Fact]
    public void A_new_key_replaces_the_defaults_and_is_taken_from_its_old_command()
    {
        var changed = Shortcuts.Set(null, "pdf", [K("Ctrl+D")]);
        Assert.Equal([K("Ctrl+D")], Shortcuts.For(changed, "pdf"));
        Assert.Empty(Shortcuts.For(changed, "bookmark"));
        Assert.Equal("pdf", Shortcuts.UsedBy(changed, K("Ctrl+D"))!.Id);
        // A command keeps its other keys when one is taken.
        changed = Shortcuts.Set(changed, "pdf", [K("F6")]);
        Assert.Equal([K("Ctrl+L"), K("Alt+D")], Shortcuts.For(changed, "address"));
    }

    [Fact]
    public void Removing_all_keys_is_remembered_and_reset_brings_the_defaults_back()
    {
        var changed = Shortcuts.Set(null, "closetab", []);
        Assert.Empty(Shortcuts.For(changed, "closetab"));
        Assert.Empty(changed["closetab"]);
        changed = Shortcuts.Reset(changed, "closetab");
        Assert.False(changed.ContainsKey("closetab"));
        Assert.Equal([K("Ctrl+W"), K("Ctrl+F4")], Shortcuts.For(changed, "closetab"));
    }

    [Fact]
    public void Reset_takes_the_default_back_from_another_command()
    {
        var changed = Shortcuts.Set(null, "pdf", [K("Ctrl+P")]);
        changed = Shortcuts.Reset(changed, "print");
        Assert.Equal([K("Ctrl+P")], Shortcuts.For(changed, "print"));
        Assert.Empty(Shortcuts.For(changed, "pdf"));
        Assert.False(changed.ContainsKey("print"));
    }

    [Fact]
    public void Saved_keys_that_no_longer_read_are_skipped() =>
        Assert.Equal([K("F7")], Shortcuts.For(new Dictionary<string, string[]> { ["pdf"] = ["Hyper+Q", "F7"] }, "pdf"));

    [Theory]
    [InlineData("new tab", "New tab")]
    [InlineData("tab", "New tab")]
    [InlineData("nt", "New tab")]
    [InlineData("incognito", "New private window")]
    [InlineData("shot", "Take screenshot")]
    public void The_palette_finds_commands(string query, string name)
    {
        var command = Shortcuts.Commands.First(c => c.Name == name);
        Assert.NotNull(PaletteSearch.Score(query, command.Name, command.Keywords));
    }

    [Fact]
    public void Better_matches_score_higher()
    {
        Assert.True(PaletteSearch.Score("re", "Reload") > PaletteSearch.Score("re", "Bookmark this page (Shared)"));
        Assert.True(PaletteSearch.Score("tab", "Tabs on the side") > PaletteSearch.Score("tab", "Duplicate tab"));
        Assert.Null(PaletteSearch.Score("zebra", "New tab"));
        Assert.Null(PaletteSearch.Score("new zebra", "New tab"));
        Assert.Equal(0, PaletteSearch.Score("  ", "Anything"));
    }
}
