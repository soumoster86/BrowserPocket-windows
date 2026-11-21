using BrowsePocket.Data;
using BrowsePocket.Ui;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class AccentTests
{
    [Theory]
    [InlineData(null, "ROSE")]
    [InlineData("", "ROSE")]
    [InlineData("blue", "BLUE")]
    [InlineData(" Teal ", "TEAL")]
    [InlineData("windows", "WINDOWS")]
    [InlineData("#3a7bd5", "#3A7BD5")]
    [InlineData("#12345", "ROSE")]
    [InlineData("#GGGGGG", "ROSE")]
    [InlineData("magenta", "ROSE")]
    public void Choices_are_cleaned_up_or_fall_back_to_rose(string? input, string expected) => Assert.Equal(expected, Accents.Normalize(input));

    [Fact]
    public void Rose_keeps_the_original_colours_exactly()
    {
        var light = Accents.Build("ROSE", dark: false);
        var dark = Accents.Build("ROSE", dark: true);
        Assert.Equal("#9C3A66", light.Primary.Hex);
        Assert.Equal("#FFF8F9", light.Background.Hex);
        Assert.Equal("#FFB0CC", dark.Primary.Hex);
        Assert.Equal("#191113", dark.Background.Hex);
    }

    [Fact]
    public void Every_preset_gives_text_that_can_be_read_on_its_surfaces()
    {
        foreach (var preset in Accents.Presets)
        {
            foreach (var dark in new[] { false, true })
            {
                var p = Accents.Build(preset.Key, dark);
                Assert.True(Accents.Contrast(p.Primary, p.Background) >= 4.5, $"{preset.Key} dark={dark}: accent text on background");
                Assert.True(Accents.Contrast(p.Primary, p.Surface) >= 4.5, $"{preset.Key} dark={dark}: accent text on surface");
                Assert.True(Accents.Contrast(p.OnContainer, p.Container) >= 4.5, $"{preset.Key} dark={dark}: text on container");
                Assert.True(Accents.Contrast(p.Muted, p.Background) >= 4.5, $"{preset.Key} dark={dark}: quiet text on background");
            }
        }
    }

    [Theory]
    [InlineData("#FFFF00")] // yellow: the hardest hue for light text
    [InlineData("#00FFFF")]
    [InlineData("#808080")] // grey
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    public void Custom_colours_stay_readable_too(string hex)
    {
        foreach (var dark in new[] { false, true })
        {
            var p = Accents.Build(hex, dark);
            Assert.True(Accents.Contrast(p.Primary, p.Background) >= 4.5, $"{hex} dark={dark}");
            Assert.True(Accents.Contrast(p.OnContainer, p.Container) >= 4.5, $"{hex} dark={dark}");
        }
    }

    [Fact]
    public void The_windows_accent_follows_the_colour_it_is_given()
    {
        var blue = Accents.Build("WINDOWS", dark: false, windowsAccent: Rgb.Parse("#0050EF"));
        var red = Accents.Build("WINDOWS", dark: false, windowsAccent: Rgb.Parse("#E81123"));
        Assert.NotEqual(blue.Primary, red.Primary);
        Assert.InRange(Accents.ToHsl(blue.Primary).H, 210, 240);
    }

    [Fact]
    public void Hsl_round_trips_for_plain_colours()
    {
        foreach (var hex in new[] { "#FF0000", "#00FF00", "#0000FF", "#9C3A66", "#808080" })
        {
            var c = Rgb.Parse(hex);
            var (h, s, l) = Accents.ToHsl(c);
            Assert.Equal(c, Accents.FromHsl(h, s, l));
        }
    }

    [Fact]
    public void Names_describe_the_choice()
    {
        Assert.Equal("Blue", Accents.NameOf("blue"));
        Assert.Equal("Windows accent", Accents.NameOf("WINDOWS"));
        Assert.Equal("Custom #3A7BD5", Accents.NameOf("#3a7bd5"));
        Assert.Equal("Rose", Accents.NameOf("nonsense"));
    }

    [Fact]
    public void The_accent_survives_a_backup_and_a_bad_value_is_ignored()
    {
        var chosen = new Settings { AccentColor = "TEAL" };
        Assert.Equal("TEAL", BrowserData.ImportPreferences(new Settings(), BrowserData.ExportPreferences(chosen)).AccentColor);
        var bad = new Dictionary<string, PreferenceValue> { ["win.accent"] = new("string", "javascript:alert(1)") };
        Assert.Equal("ROSE", BrowserData.ImportPreferences(new Settings(), bad).AccentColor);
    }
}
