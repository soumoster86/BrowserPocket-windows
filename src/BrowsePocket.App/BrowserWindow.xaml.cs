using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;
using Windows.System;

namespace BrowsePocket.App;

/// <summary>One row of the omnibox drop-down.</summary>
public sealed class SuggestionRow(Suggestion suggestion)
{
    public Suggestion Suggestion { get; } = suggestion;
    public string Title => Suggestion.Title;
    public string Detail => Suggestion.Detail;
    public string Glyph => Suggestion.Glyph;
    /// <summary>What the box shows when the row is highlighted with the arrow keys.</summary>
    public string Text => Suggestion.Kind == SuggestionKind.Search ? Suggestion.Title : Suggestion.Url;
    public override string ToString() => Text;
}

/// <summary>A most-visited tile on the new-tab page.</summary>
public sealed class TileRow(string title, string url)
{
    public string Title { get; } = title;
    public string Url { get; } = url;
    public string Host => Urls.DisplayHost(Url);
}

/// <summary>
/// One browser window: a tab strip in the title bar, the toolbar, and a host for every tab's
/// WebView2 and BrowsePocket's own pages. Normal windows are saved in the session; private windows
/// never touch the disk.
/// </summary>
public sealed partial class BrowserWindow : Window
{
    private readonly List<BrowserTab> _tabs = [];
    private readonly Stack<(string Url, string Title)> _closed = new();
    private BrowserTab? _current;
    private bool _omniboxFocused;
    private bool _closingConfirmed;
    private TextBox? _omniboxText;
    private CancellationTokenSource? _remoteSuggestions;
    private WebView2? _readerView;
    private bool _readerLoading;

    public BrowserWindow(bool isPrivate, IReadOnlyList<string> urls, int selected = 0, IReadOnlyList<string>? titles = null)
    {
        IsPrivate = isPrivate;
        InitializeComponent();
        Title = isPrivate ? "BrowsePocket — Private" : "BrowsePocket";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "BrowsePocket.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        if (isPrivate)
        {
            // Private windows are dark in every theme, so they are never mistaken for normal ones.
            Root.RequestedTheme = ElementTheme.Dark;
            PrivateBadge.Visibility = Visibility.Visible;
            HomeNote.Text = "Private window. History, cookies and site data from this window are deleted when you close it.";
            AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;
        }
        else
        {
            ApplyTheme();
        }
        Greeting.Text = DateTime.Now.Hour switch
        {
            < 5 => "Good night",
            < 12 => "Good morning",
            < 18 => "Good afternoon",
            _ => "Good evening",
        };
        Library.Owner = this;
        SettingsView.Owner = this;
        DownloadsPanel.Owner = this;
        AddKeyboardShortcuts();
        AppWindow.Closing += OnClosing;
        Engine.SettingsChanged += OnSettingsChanged;
        Engine.Downloads.Started += OnDownloadStarted;
        Engine.Downloads.Items.CollectionChanged += (_, _) => UpdateDownloadsButton();
        Closed += (_, _) =>
        {
            Engine.SettingsChanged -= OnSettingsChanged;
            Engine.Downloads.Started -= OnDownloadStarted;
        };
        Omnibox.Loaded += (_, _) => _omniboxText = FindChild<TextBox>(Omnibox);

        if (urls.Count == 0) OpenTab(null, select: true);
        for (var i = 0; i < urls.Count; i++) OpenTab(urls[i], select: i == selected, title: titles?.ElementAtOrDefault(i));
        if (Tabs.SelectedItem == null && Tabs.TabItems.Count > 0) Tabs.SelectedIndex = 0;
    }

    public bool IsPrivate { get; }

    /// <summary>Where every tab's WebView2 lives; only the selected one is visible.</summary>
    public Grid ContentHost => ContentHostGrid;

    public IReadOnlyList<BrowserTab> TabList => _tabs;

    private void OnSettingsChanged()
    {
        if (!IsPrivate) ApplyTheme();
        foreach (var tab in _tabs)
        {
            if (tab.Core is { } core) core.Settings.IsReputationCheckingRequired = Engine.Settings.SafeBrowsing;
        }
        UpdateToolbar();
    }

