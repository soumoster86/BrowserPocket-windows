using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BrowsePocket.App;

/// <summary>
/// The window's commands (Shortcuts.Commands), run from keyboard shortcuts the person can change (Settings › Keyboard
/// shortcuts) and from the command palette, which also finds open tabs, bookmarks and history.
/// </summary>
public sealed partial class BrowserWindow
{
    /// <summary>What each command does in this window.</summary>
    private Dictionary<string, Action>? _commandActions;

    private Dictionary<string, Action> CommandActions => _commandActions ??= new()
    {
        ["newtab"] = NewTab,
        ["newwindow"] = () => App.Current!.OpenWindow(false, []),
        ["newprivate"] = () => App.Current!.OpenWindow(true, []),
        ["closetab"] = CloseActiveTab,
        ["reopentab"] = ReopenClosedTab,
        ["nexttab"] = () => SelectTabOffset(1),
        ["prevtab"] = () => SelectTabOffset(-1),
        ["duplicatetab"] = () => { if (_current is { } t && Urls.IsWeb(t.Url)) OpenTab(t.Url, select: true, opener: t, title: t.Title); },
        ["pintab"] = () => { if (_current is { } t) TogglePin(t); },
        ["mutetab"] = () => { if (_current is { Core: not null } t) t.ToggleMute(); },
        ["tabsearch"] = () => _ = ShowTabSearchAsync(),
        ["verticaltabs"] = () => Engine.UpdateSettings(s => s with { VerticalTabs = !s.VerticalTabs }),
        ["split"] = ToggleSplit,
        ["sessions"] = () => _ = ShowSavedSessionsAsync(),
        ["palette"] = ShowPalette,
        ["back"] = () => { _current?.GoBack(); UpdateToolbar(); },
        ["forward"] = () => _current?.GoForward(),
        ["reload"] = () => _current?.ReloadOrStop(),
        ["home"] = GoHome,
        ["address"] = FocusOmnibox,
        ["find"] = ShowFind,
        ["findnext"] = () => FindStep(forward: true),
        ["findprev"] = () => FindStep(forward: false),
        ["bookmark"] = ToggleBookmark,
        ["readinglist"] = () => OnAddToReadingList(this, new RoutedEventArgs()),
        ["reader"] = () => _ = ToggleReaderAsync(),
        ["readaloud"] = () => _ = ToggleReadAloudAsync(),
        ["screenshot"] = () => _ = TakeScreenshotAsync(),
        ["print"] = () => _current?.Print(),
        ["pdf"] = () => OnSavePdf(this, new RoutedEventArgs()),
        ["copylink"] = () => OnCopyLink(this, new RoutedEventArgs()),
        ["share"] = () => OnShare(this, new RoutedEventArgs()),
        ["qr"] = () => OnShowQr(this, new RoutedEventArgs()),
        ["edge"] = () => OnOpenInEdge(this, new RoutedEventArgs()),
        ["zoomin"] = () => ZoomStep(1),
        ["zoomout"] = () => ZoomStep(-1),
        ["zoomreset"] = () => ZoomStep(0),
        ["fullscreen"] = () => SetFullScreen(AppWindow.Presenter.Kind != Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen),
        ["history"] = () => OpenInternal(InternalPage.Library, "history"),
        ["bookmarks"] = () => OpenInternal(InternalPage.Library, "bookmarks"),
        ["bookmarksbar"] = ToggleBookmarksBar,
        ["downloads"] = () => OpenInternal(InternalPage.Library, "downloads"),
        ["settings"] = () => OpenInternal(InternalPage.Settings),
        ["cleardata"] = () => _ = SettingsPage.ClearBrowsingDataAsync(this),
        ["about"] = () => OpenInternal(InternalPage.About),
        ["lock"] = () => { if (LockService.Enabled) LockService.Lock(); else ShowNote("Set up the app lock in Settings first"); },
    };

