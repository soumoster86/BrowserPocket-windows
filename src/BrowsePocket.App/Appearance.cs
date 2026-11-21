using BrowsePocket.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using Color = Windows.UI.Color;

namespace BrowsePocket.App;

/// <summary>
/// Puts the chosen accent (Settings › Appearance) into the app's colours. The Pocket brushes and the
/// Windows accent shades live in App.xaml's theme dictionaries; changing them here recolours every window
/// once each window re-reads its theme resources (BrowserWindow.RefreshAppearance).
/// </summary>
public static class Appearance
{
    private static string? _applied;
    private static Rgb? _appliedWindows;
    private static readonly UISettings Ui = new();
    private static bool _watching;

    /// <summary>The accent Windows is set to, for the "Windows accent" choice.</summary>
    public static Rgb WindowsAccent()
    {
        var c = Ui.GetColorValue(UIColorType.Accent);
        return new Rgb(c.R, c.G, c.B);
    }

    /// <summary>Applies the saved accent. True when the colours changed, so open windows need to refresh.</summary>
    public static bool Apply()
    {
        var choice = Accents.Normalize(Engine.Settings.AccentColor);
        Rgb? windows = choice == Accents.Windows ? WindowsAccent() : null;
        if (choice == _applied && windows == _appliedWindows) return false;
        _applied = choice;
        _appliedWindows = windows;
        foreach (var dark in new[] { false, true })
        {
            var dictionary = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[dark ? "Dark" : "Light"];
            var p = Accents.Build(choice, dark, windows);
            SetColor(dictionary, "SystemAccentColor", p.Accent);
            SetColor(dictionary, "SystemAccentColorLight1", p.Light1);
            SetColor(dictionary, "SystemAccentColorLight2", p.Light2);
            SetColor(dictionary, "SystemAccentColorLight3", p.Light3);
            SetColor(dictionary, "SystemAccentColorDark1", p.Dark1);
            SetColor(dictionary, "SystemAccentColorDark2", p.Dark2);
            SetColor(dictionary, "SystemAccentColorDark3", p.Dark3);
            SetBrush(dictionary, "PocketBackground", p.Background);
            SetBrush(dictionary, "PocketSurface", p.Surface);
            SetBrush(dictionary, "PocketContainer", p.Container);
            SetBrush(dictionary, "PocketOnContainer", p.OnContainer);
            SetBrush(dictionary, "PocketPrimary", p.Primary);
            SetBrush(dictionary, "PocketOutline", p.Outline);
            SetBrush(dictionary, "PocketMuted", p.Muted);
        }
        if (!_watching)
        {
            _watching = true;
            // When Windows' own accent changes and the person follows it, the app follows too.
            Ui.ColorValuesChanged += (_, _) => App.Current?.RunOnUi(() =>
            {
                if (Apply()) App.Current?.RefreshAppearance();
            });
        }
        return true;
    }

    private static Color ToColor(Rgb c) => Color.FromArgb(255, c.R, c.G, c.B);

    private static void SetColor(ResourceDictionary dictionary, string key, Rgb value) => dictionary[key] = ToColor(value);

    private static void SetBrush(ResourceDictionary dictionary, string key, Rgb value)
    {
        if (dictionary[key] is SolidColorBrush brush) brush.Color = ToColor(value);
        else dictionary[key] = new SolidColorBrush(ToColor(value));
    }
}
