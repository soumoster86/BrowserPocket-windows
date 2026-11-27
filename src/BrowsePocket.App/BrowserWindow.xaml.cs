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
public sealed class TileRow(string title, string url, long pinnedId = 0, bool dark = true)
{
    public string Title { get; } = title;
    /// <summary>A short readable name for the tile ("Google Drive", not "Home - Google Drive").</summary>
    public string Name { get; } = BrowsePocket.Ui.SiteLooks.FriendlyName(title, Urls.Host(url));
    public string Initial => BrowsePocket.Ui.SiteLooks.Initial(Name);
    private readonly (BrowsePocket.Ui.Rgb Back, BrowsePocket.Ui.Rgb Fore) _avatar = BrowsePocket.Ui.SiteLooks.Avatar(Urls.Host(url), dark);
    public Microsoft.UI.Xaml.Media.SolidColorBrush AvatarBack => Brush(_avatar.Back);
    public Microsoft.UI.Xaml.Media.SolidColorBrush AvatarFore => Brush(_avatar.Fore);
    private static Microsoft.UI.Xaml.Media.SolidColorBrush Brush(BrowsePocket.Ui.Rgb c) =>
        new(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B));
    public string Url { get; } = url;
    /// <summary>The pinned_sites row when the user pinned it; 0 for a most-visited tile.</summary>
    public long PinnedId { get; } = pinnedId;
    public bool IsPinned => PinnedId != 0;
    public string Host => Urls.DisplayHost(Url);
    /// <summary>A pin mark on pinned tiles, so they read differently from most-visited ones.</summary>
    public string PinMark => IsPinned ? "" : "";

    /// <summary>The site's icon saved on this PC when it was visited, or null (the letter avatar shows instead).</summary>
    public Microsoft.UI.Xaml.Media.ImageSource? Icon { get; } =
        Engine.Icons.PathFor(Urls.Host(url)) is { } path ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)) { DecodePixelWidth = 48 } : null;

    public Microsoft.UI.Xaml.Visibility IconVisibility => Icon != null ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility LetterVisibility => Icon == null ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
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

    public BrowserWindow(bool isPrivate, IReadOnlyList<string> urls, int selected = 0, IReadOnlyList<string>? titles = null,
        IReadOnlyList<TabGroup>? groups = null, IReadOnlyList<string?>? tabGroups = null, IReadOnlyList<bool>? pinned = null)
    {
        IsPrivate = isPrivate;
        InitializeComponent();
        Title = isPrivate ? "BrowsePocket — Private" : "BrowsePocket";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        // Mica behind the tab strip (W-10). The toolbar and the page area stay solid Pocket surfaces,
        // so only the title bar takes the wallpaper's tint. Snap layouts come with the system caption buttons.
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
        {
            SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
            Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        // Windows open maximised; the size above is what "restore down" goes back to.
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter overlapped) overlapped.Maximize();
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "BrowsePocket.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        if (isPrivate)
        {
            // Private windows are dark in every theme, so they are never mistaken for normal ones.
            Root.RequestedTheme = ElementTheme.Dark;
            PrivateBadge.Visibility = Visibility.Visible;
            SavedSessionsMenuItem.Visibility = Visibility.Collapsed;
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
        ApplyAddressBarPosition();
        ApplyChromeLook();
        Root.ActualThemeChanged += (_, _) =>
        {
            ApplyChromeLook();
            if (_current?.IsBlank == true) RefreshFeedsView();
        };
        LockScreen.Owner = this;
        IntroScreen.Owner = this;
        IntroScreen.Finished += HideIntro;
        LockService.Changed += ApplyLock;
        Library.Owner = this;
        SettingsView.Owner = this;
        AboutView.Owner = this;
        DownloadsPanel.Owner = this;
        AddKeyboardShortcuts();
        AppWindow.Closing += OnClosing;
        Engine.SettingsChanged += OnSettingsChanged;
        Engine.Downloads.Started += OnDownloadStarted;
        Engine.Downloads.Items.CollectionChanged += (_, _) => UpdateDownloadsButton();
        Engine.EngineUpdateAvailable += ShowEngineUpdate;
        Closed += (_, _) =>
        {
            UnhookFind();
            Engine.EngineUpdateAvailable -= ShowEngineUpdate;
            Engine.SettingsChanged -= OnSettingsChanged;
            Engine.Downloads.Started -= OnDownloadStarted;
            LockService.Changed -= ApplyLock;
        };
        Omnibox.Loaded += (_, _) => _omniboxText = FindChild<TextBox>(Omnibox);
        Tabs.Loaded += (_, _) => HideAcceleratorTips(Tabs);
        Tabs.TabItemsChanged += (_, _) => HideAcceleratorTips(Tabs);

        if (urls.Count == 0) OpenTab(null, select: true);
        for (var i = 0; i < urls.Count; i++)
        {
            var tab = OpenTab(urls[i], select: i == selected, title: titles?.ElementAtOrDefault(i));
            if (pinned?.ElementAtOrDefault(i) == true) tab.SetPinned(true);
        }
        if (Tabs.SelectedItem == null && Tabs.TabItems.Count > 0) Tabs.SelectedIndex = 0;
        RestoreGroups(groups, tabGroups);
        if (Engine.EngineUpdateReady) ShowEngineUpdate();
        UpdateRestoreBar();
        // A fresh install welcomes the person once, in the first normal window.
        if (!isPrivate && Engine.ShowIntro)
        {
            Engine.ShowIntro = false;
            ShowIntro();
        }
        ApplyLock();
    }

    // ---- First-run welcome (FR-40) ---------------------------------------------------------------

    /// <summary>Shows the welcome screens (on a fresh install, or again from About). Pages are hidden meanwhile, as for the lock.</summary>
    public void ShowIntro()
    {
        if (IsPrivate) return;
        ContentHostGrid.Visibility = Visibility.Collapsed;
        IntroScreen.Visibility = Visibility.Visible;
        IntroScreen.Begin();
    }

    private void HideIntro()
    {
        IntroScreen.Visibility = Visibility.Collapsed;
        if (!LockService.Locked) ContentHostGrid.Visibility = Visibility.Visible;
        // A new window's cursor goes to the address bar, as everywhere else.
        if (_current?.IsBlank == true) FocusOmnibox(empty: true);
        else _current?.Focus();
    }

    // ---- App lock (FR-37) ------------------------------------------------------------------------

    /// <summary>Shows or hides the lock screen, and hides the pages themselves while it is up.</summary>
    private void ApplyLock()
    {
        var locked = LockService.Locked;
        if (locked && ReadingHere) ReadAloud.Instance.Stop();
        LockMenuItem.Visibility = LockService.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (locked == (LockScreen.Visibility == Visibility.Visible)) return;
        ContentHostGrid.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        LockScreen.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        if (locked)
        {
            CloseFind();
            CloseScreenshot();
            LockScreen.OnShown();
        }
        else
        {
            LockScreen.OnHidden();
            _current?.Focus();
        }
    }

    private void OnLockNow(object sender, RoutedEventArgs e) => LockService.Lock();

    public bool IsPrivate { get; }

    /// <summary>Where every tab's WebView2 lives; only the selected one is visible.</summary>
    public Grid ContentHost => ContentHostGrid;
    internal bool IsTabVisible(BrowserTab tab) => _tabs.Contains(tab) && (tab == _current || InSplit(tab));

    public IReadOnlyList<BrowserTab> TabList => _tabs;

    private void OnSettingsChanged()
    {
        ApplyLock();
        ApplyAddressBarPosition();
        if (!IsPrivate) ApplyTheme();
        ApplyChromeLook();
        if (_current?.IsBlank == true) RefreshFeedsView();
        foreach (var tab in _tabs)
        {
            if (tab.Core is { } core)
            {
                tab.ApplyPrivacySettings(core);
                _ = tab.ApplyCookiePolicyAsync(core);
            }
        }
        UpdateToolbar();
    }

    /// <summary>The address bar and its buttons sit under the tabs, or along the bottom of the window.</summary>
    private void ApplyAddressBarPosition()
    {
        var bottom = Engine.Settings.AddressBar == "BOTTOM";
        Grid.SetRow(ToolbarHost, bottom ? 4 : 1);
        ToolbarHost.BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
        ToolbarHost.Padding = bottom ? new Thickness(8, 6, 8, 6) : new Thickness(8, 4, 8, 6);
    }

    private void ApplyTheme() => Root.RequestedTheme = Engine.Settings.Theme switch
    {
        "LIGHT" => ElementTheme.Light,
        "DARK" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private bool IsDark => Root.ActualTheme == ElementTheme.Dark;

    /// <summary>
    /// The accent changed: the theme dictionaries hold new colours, and a window only re-reads its theme
    /// resources when its theme changes, so flip to the other theme and straight back.
    /// </summary>
    public void RefreshAppearance()
    {
        var wanted = Root.RequestedTheme;
        Root.RequestedTheme = IsDark ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = wanted;
        _barSignature = null; // the bookmarks bar draws some colours itself
        _backdropSignature = null;
        ApplyChromeLook();
        if (_current?.IsBlank == true) RefreshFeedsView();
        UpdateToolbar();
    }

    /// <summary>A Pocket colour for this window's theme (private windows are dark whatever the app theme is).</summary>
    public Microsoft.UI.Xaml.Media.Brush ThemeBrush(string key) =>
        (Microsoft.UI.Xaml.Media.Brush)((ResourceDictionary)Application.Current.Resources.ThemeDictionaries[IsDark ? "Dark" : "Light"])[key];

    // ---- Tabs ----------------------------------------------------------------------------

    private int PinnedCount => _tabs.Count(t => t.Pinned);

    public BrowserTab OpenTab(string? url, bool select, BrowserTab? opener = null, string? title = null, int? at = null)
    {
        var tab = new BrowserTab(this, IsPrivate, url, title);
        tab.Item.ContextFlyout = BuildTabMenu(tab);
        tab.Changed += OnTabChanged;
        tab.BlockedChanged += OnTabBlockedChanged;
        tab.GroupChipTapped += OnGroupChipTapped;
        var pinnedCount = PinnedCount;
        var index = at is { } position ? Math.Clamp(position, 0, _tabs.Count)
            : opener != null ? Math.Max(pinnedCount, _tabs.IndexOf(opener) + 1)
            : _tabs.Count;
        _tabs.Insert(index, tab);
        Tabs.TabItems.Insert(index, tab.Item);
        if (opener?.GroupId is { } openerGroup && _groups.ContainsKey(openerGroup))
        {
            tab.GroupId = openerGroup;
            RefreshGroupLook();
        }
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
        else OpenTab(BrowserTab.UrlFor(page), select: true);
        if (page == InternalPage.Library) Library.Show(section);
        UpdateToolbar();
        (page switch { InternalPage.Library => (Control)Library, InternalPage.About => AboutView, _ => SettingsView }).Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Applies the memory policy (NFR-06) to this window's tabs: hidden ones are suspended, then
    /// discarded. The selected tab of a minimized window counts as hidden too.
    /// </summary>
    /// <summary>How many tabs one tidy-up may discard, shared by all windows: one when memory is short, so the rest keep their pages.</summary>
    public sealed class DiscardBudget(int left)
    {
        public int Left { get; set; } = left;
    }

    public async Task TidyTabsAsync(bool lowMemory, double timeScale, DiscardBudget budget, bool savePower = false)
    {
        var minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        var allowDiscard = Engine.Settings.FreeIdleTabMemory;
        var due = new List<(BrowserTab Tab, TimeSpan HiddenFor)>();
        foreach (var tab in _tabs.ToList())
        {
            var visible = (tab == _current || InSplit(tab)) && !minimized;
            var snapshot = tab.Snapshot(visible);
            snapshot = snapshot with { HiddenFor = TimeSpan.FromTicks((long)(snapshot.HiddenFor.Ticks * timeScale)) };
            switch (TabLifecycle.Decide(snapshot, lowMemory, allowDiscard, savePower))
            {
                case TabAction.Suspend:
                    if (await tab.SuspendAsync()) tab.Log($"Suspended tab {Urls.DisplayHost(tab.Url)}");
                    break;
                case TabAction.Discard:
                    due.Add((tab, snapshot.HiddenFor));
                    break;
            }
        }
        // The tab unused the longest goes first, and only as many as the budget allows; the others are suspended meanwhile.
        foreach (var (tab, _) in due.OrderByDescending(d => d.HiddenFor))
        {
            if (budget.Left <= 0)
            {
                if (await tab.SuspendAsync()) tab.Log($"Suspended tab {Urls.DisplayHost(tab.Url)}");
                continue;
            }
            if (_tabs.Contains(tab) && tab != _current && !InSplit(tab) && tab.Discard(ContentHostGrid))
            {
                budget.Left--;
                tab.Log($"Discarded tab {Urls.DisplayHost(tab.Url)}");
            }
        }
    }

    internal void ResetAfterBrowserExit(uint processId)
    {
        foreach (var tab in _tabs) tab.ResetAfterBrowserExit(ContentHostGrid, processId);
        UpdateToolbar();
    }

    internal async Task RestoreVisibleTabsAsync()
    {
        if (_current is not { } tab || tab.Page != InternalPage.None || tab.IsBlank) return;
        await tab.EnsureViewAsync(ContentHostGrid);
        if (_current != tab || !_tabs.Contains(tab)) return;
        tab.Show(true);
        UpdateToolbar();
        await ShowSplitPartnerAsync(tab);
    }

    /// <summary>
    /// The page changed by some other way than typing (a shortcut, a tab switch, a link in the
    /// library): the address bar stops editing, so it shows the new page instead of old typing.
    /// </summary>
    private void LeaveOmnibox()
    {
        CloseFind();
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

    // ---- Moving tabs between windows (W-02) -----------------------------------------------------

    /// <summary>The tab being dragged and the window it came from, while a drag is under way.</summary>
    private static (BrowserTab Tab, BrowserWindow Source)? _drag;

    private void OnTabDragStarting(TabView sender, TabViewTabDragStartingEventArgs args)
    {
        if (args.Tab.Tag is not BrowserTab tab) return;
        _drag = (tab, this);
        args.Data.Properties.Add("BrowsePocketTab", true);
        args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }

    /// <summary>Another BrowsePocket window's tab may be dropped here, but a private tab only into a private window.</summary>
    private void OnTabStripDragOver(object sender, DragEventArgs e)
    {
        if (_drag is { } drag && drag.Source != this && drag.Tab.IsPrivate == IsPrivate)
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }

    private void OnTabStripDrop(object sender, DragEventArgs e)
    {
        if (_drag is not { } drag || drag.Source == this || drag.Tab.IsPrivate != IsPrivate) return;
        _drag = null;
        // A tab can't move its WebView2 into another window, so it is re-created here from its address.
        var index = InsertionIndex(e.GetPosition(Tabs).X);
        drag.Source.RemoveForMove(drag.Tab);
        OpenTab(drag.Tab.Url.Length > 0 ? drag.Tab.Url : null, select: true, title: drag.Tab.Title, at: index);
        Activate();
    }

    /// <summary>Dropped on no tab strip: the tab leaves for a window of its own at the pointer.</summary>
    private void OnTabDroppedOutside(TabView sender, TabViewTabDroppedOutsideEventArgs args)
    {
        var drag = _drag;
        _drag = null;
        // Already moved by another window's strip, or the only tab here (a new window would change nothing).
        if (drag is not { } d || d.Source != this || args.Tab.Tag is not BrowserTab tab || !_tabs.Contains(tab) || _tabs.Count < 2) return;
        var window = MoveToNewWindow(tab);
        if (window != null) PlaceAtCursor(window);
    }

    /// <summary>Takes a tab out of this window into a new one, re-created from its address. Null when it is the only tab.</summary>
    private BrowserWindow? MoveToNewWindow(BrowserTab tab)
    {
        if (_tabs.Count < 2 || !_tabs.Contains(tab)) return null;
        var url = tab.Url;
        var title = tab.Title;
        var pinned = tab.Pinned;
        RemoveForMove(tab);
        return App.Current!.OpenWindow(IsPrivate, url.Length > 0 ? [url] : [], 0, [title], pinned: [pinned]);
    }

    /// <summary>The menu on a tab (right-click): reload, duplicate, pin, mute, split, move, groups, close.</summary>
    private MenuFlyout BuildTabMenu(BrowserTab tab)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Add(string text, Action action, Func<bool>? enabled = null)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            menu.Opening += (_, _) => item.IsEnabled = enabled?.Invoke() ?? true;
            return item;
        }
        Add("Reload", () => { if (tab == _current) tab.ReloadOrStop(); else { Tabs.SelectedItem = tab.Item; tab.ReloadOrStop(); } }, () => Urls.IsWeb(tab.Url));
        Add("Duplicate tab", () => OpenTab(tab.Url.Length > 0 ? tab.Url : null, select: true, opener: tab, title: tab.Title), () => Urls.IsWeb(tab.Url));
        var pinItem = Add("Pin tab", () => TogglePin(tab));
        var muteItem = Add("Mute tab", () => tab.ToggleMute(), () => tab.Core != null && (tab.PlayingAudio || tab.Muted));
        menu.Opening += (_, _) =>
        {
            pinItem.Text = tab.Pinned ? "Unpin tab" : "Pin tab";
            muteItem.Text = tab.Muted ? "Unmute tab" : "Mute tab";
        };
        Add("Open in split view", () => SplitWith(tab), () => _current != null && tab != _current && !IsSplit);
        Add("Move tab to new window", () => { if (InSplit(tab)) ExitSplit(); MoveToNewWindow(tab); }, () => _tabs.Count > 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddGroupItems(menu, tab);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Close other tabs", () => { foreach (var other in _tabs.Where(t => t != tab && !t.Pinned).ToList()) CloseTab(other); }, () => _tabs.Any(t => t != tab && !t.Pinned));
        Add("Close tab", () => CloseTab(tab));
        return menu;
    }

    private void TogglePin(BrowserTab tab)
    {
        var next = !tab.Pinned;
        tab.SetPinned(next);
        var currentIndex = _tabs.IndexOf(tab);
        if (currentIndex >= 0)
        {
            var targetIndex = next ? Math.Max(0, PinnedCount - 1) : PinnedCount;
            if (currentIndex != targetIndex) MoveTabInStrip(tab, targetIndex);
        }
        RefreshGroupLook();
        SaveSession();
    }

    private static void PlaceAtCursor(BrowserWindow window)
    {
        if (!GetCursorPos(out var point)) return;
        // A window torn off a tab is a normal-sized one, so it can sit where the tab was dropped.
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter overlapped) overlapped.Restore();
        // The tab strip sits near the window's top: put it under the pointer, not off to a corner.
        window.AppWindow.Move(new Windows.Graphics.PointInt32(point.X - 160, point.Y - 24));
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Point32 { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point32 point);

    private int InsertionIndex(double x)
    {
        for (var i = 0; i < Tabs.TabItems.Count; i++)
        {
            if (Tabs.ContainerFromIndex(i) is not FrameworkElement item) continue;
            var left = item.TransformToVisual(Tabs).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
            if (x < left + item.ActualWidth / 2) return i;
        }
        return _tabs.Count;
    }

    /// <summary>Takes a tab out of this window without remembering it as "recently closed". A window left empty closes.</summary>
    private void RemoveForMove(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        SelectNeighbourBeforeClosing(tab, index);
        tab.Changed -= OnTabChanged;
        tab.BlockedChanged -= OnTabBlockedChanged;
        tab.GroupChipTapped -= OnGroupChipTapped;
        if (ReferenceEquals(tab.Core?.Find, _findApi)) UnhookFind();
        if (tab == _current) CloseReader();
        tab.Close(ContentHostGrid);
        _tabs.RemoveAt(index);
        Tabs.TabItems.Remove(tab.Item);
        if (_tabs.Count == 0)
        {
            Close();
            return;
        }
        if (_current == tab) Tabs.SelectedIndex = Math.Max(0, Math.Min(index - 1, _tabs.Count - 1));
        RefreshGroupLook();
        SaveSession();
    }

    /// <summary>Dragging inside the strip reorders its items: the tab list follows, so Ctrl+Tab and the saved session match.</summary>
    private void OnTabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        var order = Tabs.TabItems.Select(i => (i as TabViewItem)?.Tag as BrowserTab).Where(t => t != null).ToList();
        if (order.Count != _tabs.Count || order.SequenceEqual(_tabs)) return;
        _tabs.Clear();
        _tabs.AddRange(order!);
        SaveSession();
    }

    private void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (InSplit(tab)) ExitSplit();
        SelectNeighbourBeforeClosing(tab, index);
        StopReadingFor(tab);
        if (!IsPrivate && Urls.IsWeb(tab.Url)) _closed.Push((tab.Url, tab.Title));
        tab.Changed -= OnTabChanged;
        tab.BlockedChanged -= OnTabBlockedChanged;
        tab.GroupChipTapped -= OnGroupChipTapped;
        if (ReferenceEquals(tab.Core?.Find, _findApi)) UnhookFind();
        if (tab == _current) CloseReader();
        tab.Close(ContentHostGrid);
        _tabs.RemoveAt(index);
        Tabs.TabItems.Remove(tab.Item);
        if (_tabs.Count == 0)
        {
            Close();
            return;
        }
        if (_current == tab) Tabs.SelectedIndex = Math.Max(0, Math.Min(index - 1, _tabs.Count - 1));
        RefreshGroupLook();
        SaveSession();
    }

    

    /// <summary>
    /// When the selected tab is about to close, the tab to its left is selected (the new first tab when the first one closes).
    /// Done before the closing tab goes, so the selection moves once, straight to the right tab, instead of the tab strip
    /// picking a neighbour first.
    /// </summary>
    private void SelectNeighbourBeforeClosing(BrowserTab tab, int index)
    {
        if (tab != _current || _tabs.Count < 2) return;
        Tabs.SelectedItem = _tabs[index > 0 ? index - 1 : 1].Item;
    }

private void ReopenClosedTab()
    {
        if (_closed.TryPop(out var closed)) OpenTab(closed.Url, select: true, title: closed.Title);
    }

    private async void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_regrouping) return;
        var tab = (Tabs.SelectedItem as TabViewItem)?.Tag as BrowserTab;
        if (tab == null) return;
        EnsureGroupExpanded(tab);
        CloseFind();
        CloseReader();
        CloseAiPanel(); // an answer belongs to the page it was asked about
        CloseScreenshot();
        LeaveOmnibox();
        var leaving = _current;
        _current = tab;
        // Choosing a tab outside the two panes ends the split view.
        var splitEnds = IsSplit && !InSplit(tab);
        // A picture of the page we are leaving, for its hover preview (kept in memory only). It
        // stays visible until the picture is taken; the new tab is shown after.
        if (leaving != null && leaving != tab && leaving.Page == InternalPage.None && leaving.State == TabState.Live && (splitEnds || !InSplit(leaving))) await leaving.CaptureThumbnailAsync();
        if (_current != tab) return; // Another tab was chosen meanwhile; its own handler takes over.
        if (splitEnds) ExitSplit();
        else if (leaving != null && leaving != tab && !InSplit(leaving)) leaving.Show(false);
        ApplySplitLayout();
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
            FocusOmnibox(empty: true);
        }
        await ShowSplitPartnerAsync(tab);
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
        FocusOmnibox(empty: true);
    }

    private string _lastUrl = "";

    private void OnTabChanged(BrowserTab tab)
    {
        CheckReadingPage(tab);
        if (tab != _current) return;
        if (tab.Url != _lastUrl && tab.ReaderOpen == false) CloseReader();
        _lastUrl = tab.Url;
        UpdateToolbar();
        SaveSession();
    }

    private void OnTabBlockedChanged(BrowserTab tab)
    {
        if (tab == _current) UpdateShield(tab);
    }

    private void UpdateShield(BrowserTab tab)
    {
        ShieldCount.Text = tab.Blocked.ToString();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ShieldButton,
            tab.BlockingOnHere ? SiteInfo.Plural(tab.Blocked) : "Blocking is off for this site");
    }

    private string? _starUrl;
    private long _starBookmarkVersion = -1;
    private bool _starIsBookmarked;

    private bool IsBookmarkedCached(string url)
    {
        var version = Engine.Data.Bookmarks.Version;
        if (_starBookmarkVersion == version && string.Equals(_starUrl, url, StringComparison.Ordinal))
            return _starIsBookmarked;
        _starIsBookmarked = Engine.Data.Bookmarks.IsBookmarked(url);
        _starUrl = url;
        _starBookmarkVersion = version;
        return _starIsBookmarked;
    }

    /// <summary>
    /// A page called window.close(). The tab closes, and if it was a pop-up its opener is selected again, so a sign-in
    /// pop-up hands the person back to the page that asked for it. The window's last tab isn't closed by a page.
    /// </summary>
    public void CloseFromPage(BrowserTab tab)
    {
        if (!_tabs.Contains(tab)) return;
        var opener = tab.Opener is { } weak && weak.TryGetTarget(out var o) && _tabs.Contains(o) ? o : null;
        if (_tabs.Count == 1 && opener == null) return;
        CloseTab(tab);
        if (opener != null && _tabs.Contains(opener)) Tabs.SelectedItem = opener.Item;
    }

    /// <summary>Brings this window forward with <paramref name="tab"/> selected (from a toast). False when the tab isn't here any more.</summary>
    public bool FocusTab(BrowserTab tab)
    {
        if (!_tabs.Contains(tab)) return false;
        EnsureGroupExpanded(tab);
        Tabs.SelectedItem = tab.Item;
        Activate();
        return true;
    }

    private void SelectTabOffset(int offset)
    {
        if (_tabs.Count == 0 || _current == null) return;
        Tabs.SelectedIndex = (_tabs.IndexOf(_current) + offset + _tabs.Count) % _tabs.Count;
    }

    private void LoadTopSites()
    {
        RefreshFeedsView();
        UpdateGreeting();
        NewTabPage.ChangeView(null, 0, null, true);
        if (IsPrivate)
        {
            TopSitesSection.Visibility = Visibility.Collapsed;
            return;
        }
        // Pinned sites first, then most-visited ones fill the rest of the eight places (FR-08).
        var pinned = Engine.Data.Pinned.List();
        var pinnedHosts = pinned.Select(p => Urls.Host(p.Url)).ToHashSet();
        var dark = IsDark;
        var rows = pinned.Select(p => new TileRow(string.IsNullOrWhiteSpace(p.Title) ? Urls.DisplayHost(p.Url) : p.Title, p.Url, p.Id, dark)).ToList();
        rows.AddRange(Engine.Data.History.MostVisited(8)
            .Where(h => !pinnedHosts.Contains(Urls.Host(h.Url)))
            .Select(h => new TileRow(string.IsNullOrWhiteSpace(h.Title) ? Urls.DisplayHost(h.Url) : h.Title, h.Url, 0, dark))
            .Take(Math.Max(0, 8 - rows.Count)));
        TopSites.ItemsSource = rows;
        TopSitesSection.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadContinueCard();
    }

    /// <summary>The "Continue" card: tabs closed in this window, to reopen with one click.</summary>
    private void LoadContinueCard()
    {
        ContinueList.Children.Clear();
        var recent = _closed.Take(3).ToList();
        ContinueCard.Visibility = recent.Count > 0 && !IsPrivate ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (url, title) in recent)
        {
            var button = new HyperlinkButton { Content = string.IsNullOrWhiteSpace(title) ? Urls.Short(url) : title, Padding = new Thickness(4, 2, 4, 2) };
            ToolTipService.SetToolTip(button, Urls.Short(url));
            button.Click += (_, _) => OpenUrl(url);
            ContinueList.Children.Add(button);
        }
    }

    /// <summary>Right-click on a tile: pin or unpin it, or take a most-visited site off the page.</summary>
    private void OnTopSitesRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not TileRow tile) return;
        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) =>
            {
                action();
                LoadTopSites();
            };
            menu.Items.Add(item);
        }
        Add("Open in new tab", () => OpenUrl(tile.Url, newTab: true));
        if (tile.IsPinned) Add("Unpin", () => Engine.Data.Pinned.Delete(tile.PinnedId));
        else Add("Pin to this page", () => Engine.Data.Pinned.Add(tile.Url, tile.Title));
        menu.ShowAt((FrameworkElement)e.OriginalSource, e.GetPosition((FrameworkElement)e.OriginalSource));
        e.Handled = true;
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
        HomeBackdrop.Visibility = NewTabPage.Visibility;
        Library.Visibility = tab.Page == InternalPage.Library ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tab.Page == InternalPage.Settings ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = tab.Page == InternalPage.About ? Visibility.Visible : Visibility.Collapsed;
        if (tab.Page == InternalPage.About) AboutView.Refresh();
        if (tab.Page == InternalPage.Settings) SettingsView.Refresh();
        if (tab.Page == InternalPage.Library) Library.Refresh();
        tab.Show(true);

        BackButton.IsEnabled = tab.CanGoBack || tab.CanReturnToPage;
        HomeButton.Visibility = Engine.Settings.ShowHomeButton ? Visibility.Visible : Visibility.Collapsed;
        ForwardButton.IsEnabled = tab.CanGoForward;
        ReloadIcon.Glyph = tab.Loading ? "" : "";
        ToolTipService.SetToolTip(ReloadButton, tab.Loading ? "Stop (Esc)" : "Reload (F5)");
        Progress.Visibility = tab.Loading ? Visibility.Visible : Visibility.Collapsed;
        UpdateShield(tab);
        ShieldButton.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        ShieldIcon.Opacity = tab.BlockingOnHere ? 1 : 0.4;
        SecurityIcon.Glyph = tab.OfflineOf != null ? "\uE7C3" : tab.Page != InternalPage.None ? "" : tab.IsBlank ? ""
            : tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "" : "";
        SiteButton.IsEnabled = web;
        ReaderButton.Visibility = web && (tab.Readerable || tab.ReaderOpen) ? Visibility.Visible : Visibility.Collapsed;
        StarButton.Visibility = web && !IsPrivate ? Visibility.Visible : Visibility.Collapsed;
        if (web && !IsPrivate) StarIcon.Glyph = IsBookmarkedCached(tab.Url) ? "" : "";
        if (!_omniboxFocused) Omnibox.Text = tab.OfflineOf != null ? "Saved copy of " + Urls.Short(tab.OfflineOf) : DisplayText(tab.Url);

        var imitation = tab.Imitation;
        if (imitation != null) SecurityIcon.Glyph = ""; // a held address gets a warning, not a padlock
        var problem = imitation != null ? ($"{Urls.DisplayHost(tab.Url)} may be pretending to be {imitation.Brand}", $"{imitation.Why} Sites like this are used to steal passwords and card details. Only continue if you know and trust this address.")
            : tab.InsecureFallbackUrl is { } insecure ?("This site isn't secure", $"{Urls.DisplayHost(insecure)} doesn't support an encrypted connection, and HTTPS-only mode stopped the page from loading over plain http. Anything you send to it could be read by others on the network.")
            : tab.Unresponsive ? ("This page isn't responding", "You can wait for the page or reload it.")
            : tab.Crashed ? ("This page crashed", "Reload the page to try again.")
            : tab.Error is { } error ? ("This page can't be shown", error)
            : default;
        ErrorPanel.Visibility = problem == default || !web ? Visibility.Collapsed : Visibility.Visible;
        if (problem != default)
        {
            ErrorTitle.Text = problem.Item1;
            ErrorText.Text = problem.Item2;
            ErrorBack.Visibility = tab.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
            var held = tab.InsecureFallbackUrl != null || imitation != null;
            ErrorContinue.Visibility = held ? Visibility.Visible : Visibility.Collapsed;
            ErrorContinue.Content = imitation != null ? "Continue to this site anyway" : "Continue to the http page";
            ErrorReload.Visibility = held ? Visibility.Collapsed : Visibility.Visible;
            ErrorWait.Visibility = tab.Unresponsive ? Visibility.Visible : Visibility.Collapsed;
            var real = imitation?.RealSite is { Length: > 0 } site ? site : null;
            ErrorGoReal.Visibility = real != null ? Visibility.Visible : Visibility.Collapsed;
            ErrorGoReal.Content = real != null ? $"Go to {real}" : "";
            ErrorGoReal.Tag = real;
            // The warning leads to safety first: the real site is the main button, going back the second.
            ErrorBack.Visibility = tab.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
        }
        EdgeMenuItem.IsEnabled = web && Urls.IsWeb(tab.Url);
        ScreenshotMenuItem.IsEnabled = web;
        // The picture on screen belongs to one page: it goes when that page gives way to another view.
        if (_shotTab != null && (tab != _shotTab || !web || ErrorPanel.Visibility == Visibility.Visible)) CloseScreenshot();
        UpdateStreamingBar(web && imitation == null && !IsPrivate ? ProtectedVideo.SiteName(tab.Url) : null);
        var aiHere = web && AiAvailable;
        AiSummariseItem.Visibility = aiHere ? Visibility.Visible : Visibility.Collapsed;
        AiAskItem.Visibility = aiHere ? Visibility.Visible : Visibility.Collapsed;
        var finds = web && imitation == null && !tab.MediaBarDismissed && Engine.Settings.IdmMediaBar && IdmService.Available
            ? tab.MediaFinds : [];
        MediaBar.Visibility = finds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (finds.Count > 0)
        {
            MediaText.Text = finds.Count > 1 ? $"Download media ({finds.Count})…" : finds[0].Kind == "audio" ? "Download this audio" : "Download this video";
            ToolTipService.SetToolTip(MediaButton, finds.Count > 1 ? "Choose what to download with Internet Download Manager" : finds[0].Describe() + " — with Internet Download Manager");
        }
        UpdateDownloadsButton();
        RefreshBookmarksBar();
    }

    private void OnMediaDownload(object sender, RoutedEventArgs e)
    {
        if (_current is not { } tab || tab.MediaFinds.Count == 0) return;
        if (tab.MediaFinds.Count == 1)
        {
            _ = tab.SendToIdmAsync(tab.MediaFinds[0].Url);
            return;
        }
        var menu = new MenuFlyout();
        foreach (var find in tab.MediaFinds.Reverse())
        {
            var item = new MenuFlyoutItem { Text = $"{find.Describe()} — {Urls.Short(find.Url)}" };
            var url = find.Url;
            item.Click += (_, _) => _ = tab.SendToIdmAsync(url);
            menu.Items.Add(item);
        }
        menu.ShowAt(MediaButton);
    }

    // ---- Streaming sites: protected video plays in Edge, not here (ProtectedVideo) --------------------

    /// <summary>Services whose suggestion was closed in this window; it stays away for them until the window closes.</summary>
    private readonly HashSet<string> _streamingDismissed = [];

    private void UpdateStreamingBar(string? service)
    {
        var show = service != null && !_streamingDismissed.Contains(service);
        if (show)
        {
            StreamingBar.Tag = service;
            StreamingBar.Title = $"{service} videos may not play here";
            StreamingBar.Message = $"{service} only plays its protected videos in browsers it has approved, which BrowsePocket isn't. "
                + "Microsoft Edge plays them; your sign-in there is separate.";
        }
        if (StreamingBar.IsOpen != show) StreamingBar.IsOpen = show;
    }

    private void OnStreamingBarClosed(InfoBar sender, InfoBarClosedEventArgs e)
    {
        if (e.Reason == InfoBarCloseReason.CloseButton && sender.Tag is string service) _streamingDismissed.Add(service);
    }

    private async void OnOpenInEdge(object sender, RoutedEventArgs e)
    {
        if (_current is not { Page: InternalPage.None } tab || ProtectedVideo.EdgeUri(tab.Url) is not { } link) return;
        // Edge opens it in a normal window, so it lands in Edge's history: say so before a private page leaves.
        if (IsPrivate && !await ConfirmAsync("Open in Microsoft Edge?",
                "Edge opens this page in a normal window, so it's saved in Edge's history.", "Open", "Cancel"))
            return;
        if (!await Launcher.LaunchUriAsync(new Uri(link))) ShowNote("Microsoft Edge couldn't be opened.");
    }

    private void OnMediaDismiss(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.MediaBarDismissed = true;
        UpdateToolbar();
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
        // A window that is closing takes the focus away too, after its XAML root has gone.
        if (Root.XamlRoot is not { } xamlRoot) return;
        // Focus moving into the suggestion list is still "in" the omnibox.
        if (FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused && IsInside(focused, Omnibox)) return;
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

    /// <summary>
    /// The cursor goes to the address bar. <paramref name="empty"/> is for a blank tab: the bar is emptied first, because
    /// while it has the cursor the toolbar leaves its text alone, and it would still hold the address of the tab before.
    /// </summary>
    private void FocusOmnibox() => FocusOmnibox(empty: false);

    private void FocusOmnibox(bool empty)
    {
        if (empty) Omnibox.Text = "";
        Omnibox.Focus(FocusState.Keyboard);
        _omniboxText?.SelectAll();
    }

    /// <summary>
    /// WinUI shows a "Ctrl+T" bubble over any control that owns a shortcut whenever Ctrl is held or the
    /// control gets focus. The tab strip's own buttons (and every tab) own such shortcuts; the menu lists them instead.
    /// </summary>
    private static void HideAcceleratorTips(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement element) element.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
            HideAcceleratorTips(child);
        }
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

    private void OnContinueInsecure(object sender, RoutedEventArgs e)
    {
        if (_current?.Imitation != null) _current.ContinueLookalike(ContentHostGrid);
        else _current?.ContinueInsecure(ContentHostGrid);
    }

    /// <summary>Windows installed a newer web engine; this one keeps running the old one until BrowsePocket restarts.</summary>
    private void ShowEngineUpdate()
    {
        var privateOpen = App.Current?.Windows.Any(w => w.IsPrivate) == true;
        EngineBar.Message = "Windows updated the web engine that draws pages. Restart BrowsePocket to use it; your tabs come back as they were"
            + (privateOpen ? ", except private windows, which close." : ".");
        EngineBar.IsOpen = true;
    }

    private void OnRestartForEngine(object sender, RoutedEventArgs e)
    {
        if (!App.Current!.RestartForEngineUpdate()) ShowNote("BrowsePocket couldn't restart itself. Close it and open it again.");
    }

    private void OnGoToRealSite(object sender, RoutedEventArgs e)
    {
        if (_current != null && ErrorGoReal.Tag is string site) Navigate(_current, "https://" + site, typed: true);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        _current?.GoBack();
        UpdateToolbar();
    }

    private void OnForward(object sender, RoutedEventArgs e) => _current?.GoForward();
    private void OnReload(object sender, RoutedEventArgs e) => _current?.ReloadOrStop();
    private void OnWaitForPage(object sender, RoutedEventArgs e) => _current?.WaitForRenderer();

    private void OnHome(object sender, RoutedEventArgs e) => GoHome();

    /// <summary>Home: the page chosen in Settings, or the new-tab page in this tab (the page it left stays behind Back).</summary>
    private void GoHome()
    {
        if (_current is not { } tab) return;
        LeaveOmnibox();
        CloseReader();
        var home = Engine.Settings.HomePage;
        if (Urls.IsWeb(home))
        {
            Navigate(tab, home, typed: false);
            return;
        }
        if (!tab.IsBlank) tab.ShowHome();
        UpdateToolbar();
        LoadTopSites();
        FocusOmnibox(empty: true);
    }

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
        var tab = _current;
        var url = tab.Url;
        if (!Engine.Data.ReadingList.Add(url, tab.Title))
        {
            ShowNote("Already in your reading list");
            return;
        }
        ShowNote("Saved to your reading list");
        _ = SaveOfflineCopyAsync(tab, url);
    }

    /// <summary>Takes an MHTML snapshot of the page for the list item (FR-11) and says when it is kept.</summary>
    private async Task SaveOfflineCopyAsync(BrowserTab tab, string url)
    {
        var mhtml = await tab.CaptureArchiveAsync();
        if (mhtml == null || Engine.Data.ReadingList.ByUrl(url) is not { } item) return;
        var saved = await Task.Run(() =>
        {
            try
            {
                return Engine.Data.SaveArchive(item.Id, mhtml);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Log($"Offline copy not saved: {e.Message}");
                return false;
            }
        });
        if (saved) ShowNote("Saved to your reading list, with an offline copy");
    }

    /// <summary>Opens a reading-list item's saved copy in a new tab: no scripts, and no network.</summary>
    public void OpenOfflineCopy(ReadingItem item)
    {
        Engine.Log($"Opening offline copy {item.ArchiveFile}");
        if (item.ArchiveFile == null || !File.Exists(Engine.Data.ArchivePath(item.ArchiveFile)))
        {
            ShowNote("The saved copy is missing. Opening the page instead.");
            OpenUrl(item.Url);
            return;
        }
        var tab = OpenTab(new Uri(Engine.Data.ArchivePath(item.ArchiveFile)).AbsoluteUri, select: true, title: item.Title);
        tab.MarkOffline(item.Url);
    }

    // ---- Share, copy link, QR code (FR-27, FR-35) -------------------------------------------------

    private BrowserTab? SharablePage => _current is { Page: InternalPage.None } tab && Urls.IsWeb(tab.Url) ? tab : null;

    private void OnCopyLink(object sender, RoutedEventArgs e)
    {
        if (SharablePage is not { } tab) return;
        Sharing.CopyLink(tab.Url);
        ShowNote("Link copied");
    }

    private void OnShare(object sender, RoutedEventArgs e)
    {
        if (SharablePage is { } tab) Sharing.Share(this, tab.Title, tab.Url);
    }

    private async void OnShowQr(object sender, RoutedEventArgs e)
    {
        if (SharablePage is not { } tab) return;
        if (IsPrivate)
        {
            ShowNote("Private windows don't make QR codes.");
            return;
        }
        await Sharing.ShowQrAsync(this, tab.Title, tab.Url);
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
        tab.SiteChanged();
        if (reload) tab.ReloadOrStop();
        UpdateToolbar();
    }

    // ---- Zoom (FR-25) ----------------------------------------------------------------------

    /// <summary>Zoom set in a private window lives only while the window does, and is not saved with the site.</summary>
    private readonly Dictionary<string, int> _privateZoom = [];

    /// <summary>The zoom level for a page: the site's saved level, or 100.</summary>
    public int ZoomFor(string url)
    {
        if (!Urls.IsWeb(url)) return Zoom.Default;
        if (IsPrivate) return _privateZoom.GetValueOrDefault(Urls.Origin(url), Zoom.Default);
        return Zoom.Clamp(Engine.Data.Sites.For(url).TextZoom ?? Zoom.Default);
    }

    /// <summary>One step in (+1) or out (-1), or back to 100 (0), for the selected page.</summary>
    public void ZoomStep(int direction)
    {
        if (LockService.Locked) return;
        if (_current is not { Page: InternalPage.None } tab || !Urls.IsWeb(tab.Url)) return;
        SetZoom(tab, Zoom.Step(ZoomFor(tab.Url), direction));
    }

    public void SetZoom(BrowserTab tab, int percent)
    {
        percent = Zoom.Clamp(percent);
        var origin = Urls.Origin(tab.Url);
        if (IsPrivate) _privateZoom[origin] = percent;
        else Engine.Data.Sites.Put(Engine.Data.Sites.For(tab.Url) with { TextZoom = percent == Zoom.Default ? null : percent });
        tab.SetZoom(percent);
        foreach (var window in App.Current?.Windows ?? [])
        {
            if (window.IsPrivate != IsPrivate) continue;
            if (IsPrivate && window != this) continue;
            foreach (var other in window.TabList)
            {
                if (other != tab && other.Page == InternalPage.None && Urls.Origin(other.Url) == origin)
                    other.SetZoom(percent);
            }
        }
        tab.Log($"Zoom {percent}% for {Urls.DisplayHost(tab.Url)}");
        ShowNote($"Zoom {Zoom.Label(percent)} for {Urls.DisplayHost(tab.Url)}");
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

    // ---- Find on page (FR-21) --------------------------------------------------------------

    private CoreWebView2Find? _findApi;

    public void ShowFind()
    {
        if (_current?.Core is not { } core || _current.Page != InternalPage.None) return;
        FindBar.Visibility = Visibility.Visible;
        HookFind(core);
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
        if (FindBox.Text.Length > 0) _ = StartFindAsync();
    }

    private void HookFind(CoreWebView2 core)
    {
        if (ReferenceEquals(_findApi, core.Find)) return;
        UnhookFind();
        _findApi = core.Find;
        _findApi.MatchCountChanged += OnFindCountChanged;
        _findApi.ActiveMatchIndexChanged += OnFindCountChanged;
    }

    private void UnhookFind()
    {
        if (_findApi == null) return;
        _findApi.MatchCountChanged -= OnFindCountChanged;
        _findApi.ActiveMatchIndexChanged -= OnFindCountChanged;
        _findApi = null;
    }

    private void OnFindCountChanged(CoreWebView2Find sender, object args) => DispatcherQueue.TryEnqueue(UpdateFindCount);

    private void UpdateFindCount()
    {
        if (_findApi == null || FindBox.Text.Length == 0)
        {
            FindCount.Text = "";
            return;
        }
        var count = _findApi.MatchCount;
        FindCount.Text = count <= 0 ? "No matches" : $"{_findApi.ActiveMatchIndex} of {count}";
    }

    private async Task StartFindAsync()
    {
        if (_current?.Core is not { } core) return;
        if (FindBox.Text.Length == 0)
        {
            _findApi?.Stop();
            FindCount.Text = "";
            return;
        }
        HookFind(core);
        var options = core.Environment.CreateFindOptions();
        options.FindTerm = FindBox.Text;
        options.IsCaseSensitive = FindCase.IsChecked == true;
        options.ShouldHighlightAllMatches = true;
        options.SuppressDefaultFindDialog = true;
        try
        {
            await _findApi!.StartAsync(options);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            if (!IsPrivate) Engine.Log($"Find failed: {e.Message}");
        }
        UpdateFindCount();
    }

    public void CloseFind()
    {
        if (FindBar.Visibility != Visibility.Visible)
        {
            UnhookFind();
            return;
        }
        FindBar.Visibility = Visibility.Collapsed;
        try
        {
            _findApi?.Stop();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // The page went away; nothing is left to clear.
        }
        UnhookFind();
        FindCount.Text = "";
        _current?.Focus();
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => _ = StartFindAsync();
    private void OnFindOptionChanged(object sender, RoutedEventArgs e) => _ = StartFindAsync();
    private void OnFindClose(object sender, RoutedEventArgs e) => CloseFind();
    private void OnFindNext(object sender, RoutedEventArgs e) => FindStep(forward: true);
    private void OnFindPrevious(object sender, RoutedEventArgs e) => FindStep(forward: false);

    private void FindStep(bool forward)
    {
        if (FindBar.Visibility != Visibility.Visible)
        {
            ShowFind();
            return;
        }
        if (_findApi == null || FindBox.Text.Length == 0) return;
        if (forward) _findApi.FindNext(); else _findApi.FindPrevious();
    }

    private void OnFindKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                FindStep(forward: !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down));
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                CloseFind();
                e.Handled = true;
                break;
        }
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
    private void OnOpenAbout(object sender, RoutedEventArgs e) => OpenInternal(InternalPage.About);
    private void OnPrint(object sender, RoutedEventArgs e) => _current?.Print();
    private void OnClearData(object sender, RoutedEventArgs e) => _ = SettingsPage.ClearBrowsingDataAsync(this);
    private void OnTabSearch(object sender, RoutedEventArgs e) => _ = ShowTabSearchAsync();
    private void OnTabsMemory(object sender, RoutedEventArgs e) => _ = ShowTabsMemoryAsync();

    private void OnFind(object sender, RoutedEventArgs e) => ShowFind();

    private void CloseActiveTab()
    {
        if (_current == null) return;
        if (_current.Pinned)
        {
            ShowNote("This tab is pinned. Right-click it to unpin or close.");
            return;
        }
        CloseTab(_current);
    }

    private sealed record TabSearchItem(string Title, string Detail, BrowserWindow? Window, BrowserTab? Tab, string? ClosedUrl);

    private async Task ShowTabSearchAsync()
    {
        var query = new TextBox { PlaceholderText = "Search open and recently closed tabs…", Margin = new Thickness(0, 0, 0, 8) };
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, MaxHeight = 360 };
        var dialog = new ContentDialog
        {
            Title = "Search tabs",
            Content = new StackPanel { Width = 460, Children = { query, list } },
            CloseButtonText = "Close",
        };

        List<TabSearchItem> BuildItems(string filter)
        {
            var items = new List<TabSearchItem>();
            foreach (var w in App.Current?.Windows ?? [])
            {
                foreach (var t in w.TabList)
                {
                    var flags = new List<string>();
                    if (w.IsPrivate) flags.Add("Private");
                    if (t.Pinned) flags.Add("Pinned");
                    if (w.GroupOf(t) is { } g) flags.Add(g.Name);
                    if (t.Muted) flags.Add("Muted");
                    else if (t.PlayingAudio) flags.Add("Audio");
                    if (t.Discarded) flags.Add("Discarded");
                    else if (t.State == TabState.Suspended) flags.Add("Suspended");
                    var urlText = t.Url.Length > 0 ? Urls.Short(t.Url) : "New tab";
                    var detail = flags.Count > 0 ? $"{string.Join(" · ", flags)} — {urlText}" : urlText;
                    if (filter.Length == 0 || t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || t.Url.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        items.Add(new TabSearchItem(t.Title, detail, w, t, null));
                }
            }
            if (!IsPrivate)
            {
                foreach (var (url, title) in _closed.Take(8))
                {
                    var display = string.IsNullOrWhiteSpace(title) ? Urls.Short(url) : title;
                    if (filter.Length == 0 || display.Contains(filter, StringComparison.OrdinalIgnoreCase) || url.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        items.Add(new TabSearchItem(display, $"Recently closed — {Urls.Short(url)}", null, null, url));
                }
            }
            return items;
        }

        void Render()
        {
            var matches = BuildItems(query.Text.Trim());
            list.Items.Clear();
            foreach (var m in matches)
            {
                var panel = new StackPanel { Padding = new Thickness(0, 4, 0, 4), Tag = m };
                panel.Children.Add(new TextBlock { Text = m.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                panel.Children.Add(new TextBlock { Text = m.Detail, FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Items.Add(panel);
            }
        }

        void Pick(TabSearchItem m)
        {
            dialog.Hide();
            if (m.Window != null && m.Tab != null)
            {
                m.Window.EnsureGroupExpanded(m.Tab);
                m.Window.FocusTab(m.Tab);
            }
            else if (m.ClosedUrl != null)
            {
                OpenTab(m.ClosedUrl, select: true, title: m.Title);
            }
        }

        query.TextChanged += (_, _) => Render();
        query.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && list.Items.FirstOrDefault() is FrameworkElement { Tag: TabSearchItem first })
            {
                Pick(first);
                e.Handled = true;
            }
        };
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: TabSearchItem chosen }) Pick(chosen);
        };
        Render();
        await ShowDialogAsync(dialog);
    }

    private async Task ShowTabsMemoryAsync()
    {
        var rows = new StackPanel { Spacing = 8 };
        var dialog = new ContentDialog
        {
            Title = "Tabs and memory",
            Content = new ScrollViewer { Content = rows, MaxHeight = 420, Width = 480 },
            PrimaryButtonText = "Suspend idle tabs",
            CloseButtonText = "Close",
        };

        void Render()
        {
            rows.Children.Clear();
            if (PowerStatus.Saving)
                rows.Children.Add(new TextBlock { Text = "Saving power: hidden tabs are paused after 1 minute.", FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            foreach (var t in _tabs.ToList())
            {
                var grid = new Grid { ColumnSpacing = 8 };
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var stateLabel = t == _current || InSplit(t) ? "Active"
                    : t.Discarded ? "Discarded"
                    : t.State == TabState.Suspended ? "Suspended"
                    : t.State == TabState.Live ? "Live"
                    : "New tab";
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = t.Title, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                info.Children.Add(new TextBlock { Text = $"{stateLabel}{(t.PlayingAudio ? " · Audio" : "")}{(t.Pinned ? " · Pinned" : "")}", FontSize = 12, Opacity = 0.7 });
                grid.Children.Add(info);

                var canSuspend = TabLifecycle.CanSuspend(t.Snapshot(t == _current || InSplit(t)));
                var suspendBtn = new Button { Content = "Suspend", IsEnabled = canSuspend, VerticalAlignment = VerticalAlignment.Center };
                suspendBtn.Click += async (_, _) => { await t.SuspendAsync(); Render(); };
                Grid.SetColumn(suspendBtn, 1);
                grid.Children.Add(suspendBtn);

                var canDiscard = t.Page == InternalPage.None && Urls.IsWeb(t.Url) && TabLifecycle.CanDiscard(t.Snapshot(t == _current || InSplit(t)));
                var discardBtn = new Button { Content = "Discard", IsEnabled = canDiscard, VerticalAlignment = VerticalAlignment.Center };
                discardBtn.Click += (_, _) => { t.Discard(ContentHostGrid); Render(); };
                Grid.SetColumn(discardBtn, 2);
                grid.Children.Add(discardBtn);

                rows.Children.Add(grid);
            }
        }

        Render();
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
        {
            var count = 0;
            foreach (var t in _tabs.ToList())
            {
                if (t != _current && !InSplit(t) && await t.SuspendAsync())
                    count++;
            }
            ShowNote(count == 0 ? "No idle live tabs to suspend" : count == 1 ? "Suspended 1 idle tab" : $"Suspended {count} idle tabs");
        }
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

    /// <summary>
    /// Full screen (a video's full-screen button, or F11): the page fills the screen, so the tab strip,
    /// toolbar and bookmarks bar go away until it ends (Esc in the video, or F11).
    /// </summary>
    public void SetFullScreen(bool on)
    {
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        var chrome = on ? Visibility.Collapsed : Visibility.Visible;
        Tabs.Visibility = chrome;
        ToolbarHost.Visibility = chrome;
        AuxHost.Visibility = chrome;
        MediaBar.Margin = new Thickness(0, on ? 12 : 56, 24, 0);
        // The control that had focus (the address bar) is hidden now; keep keys, such as F11 to leave, working.
        if (on)
        {
            if (_current?.IsBlank == true) HomeSearch.Focus(FocusState.Programmatic);
            else _current?.Focus();
        }
    }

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
        VirtualKey.Home => "Home",
        (VirtualKey)188 => "Comma",
        (VirtualKey)187 => "Equal",
        (VirtualKey)189 => "Minus",
        VirtualKey.Add => "NumpadAdd",
        VirtualKey.Subtract => "NumpadSubtract",
        VirtualKey.NumberPad0 => "Numpad0",
        _ => null,
    };

    private void AddKeyboardShortcuts()
    {
        void Add(VirtualKeyModifiers modifiers, VirtualKey key, Action action)
        {
            // While the app is locked, shortcuts do nothing: the pages are hidden and must stay untouched.
            var unguarded = action;
            action = () =>
            {
                if (LockService.Locked) return;
                // Any other shortcut acts on the page, so a screenshot held over it goes first.
                if (!(key == VirtualKey.S && modifiers.HasFlag(VirtualKeyModifiers.Shift))) CloseScreenshot();
                unguarded();
            };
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
        Add(ctrlShift, VirtualKey.E, ToggleSplit);
        Add(ctrlShift, VirtualKey.S, () => _ = TakeScreenshotAsync());
        Add(ctrlShift, VirtualKey.A, () => _ = ShowTabSearchAsync());
        Add(ctrlShift, VirtualKey.U, () => _ = ToggleReadAloudAsync());
        Add(ctrl, VirtualKey.W, CloseActiveTab);
        Add(ctrl, VirtualKey.F4, CloseActiveTab);
        Add(ctrlShift, VirtualKey.T, ReopenClosedTab);
        Add(ctrl, VirtualKey.Tab, () => SelectTabOffset(1));
        Add(ctrlShift, VirtualKey.Tab, () => SelectTabOffset(-1));
        Add(ctrl, VirtualKey.L, FocusOmnibox);
        Add(VirtualKeyModifiers.Menu, VirtualKey.D, FocusOmnibox);
        Add(VirtualKeyModifiers.None, VirtualKey.F6, FocusOmnibox);
        Add(VirtualKeyModifiers.Menu, VirtualKey.Left, () => { _current?.GoBack(); UpdateToolbar(); });
        Add(VirtualKeyModifiers.Menu, VirtualKey.Right, () => _current?.GoForward());
        Add(VirtualKeyModifiers.Menu, VirtualKey.Home, GoHome);
        Add(VirtualKeyModifiers.None, VirtualKey.F5, () => _current?.ReloadOrStop());
        Add(ctrl, VirtualKey.R, () => _current?.ReloadOrStop());
        Add(ctrl, VirtualKey.P, () => _current?.Print());
        Add(ctrl, VirtualKey.D, ToggleBookmark);
        Add(ctrl, VirtualKey.F, ShowFind);
        Add(VirtualKeyModifiers.None, VirtualKey.F3, () => FindStep(forward: true));
        Add(VirtualKeyModifiers.Shift, VirtualKey.F3, () => FindStep(forward: false));
        Add(ctrl, VirtualKey.H, () => OpenInternal(InternalPage.Library, "history"));
        Add(ctrlShift, VirtualKey.B, ToggleBookmarksBar);
        Add(ctrlShift, VirtualKey.O, () => OpenInternal(InternalPage.Library, "bookmarks"));
        Add(ctrl, VirtualKey.J, () => OpenInternal(InternalPage.Library, "downloads"));
        Add(ctrl, (VirtualKey)188, () => OpenInternal(InternalPage.Settings)); // Ctrl+,
        Add(ctrlShift, VirtualKey.Delete, () => _ = SettingsPage.ClearBrowsingDataAsync(this));
        Add(VirtualKeyModifiers.None, VirtualKey.F9, () => _ = ToggleReaderAsync());
        // Zoom (FR-25): Ctrl+plus, Ctrl+minus and Ctrl+0, with Ctrl+wheel forwarded by the page script.
        Add(ctrl, (VirtualKey)187, () => ZoomStep(1));
        Add(ctrlShift, (VirtualKey)187, () => ZoomStep(1));
        Add(ctrl, VirtualKey.Add, () => ZoomStep(1));
        Add(ctrl, (VirtualKey)189, () => ZoomStep(-1));
        Add(ctrl, VirtualKey.Subtract, () => ZoomStep(-1));
        Add(ctrl, VirtualKey.Number0, () => ZoomStep(0));
        Add(ctrl, VirtualKey.NumberPad0, () => ZoomStep(0));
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
            Tabs = saved.Select(t => new SessionTab(t.Url, t.Title, GroupOf(t)?.Id, t.Pinned)).ToList(),
            Selected = Math.Max(0, _current == null ? 0 : saved.IndexOf(_current)),
            Groups = GroupsForSession(saved),
        };
    }

    private void SaveSession()
    {
        if (!IsPrivate) App.Current!.SaveSession();
    }

    /// <summary>One empty new tab and nothing closed: restoring tabs from this window can replace it.</summary>
    internal bool IsUnused => _tabs is [{ IsBlank: true }] && _closed.Count == 0;

    /// <summary>Asks, in normal windows, whether to reopen the tabs left by a crash or a Windows shutdown.</summary>
    internal void UpdateRestoreBar()
    {
        var waiting = IsPrivate ? 0 : App.Current!.UnansweredWindows.Sum(w => w.Tabs.Count);
        if (waiting > 0)
        {
            var windows = App.Current!.UnansweredWindows.Count;
            var what = waiting == 1 ? "1 tab was" : $"{waiting} tabs{(windows > 1 ? $" in {windows} windows" : "")} were";
            RestoreBar.Message = $"{what} open when BrowsePocket last shut down unexpectedly.";
        }
        RestoreBar.IsOpen = waiting > 0;
    }

    private void OnRestoreTabs(object sender, RoutedEventArgs e) => App.Current!.RestorePreviousTabs(this);

    private void OnDontRestoreTabs(object sender, RoutedEventArgs e) => App.Current!.DiscardPreviousTabs();

    /// <summary>
    /// Closing the last private window wipes its profile before the views close. Closing the last
    /// normal window clears any WebView2 data requested by the "Clear on exit" toggles while the
    /// normal profile is still alive.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closingConfirmed) return;
        if (IsPrivate)
        {
            if (App.Current!.HasOtherPrivateWindow(this)) return;
            args.Cancel = true;
            _closingConfirmed = true;
            try
            {
                var profile = _tabs.Select(t => t.Core?.Profile).FirstOrDefault(p => p != null) ?? _readerView?.CoreWebView2?.Profile;
                if (profile != null) await profile.ClearBrowsingDataAsync();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Engine.Log($"Private data cleanup failed ({e.GetType().Name}).");
            }
            Engine.Downloads.ForgetPrivate();
            foreach (var tab in _tabs.ToList()) tab.Close(ContentHostGrid);
            _readerView?.Close();
            Close();
            return;
        }

        if (App.Current!.HasOtherNormalWindow(this)) return;
        var s = Engine.Settings;
        var kinds = (CoreWebView2BrowsingDataKinds)0;
        if (s.ClearHistoryOnExit) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (s.ClearCookiesOnExit) kinds |= CoreWebView2BrowsingDataKinds.AllSite;
        if (s.ClearCacheOnExit) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (kinds == 0 || Engine.NormalProfile is not { } normalProfile) return;

        args.Cancel = true;
        _closingConfirmed = true;
        try
        {
            await normalProfile.ClearBrowsingDataAsync(kinds);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Engine.Log($"Clear on exit failed: {e.Message}");
        }
        foreach (var tab in _tabs.ToList()) tab.Close(ContentHostGrid);
        _readerView?.Close();
        Close();
    }
}