    /// <summary>Runs a command as its shortcut would (nothing happens while BrowsePocket is locked).</summary>
    public void RunCommand(string id)
    {
        if (LockService.Locked || !CommandActions.TryGetValue(id, out var action)) return;
        // Any other command acts on the page, so a screenshot held over it goes first.
        if (id != "screenshot") CloseScreenshot();
        action();
    }

    // ---- Keyboard shortcuts --------------------------------------------------------------------------

    private readonly List<KeyboardAccelerator> _shortcutAccelerators = [];
    private string? _shortcutSignature;

    /// <summary>The settings' shortcuts as one string, to tell whether they changed.</summary>
    private static string ShortcutSignature(Settings s) =>
        string.Join(';', (s.Shortcuts ?? []).OrderBy(p => p.Key).Select(p => p.Key + "=" + string.Join('|', p.Value)));

    /// <summary>
    /// Sets up every command's keys (again, when they changed): as window accelerators, and keyed the way a page's
    /// script reports them, for keys pressed while a page has focus.
    /// </summary>
    private void ApplyShortcuts()
    {
        var s = Engine.Settings;
        var signature = ShortcutSignature(s);
        if (signature == _shortcutSignature) return;
        var first = _shortcutSignature == null;
        _shortcutSignature = signature;
        foreach (var accelerator in _shortcutAccelerators) Root.KeyboardAccelerators.Remove(accelerator);
        _shortcutAccelerators.Clear();
        _pageShortcuts.Clear();
        var pageKeys = new HashSet<string>();

        void Add(KeyChord chord, Action action, bool forward)
        {
            if (ShortcutKeys.ToVirtualKey(chord.Key) is not { } key) return;
            var modifiers = (chord.Ctrl ? VirtualKeyModifiers.Control : 0) | (chord.Shift ? VirtualKeyModifiers.Shift : 0) | (chord.Alt ? VirtualKeyModifiers.Menu : 0);
            var accelerator = new KeyboardAccelerator { Modifiers = modifiers, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                action();
                args.Handled = true;
            };
            Root.KeyboardAccelerators.Add(accelerator);
            _shortcutAccelerators.Add(accelerator);
            if (forward && ShortcutKeys.CodeOf(key) is { } code)
            {
                var combo = (chord.Ctrl ? "C" : "") + (chord.Shift ? "S" : "") + (chord.Alt ? "A" : "") + "+" + code;
                _pageShortcuts[combo] = action;
                pageKeys.Add(combo);
            }
        }

        foreach (var command in Shortcuts.Commands)
        {
            var id = command.Id;
            foreach (var chord in Shortcuts.For(s.Shortcuts, id))
            {
                // Back, forward, reload and print on their usual keys are left to WebView2 inside a page: it does them itself.
                var native = id is "back" or "forward" or "reload" or "print" && command.Defaults.Contains(chord.ToString());
                Add(chord, () => RunCommand(id), forward: !native);
            }
        }
        for (var i = 1; i <= 9; i++)
        {
            var n = i;
            Add(Shortcuts.TabNumberKeys[n - 1], () =>
            {
                if (LockService.Locked || _tabs.Count == 0) return;
                Tabs.SelectedIndex = n == 9 ? _tabs.Count - 1 : Math.Min(n - 1, _tabs.Count - 1);
            }, forward: true);
        }

        // Every window has the same keys, so the shared list for page scripts is simply replaced.
        lock (PageShortcutKeys)
        {
            PageShortcutKeys.Clear();
            PageShortcutKeys.UnionWith(pageKeys);
        }
        ShowShortcutsInTips(s);
        if (!first) foreach (var tab in _tabs) _ = tab.RefreshShortcutKeysAsync();
    }

