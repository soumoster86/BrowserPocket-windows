using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BrowsePocket.App;

/// <summary>
/// About BrowsePocket: versions of both parts (app and web engine), what protects the person, where their data
/// lives, every connection the app makes on its own, keyboard shortcuts and the open-source notices.
/// </summary>
public sealed partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        var logo = Path.Combine(AppContext.BaseDirectory, "Assets", "Square150x150Logo.png");
        if (File.Exists(logo)) Logo.Source = new BitmapImage(new Uri(logo));
    }

    public BrowserWindow? Owner { get; set; }

    private readonly List<(string Label, string Value)> _details = [];

    public static string AppVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public void Refresh()
    {
        var s = Engine.Settings;
        Headline.Text = $"Version {AppVersion}";

        _details.Clear();
        _details.Add(("BrowsePocket", AppVersion));
        _details.Add(("Installed", DefaultBrowserService.IsPackaged ? "As a Windows app package (updates come as a new package)" : "As a program in a folder (not packaged)"));
        _details.Add(("Web engine", Engine.RuntimeVersion() is { } engine ? $"Microsoft Edge WebView2 {engine}" : "Microsoft Edge WebView2 isn't installed"));
        _details.Add(("Windows", $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"));
        _details.Add((".NET", RuntimeInformation.FrameworkDescription));
        _details.Add(("Blocking", s.Blocking ? $"{Engine.Blocker.RuleCount:N0} rules from EasyList and EasyPrivacy, updated weekly" : "Off"));
        _details.Add(("Default browser", SafeIsDefault() ? "Yes" : "No"));
        Table(VersionTable, _details);
        EngineUpdateNote.Text = "A newer web engine is installed. Restart BrowsePocket to use it: it brings the latest web security fixes.";
        EngineUpdateNote.Visibility = Engine.EngineUpdateReady ? Visibility.Visible : Visibility.Collapsed;
        RestartButton.Visibility = EngineUpdateNote.Visibility;

        Bullets(ProtectionList,
        [
            (s.Blocking, "Ads and trackers are blocked with EasyList and EasyPrivacy, checked on this PC for every request."),
            (s.Block3pCookies, "Third-party cookies are blocked, so sites can't follow you through each other's pages."),
            (s.HideCookieBanners, "Cookie-consent banners are hidden."),
            (s.Gpc, "Every site is asked not to sell or share your data (Global Privacy Control)."),
            (s.HttpsOnly, "HTTPS-only: plain http pages ask before they open."),
            (s.SafeBrowsing, "Microsoft Defender SmartScreen warns about phishing sites and malware downloads."),
            (s.LookalikeWarnings, "Addresses that imitate well-known sites stop you before they load."),
            (true, "Private windows keep no history, cookies or cache after they close, and are never counted on the dashboard."),
            (s.AppLock, "The app lock asks for your PIN or Windows Hello when BrowsePocket opens."),
        ]);

        FillUpdates();

        DataFolder.Text = RealDataFolder();
        DataNote.Text = DefaultBrowserService.IsPackaged
            ? "Windows keeps this folder inside the app's package storage, and removes it when BrowsePocket is uninstalled."
            : "Uninstalling doesn't remove this folder; delete it yourself to remove everything.";

        Bullets(ConnectionList,
        [
            (true, "easylist.to, once a week: the blocking lists. Nothing about you is sent."),
            (s.SearchSuggestions, $"Your search engine ({Engine.CurrentEngine.Name}), as you type in the address bar: only when “Suggestions from the search engine” is on."),
            (s.ShowWeather, "Open-Meteo.com: the forecast for the place you chose, only when the weather is on."),
            (s.ShowNews, "The news sites you picked: their headlines, at most every 30 minutes, only when news is on."),
            (s.ShowCurrency, "Frankfurter (frankfurter.dev): the European Central Bank's exchange rates, at most every 6 hours, only when the currency converter is on."),
            (Engine.Ai.HasKey, "OpenAI: only the text of an AI action you choose, with your own key."),
            (s.SafeBrowsing, "Microsoft SmartScreen: addresses and downloads it checks for threats."),
            (Engine.StartedSecureDns.Address() != null && Engine.SecureDnsProblem == null, "Your secure DNS service: the names of the sites you open, to look up their addresses, when Secure DNS is on."),
            (true, "Microsoft: updates to the WebView2 engine, and Windows' diagnostic data setting."),
        ], offWord: "off");
        ProxyLine.Text = "Proxy: " + Engine.StartedProxy.Describe() + ".";

        ShortcutTable.Children.Clear();
        ShortcutTable.RowDefinitions.Clear();
        Table(ShortcutTable,
        [
            ("Ctrl+T", "New tab"), ("Ctrl+N", "New window"), ("Ctrl+Shift+N", "New private window"), ("Ctrl+W", "Close tab"),
            ("Ctrl+Shift+T", "Reopen a closed tab"), ("Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab"), ("Ctrl+L, Alt+D, F6", "Go to the address bar"),
            ("Alt+Left / Alt+Right", "Back / forward"), ("Alt+Home", "Home"), ("F5, Ctrl+R", "Reload"), ("Ctrl+F", "Find on page"),
            ("Ctrl+D", "Bookmark this page"), ("Ctrl+Shift+B", "Show or hide the bookmarks bar"), ("Ctrl+H", "History"),
            ("Ctrl+Shift+O", "Bookmarks"), ("Ctrl+J", "Downloads"), ("Ctrl+Shift+E", "Split view"), ("F9", "Reader view"), ("Ctrl+Shift+U", "Read aloud"), ("Ctrl+Shift+S", "Screenshot"),
            ("Ctrl+P", "Print"), ("Ctrl+Plus / Ctrl+Minus / Ctrl+0", "Zoom in / out / reset"), ("F11", "Full screen"),
            ("Ctrl+Shift+Delete", "Clear browsing data"), ("Ctrl+,", "Settings"),
        ]);

        NoticeList.Children.Clear();
        foreach (var (name, licence, url) in new[]
                 {
                     ("Microsoft Edge WebView2 (Chromium)", "Microsoft licence; Chromium: BSD", "https://developer.microsoft.com/microsoft-edge/webview2/"),
                     ("Windows App SDK and WinUI", "MIT", "https://github.com/microsoft/WindowsAppSDK"),
                     ("Readability.js (Mozilla)", "Apache 2.0", "https://github.com/mozilla/readability"),
                     ("Public Suffix List (Mozilla)", "Mozilla Public License 2.0", "https://publicsuffix.org/"),
                     ("EasyList and EasyPrivacy", "GPLv3 / CC BY-SA 3.0", "https://easylist.to/"),
                     ("BouncyCastle", "MIT", "https://www.bouncycastle.org/"),
                     ("Microsoft.Data.Sqlite", "MIT", "https://github.com/dotnet/efcore"),
                     ("SQLite", "Public domain", "https://sqlite.org/"),
                     ("QRCoder", "MIT", "https://github.com/codebude/QRCoder"),
                     ("Weather data: Open-Meteo.com", "CC BY 4.0", "https://open-meteo.com/"),
                 })
        {
            var link = new HyperlinkButton { Content = $"{name} — {licence}", NavigateUri = null, Padding = new Thickness(0, 2, 0, 2) };
            ToolTipService.SetToolTip(link, url);
            link.Click += (_, _) => Owner?.OpenUrl(url, newTab: true);
            NoticeList.Children.Add(link);
        }
    }

    /// <summary>
    /// Where the data really is. In a package, Windows redirects %LOCALAPPDATA%\BrowsePocket for this app only, so
    /// File Explorer (which isn't redirected) has to be shown the package's own folder.
    /// </summary>
    private static string RealDataFolder()
    {
        if (!DefaultBrowserService.IsPackaged) return Engine.DataDirectory;
        try
        {
            var redirected = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "Local", Path.GetFileName(Engine.DataDirectory));
            return Directory.Exists(redirected) ? redirected : Engine.DataDirectory;
        }
        catch (Exception e) when (e is InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            return Engine.DataDirectory;
        }
    }

    /// <summary>How this copy was installed: from the Microsoft Store, from a package file, or as a plain program.</summary>
    private static string InstallKind()
    {
        if (!DefaultBrowserService.IsPackaged) return "program";
        try
        {
            return Windows.ApplicationModel.Package.Current.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.Store ? "store" : "package";
        }
        catch (Exception e) when (e is InvalidOperationException or COMException)
        {
            return "package";
        }
    }

    /// <summary>One heading and one explanation per part, so a person knows what updates when, and what they must do.</summary>
    private void FillUpdates()
    {
        UpdateList.Children.Clear();
        void Part(string title, string text)
        {
            var part = new StackPanel { Spacing = 2 };
            part.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            part.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
            UpdateList.Children.Add(part);
        }

        var kind = InstallKind();
        Part("The web engine (Microsoft Edge WebView2): automatic",
            "Microsoft updates it in the background, on its own schedule. It draws every page and brings the web security fixes. "
            + "When a newer one has been installed, BrowsePocket shows a bar to restart so you use it. Your tabs come back as they were.");
        switch (kind)
        {
            case "store":
                Part("BrowsePocket: automatic, through the Microsoft Store",
                    "Windows updates BrowsePocket when a new version is published in the Store, if automatic app updates are on. "
                    + "To check now, open the Microsoft Store, then Library, then Get updates.");
                UpdateNote.Text = "Your bookmarks, history and settings stay through an update.";
                break;
            case "package":
                Part("BrowsePocket: you install new versions yourself",
                    "This copy was installed from a package file, not from the Microsoft Store, so Windows doesn't update it by itself. "
                    + "When you get a newer package file, install it over this one. Your bookmarks, history and settings stay.");
                UpdateNote.Text = "BrowsePocket never checks for updates on its own and sends nothing to find out.";
                break;
            default:
                Part("BrowsePocket: you replace the program yourself",
                    "This copy runs from a folder, so it doesn't update itself. To update, replace the program's files with the new version's. "
                    + "Your data is in a separate folder and stays.");
                UpdateNote.Text = "BrowsePocket never checks for updates on its own and sends nothing to find out.";
                break;
        }
        var engineLine = Engine.EngineUpdateReady ? "A newer web engine is waiting: restart to use it (see above)." : "The web engine is up to date for this session.";
        UpdateNote.Text = engineLine + " " + UpdateNote.Text;
    }

    /// <summary>A Pocket colour for this page's theme (the app's resources alone would give the wrong theme's colour).</summary>
    private Microsoft.UI.Xaml.Media.Brush Brush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[ActualTheme == ElementTheme.Dark ? "Dark" : "Light"])[key];

    private static bool SafeIsDefault()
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

    private static void Table(Grid grid, IEnumerable<(string Label, string Value)> rows)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        var r = 0;
        foreach (var (label, value) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, Opacity = 0.75 };
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(name, r);
            Grid.SetRow(text, r);
            Grid.SetColumn(text, 1);
            grid.Children.Add(name);
            grid.Children.Add(text);
            r++;
        }
    }

    /// <summary>One line per item with a tick or a cross and the word, so the state never rests on the icon alone.</summary>
    private void Bullets(StackPanel list, IEnumerable<(bool On, string Text)> items, string offWord = "off")
    {
        list.Children.Clear();
        foreach (var (on, text) in items)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new FontIcon
            {
                Glyph = on ? "" : "", FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0),
                Foreground = Brush(on ? "PocketPrimary" : "PocketMuted"),
            });
            var line = new TextBlock { Text = on ? text : $"{text} ({offWord} now)", TextWrapping = TextWrapping.Wrap, Opacity = on ? 1 : 0.65 };
            Grid.SetColumn(line, 1);
            row.Children.Add(line);
            list.Children.Add(row);
        }
    }

    private void OnCopyDetails(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine, _details.Select(d => $"{d.Label}: {d.Value}"));
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        Owner?.ShowNote("Details copied");
    }

    private void OnRestart(object sender, RoutedEventArgs e)
    {
        if (App.Current?.Restart() != true) Owner?.ShowNote("BrowsePocket couldn't restart itself. Close it and open it again.");
    }

    private void OnPrivacySettings(object sender, RoutedEventArgs e) => Owner?.OpenPrivacySettings();

    private void OnShowIntro(object sender, RoutedEventArgs e) => Owner?.ShowIntro();

    private async void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchFolderPathAsync(RealDataFolder());
        }
        catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or UnauthorizedAccessException or COMException)
        {
            Owner?.ShowNote("The folder couldn't be opened.");
        }
    }
}
