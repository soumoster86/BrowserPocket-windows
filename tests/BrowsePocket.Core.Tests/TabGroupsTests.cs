using BrowsePocket.Browser;
using BrowsePocket.Data;
using BrowsePocket.Ui;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class TabGroupsTests
{
    [Fact]
    public void Every_colour_carries_white_text_and_they_are_distinct()
    {
        foreach (var colour in TabGroupColours.Presets)
            Assert.True(Accents.Contrast(TabGroupColours.Colour(colour.Key), new Rgb(255, 255, 255)) >= 4.5, colour.Name);
        Assert.Equal(TabGroupColours.Presets.Count, TabGroupColours.Presets.Select(c => TabGroupColours.Colour(c.Key)).Distinct().Count());
    }

    [Theory]
    [InlineData("green", "GREEN")]
    [InlineData(" Red ", "RED")]
    [InlineData("magenta", "BLUE")]
    [InlineData(null, "BLUE")]
    public void Colours_are_normalised(string? input, string expected) => Assert.Equal(expected, TabGroupColours.Normalize(input));

    [Fact]
    public void A_new_group_takes_a_colour_no_group_uses()
    {
        Assert.Equal("BLUE", TabGroupColours.Next([]));
        Assert.Equal("GREEN", TabGroupColours.Next(["BLUE", "RED"]));
        // All eight in use: round again rather than run out.
        Assert.Contains(TabGroupColours.Next(TabGroupColours.Presets.Select(p => p.Key)), TabGroupColours.Presets.Select(p => p.Key));
    }

    [Theory]
    [InlineData("  Work   stuff ", "Work stuff")]
    [InlineData("", "Group")]
    [InlineData(null, "Group")]
    [InlineData("A very long group name that cannot fit a tab", "A very long group name th")]
    public void Names_fit_a_tab(string? input, string expected)
    {
        var clean = TabGroupLayout.CleanName(input);
        Assert.True(clean.Length <= TabGroupLayout.MaxNameLength);
        Assert.StartsWith(expected[..Math.Min(expected.Length, 20)], clean);
    }

    [Fact]
    public void A_tab_joining_a_group_goes_after_the_groups_last_tab()
    {
        // strip: A, x, B, y, B (A and B are groups). Tab 1 (x) joins B: with x out it's [A, B, y, B], B's last is at 3, so x goes in at 4.
        string?[] strip = ["A", null, "B", null, "B"];
        Assert.Equal(4, TabGroupLayout.InsertIndex(strip, 1, "B"));
    }

    [Fact]
    public void Insert_index_counts_after_the_tab_is_taken_out()
    {
        // strip: g1, plain, g1 ; the plain tab (index 1) joins g1: out -> [g1, g1], so it goes in at 2
        Assert.Equal(2, TabGroupLayout.InsertIndex(["g1", null, "g1"], 1, "g1"));
        // Already inside the group's span after removal: stays put
        Assert.Equal(1, TabGroupLayout.InsertIndex(["g1", null], 1, "g1"));
        // A first member: nothing to join, so it stays
        Assert.Equal(2, TabGroupLayout.InsertIndex([null, "x", null], 2, "new"));
        // The tab at the front joins a group at the back
        Assert.Equal(2, TabGroupLayout.InsertIndex([null, "g", "g"], 0, "g"));
    }

    [Fact]
    public void Only_the_first_tab_of_each_group_shows_the_name()
    {
        Assert.Equal([false, true, false, true, false, false], TabGroupLayout.FirstOfGroup([null, "a", "a", "b", null, null]));
        Assert.Equal([true, true, false], TabGroupLayout.FirstOfGroup(["a", "b", "a"]));
    }

    [Fact]
    public void A_restored_session_is_made_safe()
    {
        var saved = new[]
        {
            new TabGroup("g1", "  Work ", "green"), new TabGroup("g1", "Duplicate", "red"), new TabGroup("", "No id", "red"),
            new TabGroup("g2", "", "nope"),
        };
        var (groups, tabs) = TabGroupLayout.Restore(saved, ["g1", "g2", "ghost", null]);
        Assert.Equal(["g1", "g2"], groups.Select(g => g.Id));
        Assert.Equal("Work", groups[0].Name);
        Assert.Equal("GREEN", groups[0].Colour);
        Assert.Equal("Group", groups[1].Name);
        Assert.Equal("BLUE", groups[1].Colour);
        Assert.Equal(["g1", "g2", null, null], tabs);
    }

    [Fact]
    public void Groups_survive_the_session_file_and_an_old_file_still_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"bp-session-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonStore<Session>(path);
            store.Save(new Session
            {
                Windows =
                [
                    new SessionWindow
                    {
                        Tabs = [new SessionTab("https://a.example/", "A", "g1", Pinned: true), new SessionTab("https://b.example/", "B")],
                        Groups = [new TabGroup("g1", "Work", "GREEN", Collapsed: true)],
                    },
                ],
            });
            var back = store.Load().Windows.Single();
            Assert.Equal("g1", back.Tabs[0].Group);
            Assert.True(back.Tabs[0].Pinned);
            Assert.Null(back.Tabs[1].Group);
            Assert.False(back.Tabs[1].Pinned);
            Assert.Equal(new TabGroup("g1", "Work", "GREEN", Collapsed: true), back.Groups.Single());

            // A session saved before groups/pinning existed: no "groups", no "group", no "pinned", no "collapsed".
            File.WriteAllText(path, """{ "windows": [ { "tabs": [ { "url": "https://a.example/", "title": "A" } ], "selected": 0 } ] }""");
            var old = store.Load().Windows.Single();
            Assert.Null(old.Tabs[0].Group);
            Assert.False(old.Tabs[0].Pinned);
            Assert.Empty(old.Groups);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