    private void ApplyTheme() => Root.RequestedTheme = Engine.Settings.Theme switch
    {
        "LIGHT" => ElementTheme.Light,
        "DARK" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private bool IsDark => Root.ActualTheme == ElementTheme.Dark;

    // ---- Tabs ----------------------------------------------------------------------------

    public BrowserTab OpenTab(string? url, bool select, BrowserTab? opener = null, string? title = null)
    {
        var tab = new BrowserTab(this, IsPrivate, url, title);
        tab.Changed += OnTabChanged;
        var index = opener != null ? _tabs.IndexOf(opener) + 1 : _tabs.Count;
        _tabs.Insert(index, tab);
        Tabs.TabItems.Insert(index, tab.Item);
        if (select) Tabs.SelectedItem = tab.Item;
        return tab;
    }

    /// <summary>Opens Library or Settings, reusing a tab that already shows it.</summary>
    public void OpenInternal(InternalPage page, string? section = null)
    {
        LeaveOmnibox();
        var existing = _tabs.FirstOrDefault(t => t.Page == page);
        if (existing != null) Tabs.SelectedItem = existing.Item;
        else if (_current is { IsBlank: true } blank) blank.ShowInternal(page);
        else OpenTab(page == InternalPage.Library ? BrowserTab.LibraryUrl : BrowserTab.SettingsUrl, select: true);
        if (page == InternalPage.Library) Library.Show(section);
        UpdateToolbar();
        (page == InternalPage.Library ? (Control)Library : SettingsView).Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// The page changed by some other way than typing (a shortcut, a tab switch, a link in the
    /// library): the address bar stops editing, so it shows the new page instead of old typing.
    /// </summary>
    private void LeaveOmnibox()
    {
        _remoteSuggestions?.Cancel();
        Omnibox.IsSuggestionListOpen = false;
        Omnibox.ItemsSource = null;
        _omniboxFocused = false;
    }

    /// <summary>Opens an address from the library, the new-tab page or settings: in this tab, or a new one with Ctrl.</summary>
    public void OpenUrl(string url, bool newTab = false)
    {
        if (newTab || _current == null) OpenTab(url, select: true);
        else Navigate(_current, url, typed: false);
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (!IsPrivate && Urls.IsWeb(tab.Url)) _closed.Push((tab.Url, tab.Title));
        tab.Changed -= OnTabChanged;
        if (tab == _current) CloseReader();
        tab.Close(ContentHostGrid);
        _tabs.RemoveAt(index);
        Tabs.TabItems.Remove(tab.Item);
        if (_tabs.Count == 0)
        {
            Close();
            return;
        }
        if (_current == tab) Tabs.SelectedIndex = Math.Min(index, _tabs.Count - 1);
        SaveSession();
    }

    private void ReopenClosedTab()
    {
        if (_closed.TryPop(out var closed)) OpenTab(closed.Url, select: true, title: closed.Title);
    }

    private async void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tab = (Tabs.SelectedItem as TabViewItem)?.Tag as BrowserTab;
        if (tab == null) return;
        CloseReader();
        LeaveOmnibox();
        _current?.Show(false);
        _current = tab;
        UpdateToolbar();
        if (tab.Page == InternalPage.None && tab.Url.Length > 0)
        {
            await tab.EnsureViewAsync(ContentHostGrid);
            if (_current == tab)
            {
                tab.Show(true);
                UpdateToolbar();
            }
        }
        else if (tab.IsBlank)
        {
            LoadTopSites();
            HomeSearch.Focus(FocusState.Programmatic);
        }
        SaveSession();
    }

    private void OnAddTabClick(TabView sender, object args) => NewTab();

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is BrowserTab tab) CloseTab(tab);
    }

    private void NewTab()
    {
        OpenTab(null, select: true);
        HomeSearch.Text = "";
        HomeSearch.Focus(FocusState.Programmatic);
    }

    private string _lastUrl = "";

    private void OnTabChanged(BrowserTab tab)
    {
        if (tab != _current) return;
        if (tab.Url != _lastUrl && tab.ReaderOpen == false) CloseReader();
        _lastUrl = tab.Url;
        UpdateToolbar();
        SaveSession();
    }

    private void SelectTabOffset(int offset)
    {
        if (_tabs.Count == 0 || _current == null) return;
        Tabs.SelectedIndex = (_tabs.IndexOf(_current) + offset + _tabs.Count) % _tabs.Count;
    }

    private void LoadTopSites()
    {
        if (IsPrivate)
        {
            TopSites.Visibility = Visibility.Collapsed;
            return;
        }
        var rows = Engine.Data.History.MostVisited(8).Select(h => new TileRow(string.IsNullOrWhiteSpace(h.Title) ? Urls.DisplayHost(h.Url) : h.Title, h.Url)).ToList();
        TopSites.ItemsSource = rows;
        TopSites.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTopSiteClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TileRow tile) OpenUrl(tile.Url, newTab: IsCtrlDown());
    }

    // ---- Toolbar -------------------------------------------------------------------------

    private void UpdateToolbar()
    {
        var tab = _current;
        if (tab == null) return;
        var web = tab.Page == InternalPage.None && !tab.IsBlank;
        NewTabPage.Visibility = tab.IsBlank ? Visibility.Visible : Visibility.Collapsed;
        Library.Visibility = tab.Page == InternalPage.Library ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tab.Page == InternalPage.Settings ? Visibility.Visible : Visibility.Collapsed;
        if (tab.Page == InternalPage.Settings) SettingsView.Refresh();
        if (tab.Page == InternalPage.Library) Library.Refresh();
        tab.Show(true);

        BackButton.IsEnabled = tab.CanGoBack || (tab.Page != InternalPage.None && tab.Core?.Source is { } s && Urls.IsWeb(s));
        ForwardButton.IsEnabled = tab.CanGoForward;
        ReloadIcon.Glyph = tab.Loading ? "" : "";
        ToolTipService.SetToolTip(ReloadButton, tab.Loading ? "Stop (Esc)" : "Reload (F5)");
        Progress.Visibility = tab.Loading ? Visibility.Visible : Visibility.Collapsed;
        ShieldCount.Text = tab.Blocked.ToString();
        ShieldButton.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        ShieldIcon.Opacity = tab.BlockingOnHere ? 1 : 0.4;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ShieldButton,
            tab.BlockingOnHere ? SiteInfo.Plural(tab.Blocked) : "Blocking is off for this site");
        SecurityIcon.Glyph = tab.Page != InternalPage.None ? "" : tab.IsBlank ? ""
            : tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "" : "";
        SiteButton.IsEnabled = web;
        ReaderButton.Visibility = web && (tab.Readerable || tab.ReaderOpen) ? Visibility.Visible : Visibility.Collapsed;
        StarButton.Visibility = web && !IsPrivate ? Visibility.Visible : Visibility.Collapsed;
        if (web && !IsPrivate) StarIcon.Glyph = Engine.Data.Bookmarks.IsBookmarked(tab.Url) ? "" : "";
        if (!_omniboxFocused) Omnibox.Text = DisplayText(tab.Url);

        var problem = tab.Crashed ? ("This page crashed", "Something went wrong while showing this page. The rest of BrowsePocket is fine.")
            : tab.Error is { } error ? ("This page can't be shown", error)
            : default;
        ErrorPanel.Visibility = problem == default || !web ? Visibility.Collapsed : Visibility.Visible;
        if (problem != default)
        {
            ErrorTitle.Text = problem.Item1;
            ErrorText.Text = problem.Item2;
            ErrorBack.Visibility = tab.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        }
        UpdateDownloadsButton();
    }

    /// <summary>On a results page the address bar shows the search words instead of the address.</summary>
    private static string DisplayText(string url)
    {
        if (url.Length == 0 || url == "about:blank") return "";
        return UrlInput.SearchTerms(url, Engine.CurrentEngine.SearchUrl) ?? url;
    }

    private void Navigate(BrowserTab tab, string url, bool typed)
    {
        LeaveOmnibox();
        CloseReader();
        tab.Navigate(url, ContentHostGrid, typed);
        UpdateToolbar();
        if (tab.Page == InternalPage.None) tab.Focus();
    }

    private void Go(string text, bool typed = true)
    {
        if (string.IsNullOrWhiteSpace(text) || _current == null) return;
        var trimmed = text.Trim();
        var url = BrowserTab.PageFor(trimmed) != InternalPage.None ? trimmed.ToLowerInvariant() : UrlInput.Resolve(trimmed, Engine.CurrentEngine.SearchUrl);
        Navigate(_current, url, typed);
    }

    private void OnOmniboxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _remoteSuggestions?.Cancel();
        var text = sender.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            sender.ItemsSource = null;
            return;
        }
        var open = App.Current!.Windows.SelectMany(w => w.TabList).Select(t => new OpenTab(t.Title, t.Url, t.IsPrivate, t));
        // Private windows never search their own history; they still see bookmarks and tabs of this window only.
        var local = IsPrivate ? [] : Engine.Suggester.Local(text, open, _current);
        var rows = local.Select(s => new SuggestionRow(s)).ToList();
        rows.Add(new SuggestionRow(new Suggestion(SuggestionKind.Search, text.Trim())));
        sender.ItemsSource = rows;
        if (!Engine.Settings.SearchSuggestions || IsPrivate) return;
        var cancel = _remoteSuggestions = new CancellationTokenSource();
        var engine = Engine.CurrentEngine;
        _ = Task.Run(async () =>
        {
            await Task.Delay(150, cancel.Token);
            var remote = await OmniboxSuggester.RemoteAsync(Engine.Http, text, engine, cancel.Token);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (cancel.IsCancellationRequested || sender.Text != text) return;
                var extra = remote.Where(r => !rows.Any(x => x.Suggestion.Kind == SuggestionKind.Search && x.Title == r))
                    .Select(r => new SuggestionRow(new Suggestion(SuggestionKind.Search, r)));
                sender.ItemsSource = rows.Concat(extra).Take(14).ToList();
            });
        }, cancel.Token);
    }

    private void OnOmniboxQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _remoteSuggestions?.Cancel();
        sender.ItemsSource = null;
        if (args.ChosenSuggestion is SuggestionRow row)
        {
            var s = row.Suggestion;
            if (s.Kind == SuggestionKind.Tab && s.Tab is BrowserTab tab)
            {
                foreach (var window in App.Current!.Windows)
                {
                    if (!window.TabList.Contains(tab)) continue;
                    window.Tabs.SelectedItem = tab.Item;
                    window.Activate();
                }
                return;
            }
            Go(s.Kind == SuggestionKind.Search ? s.Title : s.Url);
            return;
        }
        var text = args.QueryText.Trim();
        // Ctrl+Enter completes a bare word to www.word.com, as other browsers do.
        if (IsCtrlDown() && text.Length > 0 && !text.Contains('.') && !text.Contains(' ')) text = $"www.{text}.com";
        Go(text);
    }

    private void OnOmniboxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && _current != null && !Omnibox.IsSuggestionListOpen)
        {
            Omnibox.Text = DisplayText(_current.Url);
            _current.Focus();
            e.Handled = true;
        }
    }

    private void OnHomeSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        Go(HomeSearch.Text);
        e.Handled = true;
    }

    private void OnOmniboxGotFocus(object sender, RoutedEventArgs e)
    {
        if (_omniboxFocused) return;
        _omniboxFocused = true;
        // Show the full address when editing, selected so typing replaces it.
        if (_current != null && Urls.IsWeb(_current.Url)) Omnibox.Text = _current.Url;
        DispatcherQueue.TryEnqueue(() => _omniboxText?.SelectAll());
    }

    private void OnOmniboxLostFocus(object sender, RoutedEventArgs e)
    {
        // Focus moving into the suggestion list is still "in" the omnibox.
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is DependencyObject focused && IsInside(focused, Omnibox)) return;
        _omniboxFocused = false;
        UpdateToolbar();
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var e = element; e != null; e = VisualTreeHelper.GetParent(e))
        {
            if (e == container) return true;
        }
        return false;
    }

    private void FocusOmnibox()
    {
        Omnibox.Focus(FocusState.Keyboard);
        _omniboxText?.SelectAll();
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        _current?.GoBack();
        UpdateToolbar();
    }

    private void OnForward(object sender, RoutedEventArgs e) => _current?.GoForward();
    private void OnReload(object sender, RoutedEventArgs e) => _current?.ReloadOrStop();

    // ---- Bookmarks, reading list ----------------------------------------------------------

    private void OnToggleBookmark(object sender, RoutedEventArgs e) => ToggleBookmark();

    private void ToggleBookmark()
    {
        if (_current == null || IsPrivate || !Urls.IsWeb(_current.Url)) return;
        var added = Engine.Data.Bookmarks.Toggle(_current.Url, _current.Title);
        ShowNote(added ? "Bookmarked in Bookmarks bar" : "Bookmark removed");
        UpdateToolbar();
    }

    private void OnAddToReadingList(object sender, RoutedEventArgs e)
    {
        if (_current == null || !Urls.IsWeb(_current.Url)) return;
        if (IsPrivate)
        {
            ShowNote("Private windows don't save to the reading list.");
            return;
        }
        ShowNote(Engine.Data.ReadingList.Add(_current.Url, _current.Title) ? "Saved to your reading list" : "Already in your reading list");
    }

    // ---- Site info (FR-13, FR-19) ---------------------------------------------------------

    private void OnSiteInfo(object sender, RoutedEventArgs e)
    {
        if (_current == null || !Urls.IsWeb(_current.Url)) return;
        var flyout = new Flyout { Content = SiteInfo.Build(this, _current), Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        flyout.ShowAt((FrameworkElement)sender);
    }

    /// <summary>Applies a changed site setting: saved, then the page reloads so it takes effect.</summary>
    public void UpdateSite(BrowserTab tab, Func<SiteSettings, SiteSettings> change, bool reload = true)
    {
        if (IsPrivate) return;
        Engine.Data.Sites.Put(change(Engine.Data.Sites.For(tab.Url)));
        if (reload) tab.ReloadOrStop();
        UpdateToolbar();
    }

    // ---- Reader view (FR-22) --------------------------------------------------------------

    private async void OnToggleReader(object sender, RoutedEventArgs e) => await ToggleReaderAsync();

    private async Task ToggleReaderAsync()
    {
        if (_current == null) return;
        if (ReaderPanel.Visibility == Visibility.Visible)
        {
            CloseReader();
            return;
        }
        var article = await _current.ExtractArticleAsync();
        if (article == null)
        {
            ShowNote("Reader view can't find an article on this page.");
            return;
        }
        _current.ReaderOpen = true;
        _readerArticle = article;
        await ShowReaderAsync();
    }

    private Article? _readerArticle;

    private async Task ShowReaderAsync()
    {
        if (_readerArticle == null) return;
        if (_readerView == null)
        {
            var view = new WebView2();
            ReaderHost.Children.Add(view);
            var environment = await Engine.Environment;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = IsPrivate;
            options.ProfileName = IsPrivate ? "Private" : "Default";
            await view.EnsureCoreWebView2Async(environment, options);
            // The article is page content: it is only ever shown with scripts off (Android doc 10.1).
            view.CoreWebView2.Settings.IsScriptEnabled = false;
            view.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            view.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            view.CoreWebView2.NavigationStarting += (_, args) =>
            {
                // The article itself (NavigateToString) loads once; anything after that is a link the user clicked.
                if (_readerLoading && !Urls.IsWeb(args.Uri))
                {
                    _readerLoading = false;
                    return;
                }
                // A tapped link leaves reader view and opens in the tab.
                args.Cancel = true;
                if (Urls.IsWeb(args.Uri)) DispatcherQueue.TryEnqueue(() => OpenUrl(args.Uri, newTab: IsCtrlDown()));
            };
            view.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Urls.IsWeb(args.Uri)) DispatcherQueue.TryEnqueue(() => OpenTab(args.Uri, select: true));
            };
            _readerView = view;
        }
        var s = Engine.Settings;
        ReaderSerif.IsChecked = s.ReaderSerif;
        var html = Reader.BuildHtml(_readerArticle, ReaderTheme.Resolve(s.ReaderTheme, IsDark), s.ReaderFontSize, s.ReaderSerif);
        _readerLoading = true;
        _readerView.CoreWebView2.NavigateToString(html);
        ReaderPanel.Visibility = Visibility.Visible;
        _current?.Show(false);
    }

    private void CloseReader()
    {
        if (ReaderPanel.Visibility != Visibility.Visible) return;
        ReaderPanel.Visibility = Visibility.Collapsed;
        _readerArticle = null;
        if (_current != null)
        {
            _current.ReaderOpen = false;
            _current.Show(true);
        }
    }

    private async void OnReaderTheme(object sender, RoutedEventArgs e)
    {
        var theme = (string)((Button)sender).Tag;
        Engine.UpdateSettings(s => s with { ReaderTheme = theme });
        await ShowReaderAsync();
    }

    private async void OnReaderSmaller(object sender, RoutedEventArgs e)
    {
        Engine.UpdateSettings(s => s with { ReaderFontSize = Math.Max(16, s.ReaderFontSize - 2) });
        await ShowReaderAsync();
    }

    private async void OnReaderLarger(object sender, RoutedEventArgs e)
    {
        Engine.UpdateSettings(s => s with { ReaderFontSize = Math.Min(32, s.ReaderFontSize + 2) });
        await ShowReaderAsync();
    }

    private async void OnReaderSerif(object sender, RoutedEventArgs e)
    {
        Engine.UpdateSettings(s => s with { ReaderSerif = ReaderSerif.IsChecked == true });
        await ShowReaderAsync();
    }

    // ---- Downloads (W-04) -----------------------------------------------------------------

    private void OnDownloadStarted(DownloadItem item, BrowserWindow window)
    {
        item.PropertyChanged += (_, _) => UpdateDownloadsButton();
        UpdateDownloadsButton();
        if (window == this) DownloadsFlyout.ShowAt(DownloadsButton);
    }

    private void UpdateDownloadsButton()
    {
        var items = Engine.Downloads.Items;
        DownloadsButton.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadsRing.IsActive = items.Any(i => i.IsRunning);
    }

    private void OnOpenDownloadsLibrary(object sender, RoutedEventArgs e)
    {
        DownloadsFlyout.Hide();
        OpenInternal(InternalPage.Library, "downloads");
    }

    // ---- Menu ----------------------------------------------------------------------------

    private void OnNewTab(object sender, RoutedEventArgs e) => NewTab();
    private void OnNewWindow(object sender, RoutedEventArgs e) => App.Current!.OpenWindow(false, []);
    private void OnNewPrivateWindow(object sender, RoutedEventArgs e) => App.Current!.OpenWindow(true, []);
    private void OnOpenHistory(object sender, RoutedEventArgs e) => OpenInternal(InternalPage.Library, "history");
    private void OnOpenBookmarks(object sender, RoutedEventArgs e) => OpenInternal(InternalPage.Library, "bookmarks");
    private void OnOpenSettings(object sender, RoutedEventArgs e) => OpenInternal(InternalPage.Settings);
    private void OnPrint(object sender, RoutedEventArgs e) => _current?.Print();
    private void OnClearData(object sender, RoutedEventArgs e) => _ = SettingsPage.ClearBrowsingDataAsync(this);

    private void OnFind(object sender, RoutedEventArgs e)
    {
        // WebView2's own find bar opens with Ctrl+F while the page has focus.
        _current?.Focus();
        ShowNote("Press Ctrl+F to find on this page.");
    }

    private async void OnSavePdf(object sender, RoutedEventArgs e)
    {
        if (_current == null || !Urls.IsWeb(_current.Url)) return;
        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(DownloadFiles.Pdf(_current.Title)), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("PDF document", [".pdf"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        if (await _current.SavePdfAsync(file.Path)) ShowNote($"Saved {file.Name}");
        else await MessageAsync("Couldn't save the PDF", "The page couldn't be written as a PDF. Try Print instead.");
    }

    // ---- Dialogs and notes -----------------------------------------------------------------

    public async Task MessageAsync(string title, string text)
    {
        var dialog = new ContentDialog { Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "OK", XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme };
        await dialog.ShowAsync();
    }

    public async Task<bool> ConfirmAsync(string title, string text, string yes, string no)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes,
            CloseButtonText = no,
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        dialog.XamlRoot = Root.XamlRoot;
        dialog.RequestedTheme = Root.ActualTheme;
        return await dialog.ShowAsync();
    }

    /// <summary>A permission prompt that names the site (Android design doc 6.3). Returns the answer and whether to remember it.</summary>
    public async Task<(bool Allow, bool Remember)> AskPermissionAsync(string host, string what, bool canRemember)
    {
        var remember = new CheckBox { Content = "Remember for this site", IsChecked = true, Visibility = canRemember ? Visibility.Visible : Visibility.Collapsed };
        var dialog = new ContentDialog
        {
            Title = $"{host} wants to {what}",
            Content = new StackPanel { Spacing = 12, Children = { new TextBlock { Text = "You can change this later in the site's settings.", TextWrapping = TextWrapping.Wrap }, remember } },
            PrimaryButtonText = "Allow",
            CloseButtonText = "Block",
            DefaultButton = ContentDialogButton.Close,
        };
        var allow = await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
        return (allow, canRemember && remember.IsChecked == true);
    }

    public void ShowNote(string text)
    {
        Note.Message = text;
        Note.IsOpen = true;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(4);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (Note.Message == text) Note.IsOpen = false;
        };
        timer.Start();
    }

    /// <summary>A link to another app (mailto:, tel:, ms-settings:…) opens only after the user agrees.</summary>
    public async void ConfirmExternalUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme is "file" or "javascript" or "data" or "vbscript") return;
        if (await ConfirmAsync("Open another app?", $"This page wants to open a \"{parsed.Scheme}:\" link in another app.", "Open", "Cancel"))
            await Launcher.LaunchUriAsync(parsed);
    }

    public void SetFullScreen(bool on) =>
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);

    // ---- Keyboard shortcuts (design doc 5.2) ----------------------------------------------

    /// <summary>
    /// The same shortcuts, keyed the way the page script reports them ("CS+KeyN" is Ctrl+Shift+N),
    /// for keys pressed while a page has focus: WebView2 keeps those from XAML's accelerators.
    /// </summary>
    private readonly Dictionary<string, Action> _pageShortcuts = [];

    /// <summary>Every shortcut a page may forward, for BrowserTab's key script.</summary>
    public static readonly HashSet<string> PageShortcutKeys = [];

    /// <summary>Runs a shortcut forwarded from a page. Unknown keys are ignored.</summary>
    public void RunPageShortcut(string combo)
    {
        if (_pageShortcuts.TryGetValue(combo, out var action)) action();
    }

    private static string? CodeOf(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => "Key" + (char)('A' + (key - VirtualKey.A)),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => "Digit" + (key - VirtualKey.Number0),
        >= VirtualKey.F1 and <= VirtualKey.F12 => "F" + (key - VirtualKey.F1 + 1),
        VirtualKey.Tab => "Tab",
        VirtualKey.Delete => "Delete",
        (VirtualKey)188 => "Comma",
        _ => null,
    };

    private void AddKeyboardShortcuts()
    {
        void Add(VirtualKeyModifiers modifiers, VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = modifiers, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                action();
                args.Handled = true;
            };
            Root.KeyboardAccelerators.Add(accelerator);
            // Back, forward, reload and print are left to WebView2 inside a page; it does them itself.
            if (CodeOf(key) is { } code && !(modifiers == VirtualKeyModifiers.Menu && key is VirtualKey.Left or VirtualKey.Right)
                && key is not (VirtualKey.F5 or VirtualKey.R or VirtualKey.P))
            {
                var combo = (modifiers.HasFlag(VirtualKeyModifiers.Control) ? "C" : "") + (modifiers.HasFlag(VirtualKeyModifiers.Shift) ? "S" : "")
                    + (modifiers.HasFlag(VirtualKeyModifiers.Menu) ? "A" : "") + "+" + code;
                _pageShortcuts[combo] = action;
                lock (PageShortcutKeys) PageShortcutKeys.Add(combo);
            }
        }
        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control;
        const VirtualKeyModifiers ctrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
        Add(ctrl, VirtualKey.T, NewTab);
        Add(ctrl, VirtualKey.N, () => App.Current!.OpenWindow(false, []));
        Add(ctrlShift, VirtualKey.N, () => App.Current!.OpenWindow(true, []));
        Add(ctrl, VirtualKey.W, () => { if (_current != null) CloseTab(_current); });
        Add(ctrl, VirtualKey.F4, () => { if (_current != null) CloseTab(_current); });
        Add(ctrlShift, VirtualKey.T, ReopenClosedTab);
        Add(ctrl, VirtualKey.Tab, () => SelectTabOffset(1));
        Add(ctrlShift, VirtualKey.Tab, () => SelectTabOffset(-1));
        Add(ctrl, VirtualKey.L, FocusOmnibox);
        Add(VirtualKeyModifiers.Menu, VirtualKey.D, FocusOmnibox);
        Add(VirtualKeyModifiers.None, VirtualKey.F6, FocusOmnibox);
        Add(VirtualKeyModifiers.Menu, VirtualKey.Left, () => { _current?.GoBack(); UpdateToolbar(); });
        Add(VirtualKeyModifiers.Menu, VirtualKey.Right, () => _current?.GoForward());
        Add(VirtualKeyModifiers.None, VirtualKey.F5, () => _current?.ReloadOrStop());
        Add(ctrl, VirtualKey.R, () => _current?.ReloadOrStop());
        Add(ctrl, VirtualKey.P, () => _current?.Print());
        Add(ctrl, VirtualKey.D, ToggleBookmark);
        Add(ctrl, VirtualKey.H, () => OpenInternal(InternalPage.Library, "history"));
        Add(ctrlShift, VirtualKey.O, () => OpenInternal(InternalPage.Library, "bookmarks"));
        Add(ctrl, VirtualKey.J, () => OpenInternal(InternalPage.Library, "downloads"));
        Add(ctrl, (VirtualKey)188, () => OpenInternal(InternalPage.Settings)); // Ctrl+,
        Add(ctrlShift, VirtualKey.Delete, () => _ = SettingsPage.ClearBrowsingDataAsync(this));
        Add(VirtualKeyModifiers.None, VirtualKey.F9, () => _ = ToggleReaderAsync());
        // Zoom (Ctrl+plus, Ctrl+minus, Ctrl+0, Ctrl+wheel) is handled by WebView2 itself.
        for (var i = 1; i <= 9; i++)
        {
            var n = i;
            Add(ctrl, VirtualKey.Number0 + n, () =>
            {
                if (_tabs.Count == 0) return;
                Tabs.SelectedIndex = n == 9 ? _tabs.Count - 1 : Math.Min(n - 1, _tabs.Count - 1);
            });
        }
        Add(VirtualKeyModifiers.None, VirtualKey.F11, () =>
            SetFullScreen(AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen));
    }

    public static bool IsCtrlDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---- Session and closing -----------------------------------------------------------------

    public SessionWindow Snapshot()
    {
        var saved = _tabs.Where(t => Urls.IsWeb(t.Url) || t.Page != InternalPage.None).ToList();
        return new SessionWindow
        {
            Tabs = saved.Select(t => new SessionTab(t.Url, t.Title)).ToList(),
            Selected = Math.Max(0, _current == null ? 0 : saved.IndexOf(_current)),
        };
    }

    private void SaveSession()
    {
        if (!IsPrivate) App.Current!.SaveSession();
    }

    /// <summary>
    /// Closing the last private window wipes its profile before the views close; WebView2 also
    /// discards InPrivate data on its own, and this makes the result independent of that timing.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!IsPrivate || _closingConfirmed || App.Current!.HasOtherPrivateWindow(this)) return;
        args.Cancel = true;
        _closingConfirmed = true;
        try
        {
            var profile = _tabs.Select(t => t.Core?.Profile).FirstOrDefault(p => p != null) ?? _readerView?.CoreWebView2?.Profile;
            if (profile != null) await profile.ClearBrowsingDataAsync();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Engine.Log($"Private clear failed: {e.Message}");
        }
        Engine.Downloads.ForgetPrivate();
        foreach (var tab in _tabs.ToList()) tab.Close(ContentHostGrid);
        _readerView?.Close();
        Close();
    }
}