    /// <summary>The toolbar's tooltips name the keys as they are now.</summary>
    private void ShowShortcutsInTips(Settings s)
    {
        void Tip(FrameworkElement element, string name, string id)
        {
            var keys = Shortcuts.For(s.Shortcuts, id);
            ToolTipService.SetToolTip(element, keys.Count > 0 ? $"{name} ({keys[0]})" : name);
        }
        Tip(BackButton, "Back", "back");
        Tip(ForwardButton, "Forward", "forward");
        Tip(ReloadButton, "Reload", "reload");
        Tip(HomeButton, "Home", "home");
        Tip(ReaderButton, "Reader view", "reader");
        Tip(StarButton, "Bookmark this page", "bookmark");
    }

    /// <summary>Shows each main-menu item's keys as they are now (the items carry their command's id in Tag).</summary>
    private void ShowShortcutsInMenu(MenuFlyout menu)
    {
        foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
        {
            if (item.Tag is string id && Shortcuts.Find(id) != null) item.KeyboardAcceleratorTextOverride = Shortcuts.For(Engine.Settings.Shortcuts, id).FirstOrDefault()?.ToString() ?? "";
        }
    }

    /// <summary>
    /// Asks for new keys for a command (Settings › Keyboard shortcuts): the person presses them, sees whether another
    /// command has them, and saves, removes the keys, or goes back to the default. True when something changed.
    /// </summary>
    public async Task<bool> EditShortcutAsync(CommandInfo command)
    {
        var s = Engine.Settings;
        KeyChord? pressed = null;
        var current = Shortcuts.Text(s.Shortcuts, command.Id);
        var shown = new TextBlock { Text = "Press the keys…", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("PocketMuted"), FontSize = 13 };
        var box = new Border
        {
            Padding = new Thickness(16), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("PocketOutline"),
            Background = ThemeBrush("PocketSurface"), Child = shown, IsTabStop = true, MinHeight = 64,
        };
        AutomationProperties.SetName(box, "New shortcut: press the keys");
        var defaults = string.Join(", ", command.Defaults);
        var panel = new StackPanel { Spacing = 12, Width = 420 };
        panel.Children.Add(new TextBlock { Text = current.Length > 0 ? $"Now: {current}" : "Now: no shortcut", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        panel.Children.Add(note);
        var dialog = new ContentDialog
        {
            Title = command.Name,
            Content = panel,
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Remove shortcut",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = current.Length > 0,
        };
        var reset = false;
        if (defaults.Length > 0 && current != defaults)
        {
            var link = new HyperlinkButton { Content = $"Reset to the default ({defaults})", Padding = new Thickness(0, 4, 0, 4) };
            link.Click += (_, _) => { reset = true; dialog.Hide(); };
            panel.Children.Add(link);
        }
        void OnKey(object sender, KeyRoutedEventArgs e)
        {
            var key = e.Key;
            if (key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftControl or VirtualKey.RightControl
                or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
            // Escape and Enter keep their usual meaning in the dialog: cancel, and save what was pressed.
            if (key is VirtualKey.Escape or VirtualKey.Enter) return;
            e.Handled = true;
            var name = ShortcutKeys.NameOf(key);
            if (name == null)
            {
                shown.Text = "That key can't be used";
                note.Text = "Use letters, numbers, F1 to F12, the arrows or punctuation keys, with Ctrl, Alt or Shift.";
                pressed = null;
                dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            var chord = new KeyChord(IsDown(VirtualKey.Control), IsDown(VirtualKey.Shift), IsDown(VirtualKey.Menu), name);
            shown.Text = chord.ToString();
            if (Shortcuts.Problem(chord) is { } problem)
            {
                note.Text = problem;
                pressed = null;
                dialog.IsPrimaryButtonEnabled = false;
                return;
            }
            pressed = chord;
            dialog.IsPrimaryButtonEnabled = true;
            note.Text = Shortcuts.UsedBy(Engine.Settings.Shortcuts, chord, command.Id) is { } other
                ? $"{chord} is used for “{other.Name}”. Saving moves it here, and “{other.Name}” loses it."
                : $"{chord} isn't used for anything else.";
        }
        dialog.PreviewKeyDown += OnKey;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        var answer = await ShowDialogAsync(dialog);
        if (answer == ContentDialogResult.Primary && pressed != null)
        {
            var chord = pressed;
            Engine.UpdateSettings(x => x with { Shortcuts = Shortcuts.Set(x.Shortcuts, command.Id, [chord]) });
            return true;
        }
        if (answer == ContentDialogResult.Secondary)
        {
            Engine.UpdateSettings(x => x with { Shortcuts = Shortcuts.Set(x.Shortcuts, command.Id, []) });
            return true;
        }
        if (reset)
        {
            Engine.UpdateSettings(x => x with { Shortcuts = Shortcuts.Reset(x.Shortcuts, command.Id) });
            return true;
        }
        return false;
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---- Command palette -------------------------------------------------------------------------------

    /// <summary>One line in the palette: what it says, what it is, and what choosing it does.</summary>
    private sealed record PaletteItem(string Glyph, string Title, string Detail, string Keys, Action Run);

    private Flyout? _palette;
    private TextBox _paletteBox = null!;
    private ListView _paletteList = null!;

    /// <summary>Opens the command palette under the address bar: type to find a command, a tab, a bookmark or a page.</summary>
    private void ShowPalette()
    {
        if (_palette == null)
        {
            _paletteBox = new TextBox { PlaceholderText = "Type a command, a tab, a bookmark or an address", FontSize = 15 };
            AutomationProperties.SetName(_paletteBox, "Command palette");
            _paletteBox.TextChanged += (_, _) => FillPalette();
            _paletteBox.PreviewKeyDown += OnPaletteKey;
            _paletteList = new ListView
            {
                SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = 420, Margin = new Thickness(-8, 6, -8, 0),
            };
            AutomationProperties.SetName(_paletteList, "Results");
            _paletteList.ItemClick += (_, e) => RunPaletteItem(e.ClickedItem as ListViewItem);
            var panel = new StackPanel { Width = 600 };
            panel.Children.Add(_paletteBox);
            panel.Children.Add(_paletteList);
            _palette = new Flyout { Content = panel, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
            // A flyout is narrower than the palette by default, which would cut off the keys at the right.
            var wide = new Style(typeof(FlyoutPresenter));
            wide.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, double.PositiveInfinity));
            wide.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
            _palette.FlyoutPresenterStyle = wide;
            _palette.Opened += (_, _) => _paletteBox.Focus(FocusState.Programmatic);
        }
        _paletteBox.Text = "";
        FillPalette();
        _palette.ShowAt(Omnibox);
    }

    private void OnPaletteKey(object sender, KeyRoutedEventArgs e)
    {
        var count = _paletteList.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down when count > 0:
                _paletteList.SelectedIndex = (_paletteList.SelectedIndex + 1) % count;
                _paletteList.ScrollIntoView(_paletteList.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Up when count > 0:
                _paletteList.SelectedIndex = (_paletteList.SelectedIndex - 1 + count) % count;
                _paletteList.ScrollIntoView(_paletteList.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                RunPaletteItem(_paletteList.SelectedItem as ListViewItem);
                e.Handled = true;
                break;
        }
    }

    private void RunPaletteItem(ListViewItem? item)
    {
        if (item?.Tag is not PaletteItem chosen) return;
        _palette?.Hide();
        // After the palette has closed, so a command that opens a dialog or moves focus isn't undone by it closing.
        DispatcherQueue.TryEnqueue(() => chosen.Run());
    }

    private void FillPalette()
    {
        var query = _paletteBox.Text.Trim();
        var s = Engine.Settings;
        var scored = new List<(int Score, PaletteItem Item)>();

        foreach (var command in Shortcuts.Commands)
        {
            if (command.Id == "palette" || !CommandAvailable(command.Id)) continue;
            if (PaletteSearch.Score(query, command.Name, command.Keywords) is not { } score) continue;
            var id = command.Id;
            scored.Add((score + 5, new PaletteItem("", command.Name, command.Group, Shortcuts.Text(s.Shortcuts, id), () => RunCommand(id))));
        }
        if (query.Length > 0)
        {
            foreach (var tab in _tabs)
            {
                if (PaletteSearch.Score(query, tab.Title + " " + Urls.DisplayHost(tab.Url)) is not { } score) continue;
                var target = tab;
                scored.Add((score, new PaletteItem("", tab.Title, "Open tab · " + (Urls.IsWeb(tab.Url) ? Urls.Short(tab.Url) : "this window"), "",
                    () => { if (_tabs.Contains(target)) { EnsureGroupExpanded(target); Tabs.SelectedItem = target.Item; } })));
            }
            foreach (var bookmark in Engine.Data.Bookmarks.Search(query, 6).Where(b => b.Url != null))
            {
                var url = bookmark.Url!;
                scored.Add(((PaletteSearch.Score(query, bookmark.Title + " " + url) ?? 10) - 10,
                    new PaletteItem("", bookmark.Title.Length > 0 ? bookmark.Title : Urls.DisplayHost(url), "Bookmark · " + Urls.Short(url), "", () => OpenUrl(url))));
            }
            if (!IsPrivate)
            {
                foreach (var visit in Engine.Data.History.Recent(6, query))
                {
                    var url = visit.Url;
                    scored.Add(((PaletteSearch.Score(query, visit.Title + " " + url) ?? 5) - 20,
                        new PaletteItem("", visit.Title.Length > 0 ? visit.Title : Urls.DisplayHost(url), "History · " + Urls.Short(url), "", () => OpenUrl(url))));
                }
            }
        }

        var items = scored.OrderByDescending(x => x.Score).Select(x => x.Item).DistinctBy(i => i.Title + "|" + i.Detail).Take(query.Length == 0 ? 60 : 12).ToList();
        if (query.Length > 0)
        {
            // Always offer to open what was typed: an address goes there, anything else is searched for.
            var text = query;
            var looksLikeAddress = Uri.TryCreate(text, UriKind.Absolute, out _) || (text.Contains('.') && !text.Contains(' '));
            items.Add(new PaletteItem(looksLikeAddress ? "" : "", looksLikeAddress ? $"Go to {text}" : $"Search for “{text}”",
                looksLikeAddress ? "Open in this tab" : Engine.CurrentEngine.Name, "", () => Go(text)));
        }

        _paletteList.Items.Clear();
        foreach (var item in items) _paletteList.Items.Add(PaletteRow(item));
        if (_paletteList.Items.Count > 0) _paletteList.SelectedIndex = 0;
    }

    /// <summary>Commands that make no sense here right now are left out of the palette (their keys still do nothing harmful).</summary>
    private bool CommandAvailable(string id) => id switch
    {
        "lock" => LockService.Enabled,
        "sessions" => !IsPrivate,
        "duplicatetab" or "copylink" or "share" or "qr" or "edge" or "pdf" or "readinglist" or "print" or "bookmark" or "reader" or "readaloud" or "find" or "findnext" or "findprev"
            => _current != null && Urls.IsWeb(_current.Url),
        "mutetab" => _current?.Core != null,
        _ => true,
    };

    private ListViewItem PaletteRow(PaletteItem item)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new FontIcon { Glyph = item.Glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeBrush("PocketPrimary") });
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = item.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock { Text = item.Detail, FontSize = 12, Foreground = ThemeBrush("PocketMuted"), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (item.Keys.Length > 0)
        {
            var keys = new Border
            {
                Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeBrush("PocketContainer"),
                Child = new TextBlock { Text = item.Keys, FontSize = 12, Foreground = ThemeBrush("PocketOnContainer") },
            };
            Grid.SetColumn(keys, 2);
            grid.Children.Add(keys);
        }
        var row = new ListViewItem { Content = grid, Tag = item, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(row, item.Keys.Length > 0 ? $"{item.Title}, {item.Detail}, {item.Keys}" : $"{item.Title}, {item.Detail}");
        return row;
    }
}

/// <summary>Key names (as <see cref="KeyChord"/> writes them) to Windows keys and to the codes a page's script reports.</summary>
internal static class ShortcutKeys
{
    private static readonly Dictionary<string, VirtualKey> Named = new()
    {
        ["Left"] = VirtualKey.Left, ["Right"] = VirtualKey.Right, ["Up"] = VirtualKey.Up, ["Down"] = VirtualKey.Down,
        ["Home"] = VirtualKey.Home, ["End"] = VirtualKey.End, ["PageUp"] = VirtualKey.PageUp, ["PageDown"] = VirtualKey.PageDown,
        ["Insert"] = VirtualKey.Insert, ["Delete"] = VirtualKey.Delete, ["Tab"] = VirtualKey.Tab, ["Space"] = VirtualKey.Space,
        [","] = (VirtualKey)188, ["."] = (VirtualKey)190, ["/"] = (VirtualKey)191, [";"] = (VirtualKey)186, ["'"] = (VirtualKey)222,
        ["["] = (VirtualKey)219, ["]"] = (VirtualKey)221, ["\\"] = (VirtualKey)220, ["`"] = (VirtualKey)192, ["="] = (VirtualKey)187, ["-"] = (VirtualKey)189,
        ["Num+"] = VirtualKey.Add, ["Num-"] = VirtualKey.Subtract, ["Num0"] = VirtualKey.NumberPad0,
    };

    public static VirtualKey? ToVirtualKey(string name)
    {
        if (Named.TryGetValue(name, out var key)) return key;
        if (name.Length == 1 && name[0] is >= 'A' and <= 'Z') return VirtualKey.A + (name[0] - 'A');
        if (name.Length == 1 && name[0] is >= '0' and <= '9') return VirtualKey.Number0 + (name[0] - '0');
        if (name.Length >= 2 && name[0] == 'F' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12) return VirtualKey.F1 + (f - 1);
        return null;
    }

    public static string? NameOf(VirtualKey key)
    {
        if (key is >= VirtualKey.A and <= VirtualKey.Z) return ((char)('A' + (key - VirtualKey.A))).ToString();
        if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9) return ((char)('0' + (key - VirtualKey.Number0))).ToString();
        if (key is >= VirtualKey.F1 and <= VirtualKey.F12) return "F" + (key - VirtualKey.F1 + 1);
        foreach (var (name, value) in Named) if (value == key) return name;
        return null;
    }

    /// <summary>The KeyboardEvent.code a page reports for the key.</summary>
    public static string? CodeOf(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => "Key" + (char)('A' + (key - VirtualKey.A)),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => "Digit" + (key - VirtualKey.Number0),
        >= VirtualKey.F1 and <= VirtualKey.F12 => "F" + (key - VirtualKey.F1 + 1),
        VirtualKey.Left => "ArrowLeft", VirtualKey.Right => "ArrowRight", VirtualKey.Up => "ArrowUp", VirtualKey.Down => "ArrowDown",
        VirtualKey.Home => "Home", VirtualKey.End => "End", VirtualKey.PageUp => "PageUp", VirtualKey.PageDown => "PageDown",
        VirtualKey.Insert => "Insert", VirtualKey.Delete => "Delete", VirtualKey.Tab => "Tab", VirtualKey.Space => "Space",
        (VirtualKey)188 => "Comma", (VirtualKey)190 => "Period", (VirtualKey)191 => "Slash", (VirtualKey)186 => "Semicolon", (VirtualKey)222 => "Quote",
        (VirtualKey)219 => "BracketLeft", (VirtualKey)221 => "BracketRight", (VirtualKey)220 => "Backslash", (VirtualKey)192 => "Backquote",
        (VirtualKey)187 => "Equal", (VirtualKey)189 => "Minus",
        VirtualKey.Add => "NumpadAdd", VirtualKey.Subtract => "NumpadSubtract", VirtualKey.NumberPad0 => "Numpad0",
        _ => null,
    };
}
