using BrowsePocket.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BrowsePocket.App;

/// <summary>The first-run welcome (FR-40): what BrowsePocket does, a few choices of look, and Make default. Three screens; Skip anywhere.</summary>
public sealed partial class IntroOverlay : UserControl
{
    private const int Pages = 3;
    private int _page;
    private bool _loading;

    public IntroOverlay()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
    }

    public BrowserWindow? Owner { get; set; }

    /// <summary>Raised when the person finishes or skips: the window then removes the overlay.</summary>
    public event Action? Finished;

    /// <summary>Starts again from the first screen, with the choices as they are now.</summary>
    public void Begin()
    {
        _page = 0;
        _loading = true;
        try
        {
            var s = Engine.Settings;
            IntroTheme.SelectedIndex = s.Theme switch { "LIGHT" => 1, "DARK" => 2, _ => 0 };
            IntroBar.SelectedIndex = s.AddressBar == "BOTTOM" ? 1 : 0;
            FillAccents(s.AccentColor);
        }
        finally
        {
            _loading = false;
        }
        DefaultNote.Visibility = Visibility.Collapsed;
        UpdateDefaultButton();
        Show();
    }

    private void Show()
    {
        Page1.Visibility = _page == 0 ? Visibility.Visible : Visibility.Collapsed;
        Page2.Visibility = _page == 1 ? Visibility.Visible : Visibility.Collapsed;
        Page3.Visibility = _page == 2 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = _page > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _page == Pages - 1 ? "Start browsing" : "Next";
        SkipButton.Visibility = _page == Pages - 1 ? Visibility.Collapsed : Visibility.Visible;
        StepText.Text = $"Step {_page + 1} of {Pages}";
        var on = (Microsoft.UI.Xaml.Media.Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[ActualTheme == ElementTheme.Dark ? "Dark" : "Light"])["PocketPrimary"];
        var off = (Microsoft.UI.Xaml.Media.Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[ActualTheme == ElementTheme.Dark ? "Dark" : "Light"])["PocketOutline"];
        Dot1.Fill = _page == 0 ? on : off;
        Dot2.Fill = _page == 1 ? on : off;
        Dot3.Fill = _page == 2 ? on : off;
        NextButton.Focus(FocusState.Programmatic);
    }

    private void OnNext(object sender, RoutedEventArgs e)
    {
        if (_page < Pages - 1)
        {
            _page++;
            Show();
            return;
        }
        Finish();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (_page == 0) return;
        _page--;
        Show();
    }

    private void OnSkip(object sender, RoutedEventArgs e) => Finish();

    private void Finish()
    {
        if (!Engine.Settings.IntroSeen) Engine.UpdateSettings(s => s with { IntroSeen = true });
        Finished?.Invoke();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape) Finish();
    }

    // ---- Screen 2: look ---------------------------------------------------------------------------

    private void OnIntroTheme(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntroTheme.SelectedIndex < 0) return;
        var theme = IntroTheme.SelectedIndex switch { 1 => "LIGHT", 2 => "DARK", _ => "SYSTEM" };
        Engine.UpdateSettings(s => s with { Theme = theme });
    }

    private void OnIntroBar(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntroBar.SelectedIndex < 0) return;
        var place = IntroBar.SelectedIndex == 1 ? "BOTTOM" : "TOP";
        Engine.UpdateSettings(s => s with { AddressBar = place });
    }

    private void FillAccents(string choice)
    {
        var current = Accents.Normalize(choice);
        var dark = ActualTheme == ElementTheme.Dark;
        IntroAccents.Items.Clear();
        foreach (var preset in Accents.Presets)
        {
            var colour = Accents.Build(preset.Key, dark).Primary;
            var chosen = current == preset.Key;
            var tile = new Grid { Width = 40, Height = 40, Tag = preset.Key };
            tile.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 30, Height = 30, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, colour.R, colour.G, colour.B)) });
            if (chosen)
            {
                var mark = Accents.Contrast(colour, new Rgb(255, 255, 255)) >= Accents.Contrast(colour, new Rgb(0, 0, 0)) ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
                tile.Children.Add(new FontIcon { Glyph = ((char)0xE73E).ToString(), FontSize = 15, Foreground = new SolidColorBrush(mark) });
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, chosen ? preset.Name + ", selected" : preset.Name);
            ToolTipService.SetToolTip(tile, preset.Name);
            IntroAccents.Items.Add(tile);
        }
    }

    private void OnIntroAccent(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FrameworkElement { Tag: string key }) return;
        Engine.UpdateSettings(s => s with { AccentColor = key, ThemePreset = Themes.None });
        FillAccents(key);
    }

    // ---- Screen 3: default browser -------------------------------------------------------------------

    private static bool IsDefault()
    {
        try
        {
            return DefaultBrowserService.IsDefault;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void UpdateDefaultButton()
    {
        var isDefault = IsDefault();
        DefaultButton.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
        DefaultNote.Visibility = isDefault ? Visibility.Visible : DefaultNote.Visibility;
        if (isDefault) DefaultNote.Text = "BrowsePocket is your default browser.";
    }

    private async void OnMakeDefault(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        await SettingsPage.MakeDefaultAsync(Owner);
        DefaultNote.Text = IsDefault() ? "BrowsePocket is your default browser." : "Choose BrowsePocket in the Windows Settings page that opened. You can also do it later, in Settings.";
        DefaultNote.Visibility = Visibility.Visible;
    }
}
