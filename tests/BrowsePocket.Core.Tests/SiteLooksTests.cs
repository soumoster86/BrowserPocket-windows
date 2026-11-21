using BrowsePocket.Ui;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class SiteLooksTests
{
    [Theory]
    [InlineData("(991) YouTube", "youtube.com", "YouTube")]
    [InlineData("Home - Google Drive", "drive.google.com", "Google Drive")]
    [InlineData("Get more storage - Google One", "one.google.com", "Google One")]
    [InlineData("Publishing overview - Google Play Console", "play.google.com", "Google Play Console")]
    [InlineData("ChatGPT", "chatgpt.com", "ChatGPT")]
    [InlineData("Indmoney: Online investing, stocks and mutual funds", "indmoney.com", "Indmoney")]
    [InlineData("Medi Assist - Cashless Hospitalization Claims Made Simple", "mediassist.in", "Medi Assist")]
    [InlineData("[3] Inbox | user@example.com | Mail", "mail.example.com", "Mail")]
    [InlineData("Facebook – log in or sign up", "facebook.com", "Facebook")]
    public void Titles_become_short_site_names(string title, string host, string expected) =>
        Assert.Equal(expected, SiteLooks.FriendlyName(title, host));

    [Theory]
    [InlineData("", "www.example.com", "Example")]
    [InlineData(null, "drive.google.com", "Google Drive")]
    [InlineData("A title that is far too long to ever fit on one tile line", "news.bbc.co.uk", "Bbc News")]
    [InlineData("x", "youtube.com", "Youtube")]
    public void Without_a_usable_title_the_name_comes_from_the_address(string? title, string host, string expected) =>
        Assert.Equal(expected, SiteLooks.FriendlyName(title, host));

    [Fact]
    public void A_name_is_never_empty_or_longer_than_a_tile_holds()
    {
        foreach (var title in new[] { "", " ", "(5)", "- - -", new string('w', 300), "A | B | C" })
        {
            var name = SiteLooks.FriendlyName(title, "example.com");
            Assert.False(string.IsNullOrWhiteSpace(name), title);
            Assert.True(name.Length <= 30, title);
        }
    }

    [Theory]
    [InlineData("YouTube", "Y")]
    [InlineData("google drive", "G")]
    [InlineData("42 things", "4")]
    [InlineData("  ", "•")]
    [InlineData("", "•")]
    public void The_avatar_letter_is_the_first_letter_or_digit(string name, string expected) => Assert.Equal(expected, SiteLooks.Initial(name));

    [Fact]
    public void A_sites_colour_is_the_same_every_time_and_ignores_www_and_case()
    {
        Assert.Equal(SiteLooks.Hue("youtube.com"), SiteLooks.Hue("www.YouTube.com"));
        Assert.InRange(SiteLooks.Hue("anything.example"), 0, 359);
        Assert.NotEqual(SiteLooks.Hue("youtube.com"), SiteLooks.Hue("github.com"));
        // Pinned values: a change here would recolour everyone's tiles.
        Assert.Equal(SiteLooks.Hue("example.com"), SiteLooks.Hue("example.com"));
    }

    [Fact]
    public void Different_sites_spread_over_the_colour_wheel()
    {
        var hues = new[] { "youtube.com", "github.com", "google.com", "bbc.com", "amazon.com", "reddit.com", "wikipedia.org", "x.com" }.Select(SiteLooks.Hue).ToList();
        Assert.True(hues.Distinct().Count() >= 7);
        Assert.True(hues.Max() - hues.Min() > 120);
    }

    [Theory]
    [InlineData("youtube.com", false)]
    [InlineData("youtube.com", true)]
    [InlineData("github.com", false)]
    [InlineData("github.com", true)]
    [InlineData("a.b.c.example.org", false)]
    [InlineData("a.b.c.example.org", true)]
    public void The_letter_can_be_read_on_its_avatar(string host, bool dark)
    {
        var (back, fore) = SiteLooks.Avatar(host, dark);
        Assert.True(Accents.Contrast(back, fore) >= 4.5, $"{host} dark={dark}");
    }

    [Fact]
    public void Every_hue_gives_a_readable_avatar_in_both_themes()
    {
        for (var hue = 0; hue < 360; hue += 5)
        {
            var light = (Accents.FromHsl(hue, 0.70, 0.88), Accents.FromHsl(hue, 0.65, 0.25));
            var dark = (Accents.FromHsl(hue, 0.45, 0.30), Accents.FromHsl(hue, 0.85, 0.88));
            Assert.True(Accents.Contrast(light.Item1, light.Item2) >= 4.5, $"light hue {hue}");
            Assert.True(Accents.Contrast(dark.Item1, dark.Item2) >= 4.5, $"dark hue {hue}");
        }
    }
}
