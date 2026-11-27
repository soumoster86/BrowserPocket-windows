using BrowsePocket.Browser;
using BrowsePocket.Data;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class SavedSessionsTests
{
    private static SavedSession Named(string name) =>
        new(name, 1, [new SessionWindow { Tabs = [new SessionTab("https://a.example/", "A")] }]);

    [Theory]
    [InlineData("  Trip   planning \r\n ", "Trip planning")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void Names_are_one_tidy_line(string? given, string expected) => Assert.Equal(expected, SavedSessions.CleanName(given));

    [Fact]
    public void A_long_name_is_cut() => Assert.Equal(SavedSessions.MaxNameLength, SavedSessions.CleanName(new string('x', 200)).Length);

    [Fact]
    public void Only_web_pages_are_kept_and_the_selected_tab_and_groups_follow()
    {
        var window = new SessionWindow
        {
            Tabs =
            [
                new SessionTab("browsepocket://settings", "Settings", "gone"),
                new SessionTab("https://a.example/", "A"),
                new SessionTab("https://b.example/", "B", "work", Pinned: true),
                new SessionTab("", "New tab"),
            ],
            Selected = 2,
            Groups = [new TabGroup("work", "Work", "GREEN"), new TabGroup("gone", "Gone", "RED")],
        };
        var onlyInternal = new SessionWindow { Tabs = [new SessionTab("browsepocket://about", "About")] };

        var kept = Assert.Single(SavedSessions.Keepable([window, onlyInternal]));

        Assert.Equal(["https://a.example/", "https://b.example/"], kept.Tabs.Select(t => t.Url));
        Assert.Equal(1, kept.Selected);
        Assert.True(kept.Tabs[1].Pinned);
        Assert.Equal("work", Assert.Single(kept.Groups).Id);
    }

    [Fact]
    public void A_selected_tab_that_is_left_out_selects_the_first()
    {
        var window = new SessionWindow { Tabs = [new SessionTab("https://a.example/", "A"), new SessionTab("", "New tab")], Selected = 1 };
        Assert.Equal(0, SavedSessions.Keepable([window]).Single().Selected);
    }

    [Fact]
    public void Saving_a_name_again_replaces_it_and_puts_it_first()
    {
        var list = SavedSessions.With([Named("Work"), Named("Home")], Named("home"))!;
        Assert.Equal(["home", "Work"], list.Select(s => s.Name));
    }

    [Fact]
    public void A_full_list_refuses_a_new_name_but_takes_a_replacement()
    {
        var full = Enumerable.Range(1, SavedSessions.Max).Select(i => Named($"Set {i}")).ToList();
        Assert.Null(SavedSessions.With(full, Named("One more")));
        Assert.Equal(SavedSessions.Max, SavedSessions.With(full, Named("Set 7"))!.Count);
    }

    [Fact]
    public void The_file_keeps_sets_and_drops_unusable_entries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-saved-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonStore<SavedSessionFile>(path);
            Assert.True(store.TryLoad(out var empty));
            Assert.Empty(empty.Sessions);

            store.Save(new SavedSessionFile { Sessions = [Named("Work")] });
            Assert.True(store.TryLoad(out var back));
            Assert.Equal("1 tab", SavedSessions.Describe(SavedSessions.Usable(back).Single()));

            File.WriteAllText(path, """{ "sessions": [ null, { "name": "", "windows": [] }, { "name": "No windows" } ] }""");
            Assert.True(store.TryLoad(out var odd));
            Assert.Empty(SavedSessions.Usable(odd));

            File.WriteAllText(path, "{ not json");
            Assert.False(store.TryLoad(out _));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
