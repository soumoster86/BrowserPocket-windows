using BrowsePocket.Data;
using BrowsePocket.Ui;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class ThemesTests
{
    [Fact]
    public void Every_theme_brings_a_real_accent_and_a_gradient_for_each_mode()
    {
        foreach (var theme in Themes.Presets)
        {
            Assert.Equal(theme.Accent, Accents.Normalize(theme.Accent));
            Assert.True(theme.Light.Length >= 2);
            Assert.True(theme.Dark.Length >= 2);
        }
    }

    [Fact]
    public void Page_text_keeps_its_contrast_on_every_gradient()
    {
        // The new-tab page's own text is near-black in light mode and near-white in dark mode.
        foreach (var theme in Themes.Presets)
        {
            Assert.All(theme.Light, c => Assert.True(Accents.Contrast(c, new Rgb(0x1C, 0x1B, 0x1F)) >= 7, $"{theme.Name} light {c.Hex}"));
            Assert.All(theme.Dark, c => Assert.True(Accents.Contrast(c, new Rgb(0xF4, 0xEF, 0xF4)) >= 7, $"{theme.Name} dark {c.Hex}"));
        }
    }

    [Theory]
    [InlineData("ocean", "OCEAN")]
    [InlineData(" Aurora ", "AURORA")]
    [InlineData("rainbow", "NONE")]
    [InlineData(null, "NONE")]
    public void Unknown_theme_names_mean_none(string? input, string expected) => Assert.Equal(expected, Themes.Normalize(input));

    [Fact]
    public void None_has_no_gradient() => Assert.Null(Themes.Gradient("NONE", dark: false));

    [Fact]
    public void Home_address_bar_and_theme_go_through_a_backup()
    {
        var mine = new Settings { ShowHomeButton = false, HomePage = "https://example.com/start", AddressBar = "BOTTOM", ThemePreset = "FOREST", TintedChrome = true, ShowPrivacyDashboard = false };
        var restored = BrowserData.ImportPreferences(new Settings(), BrowserData.ExportPreferences(mine));
        Assert.False(restored.ShowHomeButton);
        Assert.Equal("https://example.com/start", restored.HomePage);
        Assert.Equal("BOTTOM", restored.AddressBar);
        Assert.Equal("FOREST", restored.ThemePreset);
        Assert.True(restored.TintedChrome);
        Assert.False(restored.ShowPrivacyDashboard);
    }

    [Fact]
    public void A_backup_can_not_set_a_strange_home_page_or_bar_position()
    {
        var values = BrowserData.ExportPreferences(new Settings());
        values["win.homePage"] = new("string", "javascript:alert(1)");
        values["win.addressBar"] = new("string", "LEFT");
        var restored = BrowserData.ImportPreferences(new Settings(), values);
        Assert.Equal("", restored.HomePage);
        Assert.Equal("TOP", restored.AddressBar);
    }
}
