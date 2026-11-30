using BrowsePocket.Browser;
using BrowsePocket.Data;
using BrowsePocket.Ui;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;

namespace BrowsePocket.App;

/// <summary>
/// Settings (FR-39): the Pocket cards for appearance, search, privacy, site settings, downloads,
/// reader view, default browser, backup and restore, and the two-part About.
/// </summary>
public sealed partial class SettingsPage : UserControl
{
    /// <summary>True while Refresh sets the controls, and until the first Refresh: control events then are not the user.</summary>
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        PrepareCards();
    }

    public BrowserWindow? Owner { get; set; }

    /// <summary>Reads every control's value from the current settings.</summary>
    public void Refresh()
    {
        _loading = true;
        try
        {
            var s = Engine.Settings;
            ThemeChoice.SelectedIndex = s.Theme switch { "LIGHT" => 1, "DARK" => 2, _ => 0 };
            FillAccents(s.AccentColor);
            FillAi();
            FillNewTab();
            AppLockToggle.IsOn = s.AppLock && LockService.HasPin;
            LockOptions.Visibility = AppLockToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            LockMethodChoice.SelectedIndex = s.LockMethod == "PIN" ? 1 : 0;
            LockOnWindowsToggle.IsOn = s.LockOnWindowsLock;
            BarChoice.SelectedIndex = s.BookmarksBar switch { "NEVER" => 0, "ALWAYS" => 2, _ => 1 };
            AddressBarChoice.SelectedIndex = s.AddressBar == "BOTTOM" ? 1 : 0;
            TintToggle.IsOn = s.TintedChrome;
            TabsChoice.SelectedIndex = s.VerticalTabs ? 1 : 0;
            NarrowTabsBox.IsChecked = s.VerticalTabsNarrow;
            NarrowTabsBox.Visibility = s.VerticalTabs ? Visibility.Visible : Visibility.Collapsed;
            FillShortcuts();
            FillThemes();
            StartupChoice.SelectedIndex = s.ContinueWhereLeftOff ? 1 : 0;
            HomeButtonToggle.IsOn = s.ShowHomeButton;
            HomeChoice.SelectedIndex = Urls.IsWeb(s.HomePage) ? 1 : 0;
            HomePageRow.Visibility = HomeChoice.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            HomePageBox.Text = s.HomePage;
            DashboardToggle.IsOn = s.ShowPrivacyDashboard;
            StatsToggle.IsOn = s.KeepPrivacyStats;
            FillProxy(s.Proxy);
            FillDns(s.SecureDns ?? new SecureDnsSettings());
            var engines = Engine.Data.SearchEngines.All();
            EngineChoice.ItemsSource = engines;
            EngineChoice.SelectedItem = SearchEngine.Current(engines, s.SearchEngineId);
            SuggestionsToggle.IsOn = s.SearchSuggestions;
            BlockingToggle.IsOn = s.Blocking;
            BannersToggle.IsOn = s.HideCookieBanners;
            StripParamsToggle.IsOn = s.StripTrackingParams;
            HttpsToggle.IsOn = s.HttpsOnly;
            Cookies3pToggle.IsOn = s.Block3pCookies;
            PasswordsToggle.IsOn = s.SavePasswords;
            GpcToggle.IsOn = s.Gpc;
            NotifyToggle.IsOn = s.WebNotifications;
            ExtToggle.IsOn = s.ExtensionsEnabled;
            FreeMemoryToggle.IsOn = s.FreeIdleTabMemory;
            SavePowerToggle.IsOn = s.SavePowerOnBattery;
            PowerNow.Text = PowerStatus.Saving ? "Right now: saving power."
                : PowerStatus.OnBattery || PowerStatus.EnergySaverOn ? "Right now: not saving power, because this is off."
                : "Right now: plugged in, so tabs are paused at the usual times.";
            SmartScreenToggle.IsOn = s.SafeBrowsing;
            LookalikeToggle.IsOn = s.LookalikeWarnings;
            IdmCard.Visibility = IdmService.Available ? Visibility.Visible : Visibility.Collapsed;
            IdmDownloadsToggle.IsOn = s.SendDownloadsToIdm;
            IdmBarToggle.IsOn = s.IdmMediaBar;
            ClearOnExitToggle.IsOn = s.ClearHistoryOnExit;
            ClearCookiesOnExitToggle.IsOn = s.ClearCookiesOnExit;
            ClearCacheOnExitToggle.IsOn = s.ClearCacheOnExit;
            DevToolsToggle.IsOn = s.DevToolsEnabled;
            AskWhereToggle.IsOn = s.AskWhereToSave;
            ReaderThemeChoice.SelectedItem = ReaderThemeChoice.Items.Contains(s.ReaderTheme) ? s.ReaderTheme : "Auto";
            ReaderSize.Value = s.ReaderFontSize;
            ReaderSerifToggle.IsOn = s.ReaderSerif;
            FillVoices(s);
            BlockerStatus.Text = $"{Engine.Blocker.RuleCount:N0} blocking rules loaded. Lists update once a week.";
            DownloadFolder.Text = $"Files are saved to {DownloadCenter.DownloadsFolder()}";
            FillCustomEngines(engines);
            FillSites();
            FillDefaultBrowser();
            FillAbout();
        }
        finally
        {
            _loading = false;
        }
        ApplyCardStates();
        _ = RefreshExtensionsAsync();
    }

    // ---- Cards: collapse and search ------------------------------------------------------------

    /// <summary>A settings card: its title, the header button that folds it, and the body that folds away.</summary>
    private sealed record CardParts(StackPanel Card, string Title, StackPanel Body, FontIcon Chevron, Button Header);

    private readonly List<CardParts> _cards = [];

    /// <summary>
    /// Turns each card's title into a header that folds the card, and moves the rest into a body underneath it.
    /// Done once, in code, so every card behaves the same and the markup stays a plain list of cards.
    /// </summary>
    private void PrepareCards()
    {
        var cardStyle = (Style)Resources["Card"];
        foreach (var card in CardList.Children.OfType<StackPanel>().Where(c => c.Style == cardStyle).ToList())
        {
            if (card.Children.FirstOrDefault() is not TextBlock title) continue;
            var rest = card.Children.Skip(1).ToList();
            card.Children.Clear();
            var body = new StackPanel { Spacing = 10 };
            foreach (var child in rest) body.Children.Add(child);
            var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.Children.Add(title);
            Grid.SetColumn(chevron, 1);
            headerGrid.Children.Add(chevron);
            var header = new Button
            {
                Content = headerGrid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 2, 0, 2),
            };
            var parts = new CardParts(card, title.Text, body, chevron, header);
            header.Click += (_, _) => ToggleCard(parts);
            card.Children.Add(header);
            card.Children.Add(body);
            _cards.Add(parts);
        }
    }

    private bool IsCollapsed(CardParts card) => Engine.Settings.CollapsedSettings.Contains(card.Title);

    private void ToggleCard(CardParts card)
    {
        if (_searching) return; // while searching, every matching card is open
        var collapsed = !IsCollapsed(card);
        var titles = Engine.Settings.CollapsedSettings.Where(t => t != card.Title).ToList();
        if (collapsed) titles.Add(card.Title);
        Engine.UpdateSettings(s => s with { CollapsedSettings = [.. titles] });
        ApplyCardStates();
    }

    private bool _searching;

    /// <summary>Shows each card open or folded, and while searching, only the cards that match.</summary>
    private void ApplyCardStates()
    {
        var words = (SettingsSearch.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _searching = words.Length > 0;
        var shown = 0;
        foreach (var card in _cards)
        {
            var available = card.Card != IdmCard || IdmService.Available;
            var matches = available && (!_searching || Matches(card, words));
            card.Card.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
            var open = _searching || !IsCollapsed(card);
            card.Body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            card.Chevron.Glyph = open ? "\uE70E" : "\uE70D";
            card.Chevron.Visibility = _searching ? Visibility.Collapsed : Visibility.Visible;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card.Header, $"{card.Title}, {(open ? "expanded" : "collapsed")}");
            if (matches) shown++;
        }
        NoMatches.Visibility = _searching && shown == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool Matches(CardParts card, string[] words)
    {
        var text = new System.Text.StringBuilder(card.Title).Append(' ');
        Collect(card.Body, text);
        var all = text.ToString();
        return words.All(w => all.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Every word a person can see in a card: labels, switch and box headers, choices and button text.</summary>
    private static void Collect(DependencyObject element, System.Text.StringBuilder text)
    {
        void Add(object? value)
        {
            if (value is string str) text.Append(str).Append(' ');
        }
        switch (element)
        {
            case TextBlock t: Add(t.Text); break;
            case ToggleSwitch t: Add(t.Header); break;
            case CheckBox c: Add(c.Content); break;
            case ComboBox c: Add(c.Header); foreach (var i in c.Items) Add(i); break;
            case RadioButtons r: Add(r.Header); foreach (var i in r.Items) Add(i); break;
            case TextBox t: Add(t.Header); Add(t.PlaceholderText); break;
            case PasswordBox t: Add(t.Header); break;
            case NumberBox n: Add(n.Header); break;
            case Slider sl: Add(sl.Header); break;
            case Button b: Add(b.Content); break;
        }
        switch (element)
        {
            case Panel panel:
                foreach (var child in panel.Children) Collect(child, text);
                break;
            case Border border when border.Child != null:
                Collect(border.Child, text);
                break;
            case ContentControl { Content: DependencyObject content } when element is not Button:
                Collect(content, text);
                break;
        }
    }

    private void OnSettingsSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyCardStates();

    private void OnExpandAll(object sender, RoutedEventArgs e)
    {
        Engine.UpdateSettings(s => s with { CollapsedSettings = [] });
        ApplyCardStates();
    }

    private void OnCollapseAll(object sender, RoutedEventArgs e)
    {
        var titles = _cards.Select(c => c.Title).ToArray();
        Engine.UpdateSettings(s => s with { CollapsedSettings = titles });
        ApplyCardStates();
    }

    /// <summary>Opens Settings on one card, e.g. from the privacy dashboard: clears the search, unfolds it and scrolls to it.</summary>
    public void Reveal(string title)
    {
        if (_cards.FirstOrDefault(c => c.Title == title) is not { } card) return;
        SettingsSearch.Text = "";
        if (IsCollapsed(card)) ToggleCard(card);
        ApplyCardStates();
        // The page may have only just become visible, and opening it focuses the search box (which scrolls to the top).
        // Once that has settled, focus moves to the card's header: that brings the card into view, for mouse and keyboard alike.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            UpdateLayout();
            card.Header.Focus(FocusState.Programmatic);
            var top = card.Card.TransformToVisual(CardList).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            Scroller.ChangeView(null, Math.Max(0, top - 8), null, disableAnimation: true);
        });
    }

    // ---- Extensions ----------------------------------------------------------------------------------

    private void SayExt(string text)
    {
        ExtMessage.Text = text;
        ExtMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshExtensionsAsync()
    {
        var wanted = Engine.Settings.ExtensionsEnabled;
        var running = Engine.StartedExtensions;
        ExtPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ExtRestartButton.Visibility = wanted != running ? Visibility.Visible : Visibility.Collapsed;
        ExtStatus.Visibility = wanted != running ? Visibility.Visible : Visibility.Collapsed;
        ExtStatus.Text = wanted ? "Extensions will be allowed after BrowsePocket restarts." : "Extensions will be switched off after BrowsePocket restarts. Those you added are kept.";
        if (!running) return;
        ExtList.Children.Clear();
        if (Owner == null || !await ExtensionsHost.EnsureProfileAsync(Owner.ContentHost))
        {
            ExtList.Children.Add(new TextBlock { Text = "BrowsePocket couldn't reach the web engine's profile just now. Try again in a moment.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            return;
        }
        var extensions = await ExtensionsHost.ListAsync();
        ExtList.Children.Clear();
        if (extensions.Count == 0) ExtList.Children.Add(new TextBlock { Text = "No extensions added yet.", Opacity = 0.7 });
        foreach (var extension in extensions)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = extension.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var toggle = new ToggleSwitch { IsOn = extension.IsEnabled, OnContent = "On", OffContent = "Off", MinWidth = 0 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, extension.Name + " enabled");
            toggle.Toggled += async (_, _) =>
            {
                if (_loading) return;
                try
                {
                    await extension.EnableAsync(toggle.IsOn);
                    SayExt($"{extension.Name} is {(toggle.IsOn ? "on" : "off")}. Pages already open pick the change up when they reload.");
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    SayExt("That couldn't be changed: " + ex.Message);
                }
            };
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            var remove = new Button { Content = "Remove" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove " + extension.Name);
            remove.Click += async (_, _) =>
            {
                if (Owner == null || !await Owner.ConfirmAsync($"Remove {extension.Name}?", "The extension and its data are deleted from BrowsePocket.", "Remove", "Keep it")) return;
                var problem = await ExtensionsHost.RemoveAsync(extension);
                SayExt(problem ?? $"{extension.Name} was removed.");
                await RefreshExtensionsAsync();
            };
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            ExtList.Children.Add(row);
        }
    }

    private async void OnAddExtension(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        SayExt("");
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        var (info, problem) = ExtensionsHost.Read(folder.Path);
        if (info == null)
        {
            SayExt(problem ?? "That folder can't be used.");
            return;
        }
        var lines = new StackPanel { Spacing = 6, Width = 440 };
        lines.Children.Add(new TextBlock { Text = $"{info.Name} {info.Version}".Trim(), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (info.Description.Length > 0) lines.Children.Add(new TextBlock { Text = info.Description, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        if (info.HasToolbarAction)
            lines.Children.Add(new TextBlock { Text = "BrowsePocket can't show this extension's toolbar button or popup. Features that need them may be unavailable.", TextWrapping = TextWrapping.Wrap });
        if (ExtensionManifest.IsPowerful(info))
            lines.Children.Add(new TextBlock { Text = "This extension asks for a lot of access. Only add it if you trust where it came from.", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        lines.Children.Add(new TextBlock { Text = "It will be able to:", Margin = new Thickness(0, 6, 0, 0) });
        var can = ExtensionManifest.Describe(info);
        foreach (var line in can.Count == 0 ? ["Run in the background, without access to your pages"] : can)
            lines.Children.Add(new TextBlock { Text = "•  " + line, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            Title = "Add this extension?", Content = new ScrollViewer { Content = lines, MaxHeight = 420 },
            PrimaryButtonText = "Add extension", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await Owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        await ExtensionsHost.EnsureProfileAsync(Owner.ContentHost);
        var (extension, addProblem) = await ExtensionsHost.AddAsync(folder.Path, info);
        SayExt(addProblem ?? (extension != null ? $"{extension.Name} was added. Pages already open pick it up when they reload." : "It couldn't be added."));
        await RefreshExtensionsAsync();
    }

    private async void OnRestartForExtensions(object sender, RoutedEventArgs e)
    {
        if (Owner == null || !await Owner.ConfirmAsync("Restart BrowsePocket?", "Your tabs come back as they were. Private windows close.", "Restart", "Not now")) return;
        if (!App.Current!.Restart()) SayExt("BrowsePocket couldn't restart itself. Close it and open it again.");
    }

    // ---- Read aloud ----------------------------------------------------------------------------------

    private List<string> _voiceIds = [];

    private void FillVoices(Settings s)
    {
        var voices = ReadAloud.Voices;
        _voiceIds = [""];
        VoiceChoice.Items.Clear();
        VoiceChoice.Items.Add("Automatic: one that speaks the page's language");
        foreach (var voice in voices)
        {
            _voiceIds.Add(voice.Id);
            VoiceChoice.Items.Add($"{voice.DisplayName} ({voice.Language})");
        }
        VoiceChoice.SelectedIndex = Math.Max(0, _voiceIds.IndexOf(s.ReadAloudVoice));
        RateSlider.Value = Math.Clamp(s.ReadAloudRate, 0.5, 2.5);
    }

    private void OnVoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || VoiceChoice.SelectedIndex < 0 || VoiceChoice.SelectedIndex >= _voiceIds.Count) return;
        var id = _voiceIds[VoiceChoice.SelectedIndex];
        Engine.UpdateSettings(s => s with { ReadAloudVoice = id });
    }

    private void OnRateChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        var rate = Math.Round(e.NewValue * 4) / 4;
        Engine.UpdateSettings(s => s with { ReadAloudRate = rate });
    }

    private void OnVoiceSample(object sender, RoutedEventArgs e) => Owner?.SpeakSample();

    // ---- Home, address bar, dashboard --------------------------------------------------------------

    private void OnAddressBarChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AddressBarChoice.SelectedIndex < 0) return;
        var place = AddressBarChoice.SelectedIndex == 1 ? "BOTTOM" : "TOP";
        Engine.UpdateSettings(s => s with { AddressBar = place });
    }

    private void OnStartupChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || StartupChoice.SelectedIndex < 0) return;
        var keep = StartupChoice.SelectedIndex == 1;
        Engine.UpdateSettings(s => s with { ContinueWhereLeftOff = keep });
    }

    private void OnHomeChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        HomePageRow.Visibility = HomeChoice.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        if (HomeChoice.SelectedIndex == 0)
        {
            SayHome("");
            Engine.UpdateSettings(s => s with { HomePage = "" });
        }
        else
        {
            HomePageBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnHomePageKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) OnSaveHomePage(sender, e);
    }

    private void OnSaveHomePage(object sender, RoutedEventArgs e)
    {
        var address = UrlInput.ToAddress(HomePageBox.Text.Trim());
        if (address == null || !Urls.IsWeb(address))
        {
            SayHome("Enter a web address, such as example.com or https://example.com/start.");
            return;
        }
        HomePageBox.Text = address;
        Engine.UpdateSettings(s => s with { HomePage = address });
        SayHome("Saved. Home opens " + Urls.Short(address) + ".");
    }

    private void SayHome(string text)
    {
        HomePageMessage.Text = text;
        HomePageMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnResetStats(object sender, RoutedEventArgs e)
    {
        if (Owner == null || !await Owner.ConfirmAsync("Reset the counts?", "The dashboard starts again from zero. Nothing else changes.", "Reset", "Cancel")) return;
        Engine.Stats.Clear(null);
        App.SaveStats();
        Engine.NotifySettingsChanged();
        Owner.ShowNote("Privacy counts reset");
    }

    private void OnOpenAbout(object sender, RoutedEventArgs e) => Owner?.OpenInternal(InternalPage.About);

    // ---- Themes -----------------------------------------------------------------------------------

    private void FillThemes()
    {
        var s = Engine.Settings;
        var current = Themes.Normalize(s.ThemePreset);
        var dark = ActualTheme == ElementTheme.Dark;
        ThemeGrid.Items.Clear();
        ThemeGrid.Items.Add(ThemeTile(Themes.None, "None", null, current == Themes.None, dark));
        foreach (var theme in Themes.Presets) ThemeGrid.Items.Add(ThemeTile(theme.Key, theme.Name, dark ? theme.Dark : theme.Light, current == theme.Key, dark));
        var hasPicture = s.HomeBackgroundImage.Length > 0 && File.Exists(s.HomeBackgroundImage);
        BackgroundStatus.Text = hasPicture ? "A picture is set. It shows instead of the theme's colours." : "No picture: the new-tab page uses the theme's colours.";
        RemoveBackgroundButton.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement ThemeTile(string key, string name, Rgb[]? colours, bool chosen, bool dark)
    {
        Microsoft.UI.Xaml.Media.Brush fill;
        if (colours == null)
        {
            fill = Brush("PocketBackground");
        }
        else
        {
            var gradient = new Microsoft.UI.Xaml.Media.LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
            for (var i = 0; i < colours.Length; i++)
                gradient.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = Windows.UI.Color.FromArgb(255, colours[i].R, colours[i].G, colours[i].B), Offset = colours.Length == 1 ? 0 : (double)i / (colours.Length - 1) });
            fill = gradient;
        }
        var accent = colours == null ? null : Themes.Find(key)?.Accent;
        var swatch = accent == null ? (Rgb?)null : Accents.Build(accent, dark).Primary;
        var box = new Grid { Width = 112, Height = 72, CornerRadius = new CornerRadius(14), Background = fill, BorderThickness = new Thickness(chosen ? 2 : 1) };
        box.BorderBrush = Brush(chosen ? "PocketPrimary" : "PocketOutline");
        if (swatch is { } dot)
        {
            box.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 18, Height = 18, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, dot.R, dot.G, dot.B)),
            });
        }
        if (chosen) box.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 14, Margin = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top });
        var label = new TextBlock { Text = name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
        var tile = new StackPanel { Spacing = 4, Tag = key, Children = { box, label } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, chosen ? name + " theme, selected" : name + " theme");
        return tile;
    }

    /// <summary>A Pocket colour for this page's theme (the app's resources alone would give the wrong theme's colour).</summary>
    private Microsoft.UI.Xaml.Media.Brush Brush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[ActualTheme == ElementTheme.Dark ? "Dark" : "Light"])[key];

    private void OnThemePresetClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FrameworkElement { Tag: string key }) return;
        var theme = Themes.Find(key);
        Engine.UpdateSettings(s => theme == null ? s with { ThemePreset = Themes.None } : s with { ThemePreset = theme.Key, AccentColor = theme.Accent });
        FillThemes();
        FillAccents(Engine.Settings.AccentColor);
    }

    private async void OnChooseBackground(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (var type in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        try
        {
            var info = new FileInfo(file.Path);
            if (info.Length > 25 * 1024 * 1024)
            {
                await Owner.MessageAsync("That picture is too large", "Choose a picture under 25 MB.");
                return;
            }
            var folder = Path.Combine(Engine.DataDirectory, "backgrounds");
            Directory.CreateDirectory(folder);
            // A new name each time, so the page never shows a cached copy of the previous picture.
            var target = Path.Combine(folder, $"home-{DateTime.Now:yyyyMMddHHmmss}{info.Extension.ToLowerInvariant()}");
            await Task.Run(() => File.Copy(file.Path, target, overwrite: true));
            var old = Engine.Settings.HomeBackgroundImage;
            Engine.UpdateSettings(s => s with { HomeBackgroundImage = target });
            DeleteBackground(old);
            FillThemes();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Owner.MessageAsync("Couldn't use that picture", ex.Message);
        }
    }

    private void OnRemoveBackground(object sender, RoutedEventArgs e)
    {
        var old = Engine.Settings.HomeBackgroundImage;
        Engine.UpdateSettings(s => s with { HomeBackgroundImage = "" });
        DeleteBackground(old);
        FillThemes();
    }

    /// <summary>Removes a copied picture, only ever one inside BrowsePocket's own backgrounds folder.</summary>
    private static void DeleteBackground(string path)
    {
        if (path.Length == 0) return;
        var folder = Path.GetFullPath(Path.Combine(Engine.DataDirectory, "backgrounds")) + Path.DirectorySeparatorChar;
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) File.Delete(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Engine.Log($"Old background not removed: {e.Message}");
        }
    }

    // ---- Secure DNS ------------------------------------------------------------------------------

    private void FillDns(SecureDnsSettings saved)
    {
        var dns = saved.Normalized();
        DnsChoice.SelectedIndex = Math.Max(0, SecureDnsSettings.Modes.ToList().IndexOf(dns.Mode));
        DnsCustom.Text = dns.Custom;
        ShowDnsFields();
        UpdateDnsStatus();
    }

    private string ChosenDnsMode => SecureDnsSettings.Modes[Math.Max(0, DnsChoice.SelectedIndex)];

    private void ShowDnsFields() => DnsCustom.Visibility = ChosenDnsMode == "CUSTOM" ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateDnsStatus()
    {
        var saved = (Engine.Settings.SecureDns ?? new SecureDnsSettings()).Normalized();
        var pending = saved.Address() != Engine.StartedSecureDns.Address();
        // Never claims encryption that isn't in force: a choice that couldn't be applied says so.
        DnsStatus.Text = Engine.SecureDnsProblem is { } problem ? problem
            : pending ? $"In use now: {Engine.StartedSecureDns.Describe()}. After a restart: {saved.Describe()}."
            : $"In use: {saved.Describe()}.";
        DnsRestartButton.Visibility = pending || Engine.SecureDnsProblem != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDnsChoiceChanged(object sender, SelectionChangedEventArgs e) => ShowDnsFields();

    private void OnSaveDns(object sender, RoutedEventArgs e)
    {
        var dns = new SecureDnsSettings { Mode = ChosenDnsMode, Custom = DnsCustom.Text }.Normalized();
        if (dns.Problem() is { } problem)
        {
            SayDns(problem);
            return;
        }
        Engine.UpdateSettings(s => s with { SecureDns = dns });
        UpdateDnsStatus();
        SayDns(dns.Address() == Engine.StartedSecureDns.Address() ? "Saved. Nothing changes: this is the choice in use." : "Saved. Restart BrowsePocket to use it.");
    }

    private void SayDns(string text)
    {
        DnsMessage.Text = text;
        DnsMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnRestartForDns(object sender, RoutedEventArgs e)
    {
        if (Owner == null || !await Owner.ConfirmAsync("Restart BrowsePocket?", "Your tabs come back as they were. Private windows close.", "Restart", "Not now")) return;
        if (!App.Current!.Restart()) SayDns("BrowsePocket couldn't restart itself. Close it and open it again.");
    }

    // ---- Proxy ------------------------------------------------------------------------------------

    private void FillProxy(ProxySettings saved)
    {
        var p = saved.Normalized();
        ProxyModeChoice.SelectedIndex = Math.Max(0, ProxySettings.Modes.ToList().IndexOf(p.Mode));
        ProxyScheme.SelectedItem = p.Scheme;
        ProxyHost.Text = p.Host;
        ProxyPort.Value = p.Port;
        ProxyBypass.Text = p.Bypass;
        ProxyPac.Text = p.PacUrl;
        ShowProxyFields();
        UpdateProxyStatus();
    }

    private void ShowProxyFields()
    {
        var mode = ProxySettings.Modes[Math.Max(0, ProxyModeChoice.SelectedIndex)];
        ProxyManual.Visibility = mode == "MANUAL" ? Visibility.Visible : Visibility.Collapsed;
        ProxyPac.Visibility = mode == "PAC" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateProxyStatus()
    {
        var saved = Engine.Settings.Proxy.Normalized();
        var pending = saved != Engine.StartedProxy;
        ProxyStatus.Text = pending
            ? $"In use now: {Engine.StartedProxy.Describe()}. After a restart: {saved.Describe()}."
            : $"In use: {saved.Describe()}.";
        ProxyRestartButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnProxyModeChanged(object sender, SelectionChangedEventArgs e) => ShowProxyFields();

    private void OnSaveProxy(object sender, RoutedEventArgs e)
    {
        var proxy = new ProxySettings
        {
            Mode = ProxySettings.Modes[Math.Max(0, ProxyModeChoice.SelectedIndex)],
            Scheme = ProxyScheme.SelectedItem as string ?? "http",
            Host = ProxyHost.Text,
            Port = double.IsNaN(ProxyPort.Value) ? 0 : (int)ProxyPort.Value,
            Bypass = ProxyBypass.Text,
            PacUrl = ProxyPac.Text,
        }.Normalized();
        if (proxy.Problem() is { } problem)
        {
            SayProxy(problem);
            return;
        }
        Engine.UpdateSettings(s => s with { Proxy = proxy });
        UpdateProxyStatus();
        SayProxy(proxy == Engine.StartedProxy ? "Saved. Nothing changes: this is the proxy in use." : "Saved. Restart BrowsePocket to use it.");
    }

    private void SayProxy(string text)
    {
        ProxyMessage.Text = text;
        ProxyMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnRestartForProxy(object sender, RoutedEventArgs e)
    {
        if (Owner == null || !await Owner.ConfirmAsync("Restart BrowsePocket?", "Your tabs come back as they were. Private windows close.", "Restart", "Not now")) return;
        if (!App.Current!.Restart()) SayProxy("BrowsePocket couldn't restart itself. Close it and open it again.");
    }

    private void FillCustomEngines(List<SearchEngine> engines)
    {
        CustomEngines.Children.Clear();
        foreach (var engine in engines.Where(e => !e.IsBuiltIn))
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = $"{engine.Name} · {engine.SearchUrl}", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) =>
            {
                Engine.Data.SearchEngines.Delete(engine.Id);
                if (Engine.Settings.SearchEngineId == engine.Id) Engine.UpdateSettings(s => s with { SearchEngineId = 1 });
                Refresh();
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            CustomEngines.Children.Add(row);
        }
    }

    private void FillSites()
    {
        SiteList.Children.Clear();
        var sites = Engine.Data.Sites.All();
        ResetSitesButton.Visibility = sites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (sites.Count == 0)
        {
            SiteList.Children.Add(new TextBlock { Text = "No site settings yet.", Opacity = 0.7 });
            return;
        }
        foreach (var site in sites)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = Urls.Short(site.Origin), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = Summary(site), FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            row.Children.Add(text);
            var reset = new Button { Content = "Reset", VerticalAlignment = VerticalAlignment.Center };
            reset.Click += (_, _) =>
            {
                Engine.Data.Sites.Reset(site.Origin);
                FillSites();
            };
            Grid.SetColumn(reset, 1);
            row.Children.Add(reset);
            SiteList.Children.Add(row);
        }
    }

    private static string Summary(SiteSettings s)
    {
        var parts = new List<string>();
        if (s.Blocking == false) parts.Add("Blocking off");
        if (s.Javascript == false) parts.Add("JavaScript off");
        if (s.Popups == true) parts.Add("Pop-ups allowed");
        void Permission(string name, bool? value)
        {
            if (value != null) parts.Add($"{name} {(value.Value ? "allowed" : "blocked")}");
        }
        Permission("Camera", s.Camera);
        Permission("Microphone", s.Microphone);
        Permission("Location", s.Location);
        Permission("Notifications", s.Notifications);
        Permission("Clipboard", s.Clipboard);
        Permission("Autoplay", s.Autoplay);
        if (s.TextZoom is { } zoom && zoom != 100) parts.Add($"Text size {zoom}%");
        return parts.Count == 0 ? "From the phone app" : string.Join(" · ", parts);
    }

    private void FillDefaultBrowser()
    {
        bool isDefault;
        try
        {
            isDefault = DefaultBrowserService.IsDefault;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException)
        {
            isDefault = false;
        }
        DefaultStatus.Text = isDefault ? "BrowsePocket is your default browser." : "BrowsePocket isn't your default browser.";
        MakeDefaultButton.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FillAbout()
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";
        AppVersion.Text = $"BrowsePocket {version} — features, design and blocking. Updated with the app{(DefaultBrowserService.IsPackaged ? " from the Microsoft Store" : "")}.";
        string engine;
        try
        {
            engine = CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "not installed";
        }
        catch (Exception e) when (e is FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            engine = "not installed";
        }
        EngineVersion.Text = $"Microsoft Edge WebView2 {engine} — draws pages and fixes web security. Updated by Microsoft, separately.";
        var last = Engine.Settings.LastBackup;
        LastBackup.Text = last > 0 ? $"Last backup: {DateTimeOffset.FromUnixTimeMilliseconds(last).ToLocalTime():g}" : "No backup made on this PC yet.";
    }

    // ---- Handlers ------------------------------------------------------------------------------

    // ---- New tab page: weather and news ----------------------------------------------------------

    private void FillNewTab()
    {
        var s = Engine.Settings;
        CalendarToggle.IsOn = s.ShowCalendar;
        WeekStartChoice.SelectedIndex = s.CalendarWeekStart switch { "MONDAY" => 1, "SUNDAY" => 2, _ => 0 };
        WeekStartChoice.Visibility = s.ShowCalendar ? Visibility.Visible : Visibility.Collapsed;
        TasksToggle.IsOn = s.ShowTasks;
        DoneTasksBox.IsChecked = s.ShowDoneTasks;
        DoneTasksBox.Visibility = ClearDoneTasksButton.Visibility = s.ShowTasks ? Visibility.Visible : Visibility.Collapsed;
        NotesToggle.IsOn = s.ShowNotes;
        NoteColorChoice.SelectedIndex = Math.Max(0, Array.IndexOf(WidgetData.NoteColors, s.NoteColor));
        NoteColorChoice.Visibility = s.ShowNotes ? Visibility.Visible : Visibility.Collapsed;
        CurrencyToggle.IsOn = s.ShowCurrency;
        var (from, to) = WidgetData.Currencies(s);
        foreach (var box in new[] { CurrencyFromChoice, CurrencyToChoice })
        {
            if (box.Items.Count == 0) foreach (var (code, name) in BrowsePocket.Home.ExchangeRates.Currencies) box.Items.Add($"{code} · {name}");
        }
        CurrencyFromChoice.SelectedIndex = WidgetData.CurrencyIndex(from);
        CurrencyToChoice.SelectedIndex = WidgetData.CurrencyIndex(to);
        CurrencyDefaults.Visibility = s.ShowCurrency ? Visibility.Visible : Visibility.Collapsed;
        TipToggle.IsOn = s.ShowTip;
        WeatherToggle.IsOn = s.ShowWeather;
        WeatherOptions.Visibility = s.ShowWeather ? Visibility.Visible : Visibility.Collapsed;
        WeatherPlaceLabel.Text = s.WeatherPlace is { } place ? "Place: " + place.Label : "No place chosen yet. Search for a city below.";
        UnitsChoice.SelectedIndex = s.WeatherFahrenheit ? 1 : 0;
        NewsToggle.IsOn = s.ShowNews;
        NewsOptions.Visibility = s.ShowNews ? Visibility.Visible : Visibility.Collapsed;
        NewsSourceList.Children.Clear();
        var chosen = BrowsePocket.Feeds.NewsSources.Effective(s.NewsFeeds);
        var shown = BrowsePocket.Feeds.NewsSources.Presets.Select(p => p.Url).Concat(chosen.Where(u => !BrowsePocket.Feeds.NewsSources.Presets.Any(p => p.Url.Equals(u, StringComparison.OrdinalIgnoreCase)))).ToList();
        foreach (var url in shown)
        {
            var box = new CheckBox { Content = BrowsePocket.Feeds.NewsSources.NameFor(url), IsChecked = chosen.Contains(url, StringComparer.OrdinalIgnoreCase), Tag = url, MinHeight = 32 };
            ToolTipService.SetToolTip(box, url);
            box.Click += OnNewsSourceClicked;
            NewsSourceList.Children.Add(box);
        }
    }

    // ---- Tabs and keyboard shortcuts ----------------------------------------------------------------

    private void OnTabsChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TabsChoice.SelectedIndex < 0) return;
        var side = TabsChoice.SelectedIndex == 1;
        NarrowTabsBox.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        Engine.UpdateSettings(s => s with { VerticalTabs = side });
    }

    private void OnNarrowTabsClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var narrow = NarrowTabsBox.IsChecked == true;
        Engine.UpdateSettings(s => s with { VerticalTabsNarrow = narrow });
    }

    /// <summary>Every command under its group, with its keys and a Change button.</summary>
    private void FillShortcuts()
    {
        var changed = Engine.Settings.Shortcuts;
        ShortcutList.Children.Clear();
        foreach (var group in BrowsePocket.Browser.Shortcuts.Commands.GroupBy(c => c.Group))
        {
            ShortcutList.Children.Add(new TextBlock
            {
                Text = group.Key, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4),
            });
            foreach (var command in group)
            {
                var keys = BrowsePocket.Browser.Shortcuts.Text(changed, command.Id);
                var isChanged = changed != null && changed.ContainsKey(command.Id);
                var row = new Grid { ColumnSpacing = 12, MinHeight = 40 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = command.Name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                var shown = new TextBlock
                {
                    Text = keys.Length > 0 ? keys : "None", VerticalAlignment = VerticalAlignment.Center, Opacity = keys.Length > 0 ? 1 : 0.6,
                    FontWeight = isChanged ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                };
                if (isChanged) ToolTipService.SetToolTip(shown, "Changed from the default (" + (command.Defaults.Length > 0 ? string.Join(", ", command.Defaults) : "none") + ")");
                Grid.SetColumn(shown, 1);
                row.Children.Add(shown);
                var change = new Button { Content = "Change", MinWidth = 80 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(change, $"Change the shortcut for {command.Name}, now {(keys.Length > 0 ? keys : "none")}");
                var info = command;
                change.Click += async (_, _) =>
                {
                    if (Owner == null || !await Owner.EditShortcutAsync(info)) return;
                    FillShortcuts();
                    // The list was drawn again: the focus goes back to this command's button.
                    ShortcutList.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())
                        .FirstOrDefault(b => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(b).StartsWith($"Change the shortcut for {info.Name},", StringComparison.Ordinal))
                        ?.Focus(FocusState.Programmatic);
                };
                Grid.SetColumn(change, 2);
                row.Children.Add(change);
                ShortcutList.Children.Add(row);
            }
        }
    }

    private async void OnResetShortcuts(object sender, RoutedEventArgs e)
    {
        if (Engine.Settings.Shortcuts is not { Count: > 0 })
        {
            Owner?.ShowNote("All shortcuts are already the defaults");
            return;
        }
        if (Owner != null && !await Owner.ConfirmAsync("Reset all shortcuts?", "Every command goes back to its default keys.", "Reset", "Cancel")) return;
        Engine.UpdateSettings(s => s with { Shortcuts = [] });
        FillShortcuts();
        Owner?.ShowNote("Shortcuts reset");
    }

    private void OnWeekStartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || WeekStartChoice.SelectedIndex < 0) return;
        var start = WeekStartChoice.SelectedIndex switch { 1 => "MONDAY", 2 => "SUNDAY", _ => "AUTO" };
        Engine.UpdateSettings(s => s with { CalendarWeekStart = start });
    }

    private void OnDoneTasksClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var keep = DoneTasksBox.IsChecked == true;
        Engine.UpdateSettings(s => s with { ShowDoneTasks = keep });
    }

    private void OnClearDoneTasks(object sender, RoutedEventArgs e)
    {
        var removed = WidgetData.ClearDoneTasks();
        Owner?.ShowNote(removed switch { 0 => "No ticked-off tasks to remove", 1 => "1 task removed", _ => $"{removed} tasks removed" });
    }

    private void OnNoteColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || NoteColorChoice.SelectedIndex < 0) return;
        var color = WidgetData.NoteColors[NoteColorChoice.SelectedIndex];
        Engine.UpdateSettings(s => s with { NoteColor = color });
    }

    private void OnCurrencyDefaultChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CurrencyFromChoice.SelectedIndex < 0 || CurrencyToChoice.SelectedIndex < 0) return;
        var from = BrowsePocket.Home.ExchangeRates.Currencies[CurrencyFromChoice.SelectedIndex].Code;
        var to = BrowsePocket.Home.ExchangeRates.Currencies[CurrencyToChoice.SelectedIndex].Code;
        Engine.UpdateSettings(s => s with { CurrencyFrom = from, CurrencyTo = to });
    }

    private void OnNewsSourceClicked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var urls = NewsSourceList.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        if (urls.Length > BrowsePocket.Feeds.NewsSources.MaxFeeds)
        {
            ((CheckBox)sender).IsChecked = false;
            SayFeed($"Pick up to {BrowsePocket.Feeds.NewsSources.MaxFeeds} sources.");
            return;
        }
        SayFeed("");
        Engine.UpdateSettings(s => s with { NewsFeeds = urls });
    }

    private void OnFeedAddressKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) OnAddFeed(sender, e);
    }

    private void OnAddFeed(object sender, RoutedEventArgs e)
    {
        var url = FeedAddress.Text.Trim();
        if (!BrowsePocket.Feeds.NewsSources.IsAcceptableUrl(url))
        {
            SayFeed("That needs to be a public https address, such as https://example.com/feed.xml.");
            return;
        }
        var current = BrowsePocket.Feeds.NewsSources.Effective(Engine.Settings.NewsFeeds);
        if (current.Contains(url, StringComparer.OrdinalIgnoreCase)) { SayFeed("That feed is already on the list."); return; }
        if (current.Count >= BrowsePocket.Feeds.NewsSources.MaxFeeds) { SayFeed($"Pick up to {BrowsePocket.Feeds.NewsSources.MaxFeeds} sources."); return; }
        FeedAddress.Text = "";
        SayFeed("Added.");
        Engine.UpdateSettings(s => s with { NewsFeeds = [.. current, url] });
        FillNewTab();
    }

    private void SayFeed(string text)
    {
        FeedMessage.Text = text;
        FeedMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUnitsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || UnitsChoice.SelectedIndex < 0) return;
        var fahrenheit = UnitsChoice.SelectedIndex == 1;
        Engine.UpdateSettings(s => s with { WeatherFahrenheit = fahrenheit });
    }

    private void OnPlaceSearchKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) OnPlaceSearch(sender, e);
    }

    private async void OnPlaceSearch(object sender, RoutedEventArgs e)
    {
        var query = PlaceSearch.Text.Trim();
        if (query.Length < 2) return;
        PlaceMessage.Text = "Searching…";
        PlaceMessage.Visibility = Visibility.Visible;
        PlaceResults.Visibility = Visibility.Collapsed;
        try
        {
            var places = await Engine.Feeds.SearchPlacesAsync(query);
            PlaceResults.ItemsSource = places.Select(p => new PlaceRow(p)).ToList();
            PlaceResults.Visibility = places.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            PlaceMessage.Text = places.Count > 0 ? "Choose your place:" : "No place found with that name.";
        }
        catch (InvalidDataException ex)
        {
            PlaceMessage.Text = ex.Message;
        }
    }

    private void OnPlaceClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PlaceRow row) return;
        var place = row.Place;
        PlaceResults.Visibility = Visibility.Collapsed;
        PlaceMessage.Visibility = Visibility.Collapsed;
        PlaceSearch.Text = "";
        Engine.UpdateSettings(s => s with { WeatherPlace = place });
        FillNewTab();
    }

    /// <summary>A search result in the list: shows the place's full name.</summary>
    private sealed class PlaceRow(BrowsePocket.Feeds.WeatherPlace place)
    {
        public BrowsePocket.Feeds.WeatherPlace Place { get; } = place;
        public override string ToString() => Place.Label;
    }

    // ---- AI -----------------------------------------------------------------------------------------

    private void FillAi()
    {
        var ai = Engine.Ai;
        AiStatus.Text = ai.HasKey ? $"On · Key saved, ending {ai.KeyEnding} · {ai.Model}" : "Off · Add an OpenAI key to turn on";
        AiKeyBox.Password = "";
        AiKeyBox.PlaceholderText = ai.HasKey ? $"Saved, ending {ai.KeyEnding}. Type a new key to replace it." : "sk-…";
        AiModelBox.Text = ai.Model;
        AiRemoveButton.Visibility = ai.HasKey ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SayAi(string text)
    {
        AiMessage.Text = text;
        AiMessage.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAiSave(object sender, RoutedEventArgs e)
    {
        try
        {
            Engine.Ai.Save(AiKeyBox.Password, AiModelBox.Text);
            FillAi();
            SayAi(Engine.Ai.HasKey ? "Saved." : "Add a key to turn AI on.");
            Engine.NotifySettingsChanged();
        }
        catch (BrowsePocket.Ai.AiException ex)
        {
            SayAi(ex.Message);
        }
    }

    private async void OnAiTest(object sender, RoutedEventArgs e)
    {
        AiTestButton.IsEnabled = false;
        AiTesting.IsActive = true;
        AiTesting.Visibility = Visibility.Visible;
        try
        {
            SayAi(await Engine.Ai.TestAsync(AiKeyBox.Password, AiModelBox.Text));
        }
        catch (BrowsePocket.Ai.AiException ex)
        {
            SayAi(ex.Message);
        }
        finally
        {
            AiTesting.IsActive = false;
            AiTesting.Visibility = Visibility.Collapsed;
            AiTestButton.IsEnabled = true;
        }
    }

    private async void OnAiRemove(object sender, RoutedEventArgs e)
    {
        if (Owner != null && !await Owner.ConfirmAsync("Remove the OpenAI key?", "AI actions disappear until you add a key again. Your OpenAI account isn't changed.", "Remove", "Keep it")) return;
        Engine.Ai.Remove();
        FillAi();
        SayAi("Removed.");
        Engine.NotifySettingsChanged();
    }

    // ---- Accent colour --------------------------------------------------------------------------

    private const string CustomTile = "CUSTOM";

    /// <summary>One round swatch per accent, then "Windows accent" and "Custom…"; a tick marks the chosen one.</summary>
    private void FillAccents(string choice)
    {
        var current = Accents.Normalize(choice);
        var dark = ActualTheme == ElementTheme.Dark;
        AccentGrid.Items.Clear();
        foreach (var preset in Accents.Presets) AccentGrid.Items.Add(Swatch(preset.Key, preset.Name, Accents.Build(preset.Key, dark).Primary, current == preset.Key, null));
        AccentGrid.Items.Add(Swatch(Accents.Windows, "Windows accent", Appearance.WindowsAccent(), current == Accents.Windows, "\uE770"));
        var customChosen = current.StartsWith('#');
        var customColour = customChosen ? Accents.Build(current, dark).Primary : new Rgb(128, 128, 128);
        AccentGrid.Items.Add(Swatch(CustomTile, "Custom colour…", customColour, customChosen, "\uE790"));
        AccentName.Text = Accents.NameOf(current);
    }

    private static UIElement Swatch(string key, string name, Rgb colour, bool chosen, string? glyph)
    {
        var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, colour.R, colour.G, colour.B));
        var tile = new Grid { Width = 40, Height = 40, Tag = key };
        tile.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 30, Height = 30, Fill = brush });
        // The mark takes whichever of black and white reads better on the swatch.
        var mark = Accents.Contrast(colour, new Rgb(255, 255, 255)) >= Accents.Contrast(colour, new Rgb(0, 0, 0)) ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var markBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(mark);
        if (chosen) tile.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 15, Foreground = markBrush });
        else if (glyph != null) tile.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = markBrush });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, chosen ? name + ", selected" : name);
        ToolTipService.SetToolTip(tile, name);
        return tile;
    }

    private async void OnAccentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FrameworkElement { Tag: string key }) return;
        if (key == CustomTile)
        {
            var picked = await PickCustomAccentAsync();
            if (picked == null) return;
            key = picked;
        }
        Engine.UpdateSettings(s => s with { AccentColor = key });
        FillAccents(key);
    }

    /// <summary>A colour picker in a dialog; returns "#RRGGBB", or null when cancelled.</summary>
    private async Task<string?> PickCustomAccentAsync()
    {
        if (Owner == null) return null;
        var current = Accents.Normalize(Engine.Settings.AccentColor);
        var start = Accents.TryParseHex(current, out var rgb) ? rgb : Accents.Build(current, ActualTheme == ElementTheme.Dark, Appearance.WindowsAccent()).Primary;
        var picker = new ColorPicker
        {
            Color = Windows.UI.Color.FromArgb(255, start.R, start.G, start.B),
            IsAlphaEnabled = false, IsHexInputVisible = true, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = false,
        };
        var dialog = new ContentDialog { Title = "Custom accent color", Content = picker, PrimaryButtonText = "Use this color", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await Owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        return new Rgb(picker.Color.R, picker.Color.G, picker.Color.B).Hex;
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var theme = ThemeChoice.SelectedIndex switch { 1 => "LIGHT", 2 => "DARK", _ => "SYSTEM" };
        Engine.UpdateSettings(s => s with { Theme = theme });
    }

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || EngineChoice.SelectedItem is not SearchEngine engine) return;
        Engine.UpdateSettings(s => s with { SearchEngineId = engine.Id });
    }

    private async void OnAddEngine(object sender, RoutedEventArgs e)
    {
        var name = EngineName.Text.Trim();
        var url = EngineUrl.Text.Trim();
        if (name.Length == 0 || !SearchEngine.IsValidTemplate(url))
        {
            if (Owner != null) await Owner.MessageAsync("Check the address", "Give the engine a name, and an http or https address with %s where the search words go.");
            return;
        }
        var id = Engine.Data.SearchEngines.Add(name, url);
        Engine.UpdateSettings(s => s with { SearchEngineId = id });
        EngineName.Text = EngineUrl.Text = "";
        Refresh();
    }

    private async void OnToggle(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var toggle = (ToggleSwitch)sender;
        var on = toggle.IsOn;
        if ((string)toggle.Tag == "smartscreen" && !on && Owner != null &&
            !await Owner.ConfirmAsync("Turn off SmartScreen?", "BrowsePocket will no longer warn you about phishing sites and malware downloads.", "Turn off", "Keep it on"))
        {
            _loading = true;
            toggle.IsOn = true;
            _loading = false;
            return;
        }
        // A widget switched on here goes last on the home page, as it does from Add widget there.
        var widget = (string)toggle.Tag == "dashboard" ? BrowsePocket.Home.Widgets.Privacy : (string)toggle.Tag;
        if (BrowsePocket.Home.Widgets.Find(widget) != null)
        {
            Engine.UpdateSettings(s => on ? BrowsePocket.Home.Widgets.Add(s, widget) : BrowsePocket.Home.Widgets.WithOn(s, widget, false));
            _loading = true;
            try { FillNewTab(); }
            finally { _loading = false; }
            return;
        }
        Engine.UpdateSettings(s => (string)toggle.Tag switch
        {
            "suggestions" => s with { SearchSuggestions = on },
            "blocking" => s with { Blocking = on },
            "banners" => s with { HideCookieBanners = on },
            "stripparams" => s with { StripTrackingParams = on },
            "https" => s with { HttpsOnly = on },
            "cookies3p" => s with { Block3pCookies = on },
            "passwords" => s with { SavePasswords = on },
            "gpc" => s with { Gpc = on },
            "smartscreen" => s with { SafeBrowsing = on },
            "lookalike" => s with { LookalikeWarnings = on },
            "weather" => s with { ShowWeather = on },
            "news" => s with { ShowNews = on },
            "idmdownloads" => s with { SendDownloadsToIdm = on },
            "idmbar" => s with { IdmMediaBar = on },
            "clearonexit" => s with { ClearHistoryOnExit = on },
            "clearcookiesonexit" => s with { ClearCookiesOnExit = on },
            "clearcacheonexit" => s with { ClearCacheOnExit = on },
            "devtools" => s with { DevToolsEnabled = on },
            "askwhere" => s with { AskWhereToSave = on },
            "serif" => s with { ReaderSerif = on },
            "winlock" => s with { LockOnWindowsLock = on },
            "tint" => s with { TintedChrome = on },
            "notify" => s with { WebNotifications = on },
            "extensions" => s with { ExtensionsEnabled = on },
            "freememory" => s with { FreeIdleTabMemory = on },
            "savepower" => s with { SavePowerOnBattery = on },
            "homebutton" => s with { ShowHomeButton = on },
            "dashboard" => s with { ShowPrivacyDashboard = on },
            "stats" => s with { KeepPrivacyStats = on },
            _ => s,
        });
    }

    private async void OnAppLockToggled(object sender, RoutedEventArgs e)
    {
        if (_loading || Owner == null) return;
        var on = AppLockToggle.IsOn;
        if (on == Engine.Settings.AppLock && on == LockService.HasPin) return;
        void Reset(bool value)
        {
            _loading = true;
            AppLockToggle.IsOn = value;
            _loading = false;
        }
        if (on)
        {
            var pin = await LockDialogs.AskNewPinAsync(Owner, "Set a PIN for BrowsePocket");
            if (pin == null)
            {
                Reset(false);
                return;
            }
            await LockService.SetPinAsync(pin);
            Engine.UpdateSettings(s => s with { AppLock = true });
        }
        else
        {
            if (!await LockDialogs.AskCurrentPinAsync(Owner, "Turn off the app lock?", "Enter your PIN to turn the lock off."))
            {
                Reset(true);
                return;
            }
            LockService.ClearPin();
            Engine.UpdateSettings(s => s with { AppLock = false });
        }
        LockOptions.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLockMethodChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var method = LockMethodChoice.SelectedIndex == 1 ? "PIN" : "HELLO";
        Engine.UpdateSettings(s => s with { LockMethod = method });
    }

    private async void OnChangePin(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        if (!await LockDialogs.AskCurrentPinAsync(Owner, "Change your PIN", "Enter your current PIN first.")) return;
        var pin = await LockDialogs.AskNewPinAsync(Owner, "Choose a new PIN");
        if (pin == null) return;
        await LockService.SetPinAsync(pin);
        Owner.ShowNote("PIN changed");
    }

    private void OnLockNowFromSettings(object sender, RoutedEventArgs e) => LockService.Lock();

    private void OnBarChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var mode = BarChoice.SelectedIndex switch { 0 => "NEVER", 2 => "ALWAYS", _ => "NEWTAB" };
        Engine.UpdateSettings(s => s with { BookmarksBar = mode });
    }

    private void OnReaderThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ReaderThemeChoice.SelectedItem is not string theme) return;
        Engine.UpdateSettings(s => s with { ReaderTheme = theme });
    }

    private void OnReaderSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_loading) return;
        var size = (int)e.NewValue;
        Engine.UpdateSettings(s => s with { ReaderFontSize = size });
    }

    private async void OnResetSites(object sender, RoutedEventArgs e)
    {
        if (Owner == null || !await Owner.ConfirmAsync("Reset all site settings?", "Every site goes back to your general settings.", "Reset", "Cancel")) return;
        Engine.Data.Sites.Clear();
        FillSites();
    }

    private async void OnClearData(object sender, RoutedEventArgs e)
    {
        if (Owner != null) await ClearBrowsingDataAsync(Owner);
    }

    private async void OnMakeDefault(object sender, RoutedEventArgs e)
    {
        if (Owner != null) await MakeDefaultAsync(Owner);
    }

    /// <summary>Make default: lists BrowsePocket with Windows if needed (after asking), then opens Default apps, where Windows has the person confirm.</summary>
    public static async Task MakeDefaultAsync(BrowserWindow owner)
    {
        if (!DefaultBrowserService.IsRegistered)
        {
            if (!await owner.ConfirmAsync("Add BrowsePocket to Windows' browser list?",
                    "Windows lists browsers that registered for web links. BrowsePocket adds itself for your account only, then opens Default apps so you can choose it.",
                    "Continue", "Cancel"))
                return;
            try
            {
                DefaultBrowserService.Register();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                await owner.MessageAsync("Couldn't register BrowsePocket", ex.Message);
                return;
            }
        }
        await DefaultBrowserService.OpenSettingsAsync();
    }

    // ---- Backup and restore (FR-38) ---------------------------------------------------------

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var password = BackupPassword.Password;
        if (password.Length is > 0 and < BackupFile.MinPassword)
        {
            await Owner.MessageAsync("Password too short", $"Use at least {BackupFile.MinPassword} characters, or leave it empty for a backup without a password.");
            return;
        }
        var picker = new FileSavePicker { SuggestedFileName = $"BrowsePocket {DateTime.Now:yyyy-MM-dd}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("BrowsePocket backup", ["." + BackupFile.Extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        var history = BackupHistory.IsChecked == true;
        var archives = BackupArchives.IsChecked == true;
        var settings = Engine.Settings;
        try
        {
            await Task.Run(() =>
            {
                using var output = File.Create(file.Path);
                Engine.Data.Backup(output, settings, history, archives, password);
            });
            Engine.UpdateSettings(s => s with { LastBackup = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            BackupPassword.Password = "";
            Owner.ShowNote($"Backed up to {file.Name}");
            FillAbout();
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException)
        {
            await Owner.MessageAsync("Backup failed", ex.Message);
        }
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("." + BackupFile.Extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;

        var password = new PasswordBox { Header = "Password, if the backup has one" };
        var mode = new RadioButtons { Header = "How to restore", SelectedIndex = 0, Items = { "Merge: keep what's here and add what's missing", "Replace: clear bookmarks, reading list and site settings first" } };
        var dialog = new ContentDialog
        {
            Title = $"Restore {file.Name}?",
            Content = new StackPanel { Spacing = 12, Width = 420, Children = { password, mode } },
            PrimaryButtonText = "Restore",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        var replace = mode.SelectedIndex == 1;
        var current = Engine.Settings;
        try
        {
            var result = await Task.Run(() =>
            {
                using var input = File.OpenRead(file.Path);
                return Engine.Data.Restore(input, password.Password, replace, current);
            });
            Engine.UpdateSettings(_ => result.Settings);
            Owner.ShowNote($"Restored: {result.Bookmarks} bookmarks, {result.ReadingList} reading list items, {result.History} history entries added");
            Refresh();
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            await Owner.MessageAsync("Couldn't restore that backup", ex.Message);
        }
    }

    // ---- Clear browsing data (FR-18) ---------------------------------------------------------

    /// <summary>Clears chosen kinds of data for a time range, in BrowsePocket's database and in WebView2's normal profile.</summary>
    public static async Task ClearBrowsingDataAsync(BrowserWindow owner)
    {
        var range = new ComboBox { Header = "Time range", SelectedIndex = 0, ItemsSource = new[] { "Last hour", "Last 24 hours", "Last 7 days", "All time" }, MinWidth = 200 };
        var history = new CheckBox { Content = "History", IsChecked = true };
        var cookies = new CheckBox { Content = "Cookies and site data (signs you out of most sites)", IsChecked = true };
        var cache = new CheckBox { Content = "Cached images and files", IsChecked = true };
        var passwords = new CheckBox { Content = "Saved passwords (in BrowsePocket's profile)", IsChecked = false };
        var forms = new CheckBox { Content = "Saved form entries (names, addresses and other things you typed)", IsChecked = false };
        var downloads = new CheckBox { Content = "Downloads list (files stay on your PC)", IsChecked = false };
        var dialog = new ContentDialog
        {
            Title = "Clear browsing data",
            Content = new StackPanel { Spacing = 8, Width = 400, Children = { range, history, cookies, cache, passwords, forms, downloads } },
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        TimeSpan? span = range.SelectedIndex switch
        {
            0 => TimeSpan.FromHours(1),
            1 => TimeSpan.FromDays(1),
            2 => TimeSpan.FromDays(7),
            _ => null,
        };
        if (history.IsChecked == true)
        {
            Engine.Data.History.Clear(span);
            // Saved site icons show where you've been too (they come back as you visit sites again).
            Engine.ClearIcons();
            // The dashboard's counts name sites like history does, so they go with it (whole days: they're kept per day).
            Engine.Stats.ForgetNames(span == null ? null : DateOnly.FromDateTime(DateTime.Now - span.Value));
            App.SaveStats();
        }
        if (downloads.IsChecked == true) Engine.Downloads.ClearFinished();

        var kinds = (CoreWebView2BrowsingDataKinds)0;
        if (cookies.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
        if (cache.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (passwords.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave;
        if (forms.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
        if (history.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        // The note says only what was done: a private window leaves the normal profile's data alone.
        if (owner.IsPrivate)
        {
            var left = (kinds & ~CoreWebView2BrowsingDataKinds.BrowsingHistory) != 0;
            owner.ShowNote(left ? "To clear cookies, cache, passwords or form entries, use a normal window." : "Browsing data cleared");
            return;
        }
        var done = kinds == 0 || await ClearEngineDataAsync(owner, kinds, span);
        owner.ShowNote(done ? "Browsing data cleared" : "Some data couldn't be cleared. Try again.");
    }

    /// <summary>
    /// Clears the web engine's data for the normal profile. The profile is reached through a hidden blank view made for
    /// the job, because there may be no page open to reach it through (a window that has only shown new tabs).
    /// </summary>
    private static async Task<bool> ClearEngineDataAsync(BrowserWindow owner, CoreWebView2BrowsingDataKinds kinds, TimeSpan? span)
    {
        var view = new WebView2 { Visibility = Visibility.Collapsed };
        try
        {
            var environment = await Engine.Environment;
            owner.ContentHost.Children.Insert(0, view);
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = false;
            options.ProfileName = "Default";
            await view.EnsureCoreWebView2Async(environment, options);
            var profile = view.CoreWebView2.Profile;
            if (span == null) await profile.ClearBrowsingDataAsync(kinds);
            else await profile.ClearBrowsingDataAsync(kinds, DateTime.Now - span.Value, DateTime.Now.AddMinutes(1));
            return true;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Engine.Log($"Clear browsing data failed: {e.Message}");
            return false;
        }
        finally
        {
            owner.ContentHost.Children.Remove(view);
            view.Close();
        }
    }
}
