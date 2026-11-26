using System.Text.Json;
using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace BrowsePocket.App;

/// <summary>
/// The site panel (Android screen S11): connection security, the blocked count, and this site's
/// switches for blocking, JavaScript, pop-ups and device permissions, plus clearing its data.
/// </summary>
public static class SiteInfo
{
    public static string Plural(int blocked) => blocked == 1 ? "1 ad or tracker blocked on this page" : $"{blocked} ads and trackers blocked on this page";

    public static FrameworkElement Build(BrowserWindow window, BrowserTab tab)
    {
        var site = Engine.Data.Sites.For(tab.Url);
        var secure = tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var panel = new StackPanel { Width = 340, Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = Urls.DisplayHost(tab.Url), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(Line(secure ? "" : "", secure ? "Connection is secure" : "Not secure: this page doesn't use HTTPS"));
        panel.Children.Add(Line("", !Engine.Settings.Blocking ? "Blocking is off in Settings"
            : tab.BlockingOnHere ? Plural(tab.Blocked) : "Blocking is off for this site"));

        var editable = !window.IsPrivate;
        if (!editable)
        {
            panel.Children.Add(new TextBlock { Text = "Private windows don't save site settings.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        }

        panel.Children.Add(Toggle("Block ads and trackers here", tab.BlockingOnHere, editable && Engine.Settings.Blocking,
            on => window.UpdateSite(tab, s => s with { Blocking = on ? null : false })));
        panel.Children.Add(Toggle("Block third-party cookies", Engine.Settings.Block3pCookies && site.Cookies3p != true, editable && Engine.Settings.Block3pCookies,
            on => window.UpdateSite(tab, s => s with { Cookies3p = on ? null : true })));
        panel.Children.Add(Toggle("JavaScript", site.Javascript ?? true, editable,
            on => window.UpdateSite(tab, s => s with { Javascript = on ? null : false })));
        panel.Children.Add(Toggle("Allow pop-ups without a click", site.Popups == true, editable,
            on => window.UpdateSite(tab, s => s with { Popups = on ? true : null }, reload: false)));
        var origin = Urls.Origin(tab.Url);
        panel.Children.Add(Toggle("Keep this site active in the background",
            Engine.Settings.KeepActiveSites.Contains(origin, StringComparer.OrdinalIgnoreCase), editable && origin.Length > 0,
            on => Engine.UpdateSettings(s => s with
            {
                KeepActiveSites = on ? [.. s.KeepActiveSites.Except([origin], StringComparer.OrdinalIgnoreCase), origin]
                    : [.. s.KeepActiveSites.Except([origin], StringComparer.OrdinalIgnoreCase)],
            })));

        // Chromium's forced dark for a site that has no dark design; one with its own dark design keeps it.
        panel.Children.Add(Toggle("Dark mode for this site", site.Darkening == true, editable,
            on => window.UpdateSite(tab, s => s with { Darkening = on ? true : null }, reload: false)));

        panel.Children.Add(ZoomRow(window, tab));

        panel.Children.Add(new TextBlock { Text = "Permissions", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
        foreach (var (kind, label) in new[]
                 {
                     (CoreWebView2PermissionKind.Camera, "Camera"),
                     (CoreWebView2PermissionKind.Microphone, "Microphone"),
                     (CoreWebView2PermissionKind.Geolocation, "Location"),
                     (CoreWebView2PermissionKind.Notifications, "Notifications"),
                     (CoreWebView2PermissionKind.ClipboardRead, "Clipboard"),
                     (CoreWebView2PermissionKind.Autoplay, "Autoplay of media"),
                 })
        {
            panel.Children.Add(Choice(label, SitePermissions.Get(site, kind), editable,
                value => window.UpdateSite(tab, s => SitePermissions.Set(s, kind, value), reload: false)));
        }

        var clear = new Button { Content = "Clear cookies and data for this site", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
        clear.Click += async (_, _) =>
        {
            clear.IsEnabled = false;
            await ClearSiteAsync(tab);
            clear.Content = "Cleared";
        };
        panel.Children.Add(clear);

        var settings = new HyperlinkButton { Content = "All site settings" };
        settings.Click += (_, _) => window.OpenInternal(InternalPage.Settings);
        panel.Children.Add(settings);
        return panel;
    }

    /// <summary>Deletes the site's cookies, storage, cache and service workers, then reloads it.</summary>
    public static async Task ClearSiteAsync(BrowserTab tab)
    {
        var core = tab.Core;
        if (core == null) return;
        var origin = Urls.Origin(tab.Url);
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(origin);
            foreach (var cookie in cookies) core.CookieManager.DeleteCookie(cookie);
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Engine.Log($"Clear site failed: {e.Message}");
        }
        tab.ReloadOrStop();
    }

    /// <summary>Zoom for this site (FR-25): smaller, larger and back to 100%.</summary>
    private static Grid ZoomRow(BrowserWindow window, BrowserTab tab)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = "Zoom", VerticalAlignment = VerticalAlignment.Center });
        var level = new Button { Content = Zoom.Label(window.ZoomFor(tab.Url)), MinWidth = 72 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(level, "Reset zoom to 100%");
        var smaller = new Button { Content = "−", MinWidth = 36 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(smaller, "Zoom out");
        var larger = new Button { Content = "+", MinWidth = 36 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(larger, "Zoom in");
        void Change(int direction)
        {
            window.ZoomStep(direction);
            level.Content = Zoom.Label(window.ZoomFor(tab.Url));
        }
        smaller.Click += (_, _) => Change(-1);
        larger.Click += (_, _) => Change(1);
        level.Click += (_, _) => Change(0);
        Grid.SetColumn(smaller, 1);
        Grid.SetColumn(level, 2);
        Grid.SetColumn(larger, 3);
        grid.Children.Add(smaller);
        grid.Children.Add(level);
        grid.Children.Add(larger);
        return grid;
    }

    private static Grid Line(string glyph, string text)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        return grid;
    }

    private static ToggleSwitch Toggle(string label, bool on, bool enabled, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = on, IsEnabled = enabled, OnContent = "On", OffContent = "Off" };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    private static Grid Choice(string label, bool? value, bool enabled, Action<bool?> changed)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var box = new ComboBox { ItemsSource = new[] { "Ask", "Allow", "Block" }, SelectedIndex = value switch { null => 0, true => 1, false => 2 }, IsEnabled = enabled, MinWidth = 110 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, label);
        box.SelectionChanged += (_, _) => changed(box.SelectedIndex switch { 1 => true, 2 => false, _ => null });
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        return grid;
    }
}
