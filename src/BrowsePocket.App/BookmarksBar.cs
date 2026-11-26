using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BrowsePocket.App;

/// <summary>The bookmarks bar (W-06, FR-09): the top-level "Bookmarks bar" folder under the toolbar.</summary>
public sealed partial class BrowserWindow
{
    private string? _barSignature;
    private long _barBookmarkVersion = -1;
    private readonly List<(Bookmark Item, Button Button)> _barButtons = [];

    /// <summary>Shows or hides the bar for the setting and the selected tab, and rebuilds it when the folder changed.</summary>
    public void RefreshBookmarksBar()
    {
        var mode = Engine.Settings.BookmarksBar;
        var show = !IsPrivate && (mode == "ALWAYS" || (mode == "NEWTAB" && _current?.IsBlank == true));
        BarHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var version = Engine.Data.Bookmarks.Version;
        if (_barSignature != null && _barBookmarkVersion == version) return;
        var folder = Engine.Data.Bookmarks.RootId(BookmarkStore.Bar);
        var items = folder == null ? [] : Engine.Data.Bookmarks.Children(folder);
        var signature = string.Join('|', items.Select(i => $"{i.Id}:{i.IsFolder}:{i.Title}:{i.Url}"));
        _barBookmarkVersion = version;
        if (signature == _barSignature) return;
        _barSignature = signature;
        BarItems.Children.Clear();
        _barButtons.Clear();
        foreach (var item in items)
        {
            var button = BarButton(item);
            _barButtons.Add((item, button));
            BarItems.Children.Add(button);
        }
        BarEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LayoutBar();
    }

    private void OnBarSizeChanged(object sender, SizeChangedEventArgs e) => LayoutBar();

    /// <summary>Hides the buttons that don't fit and lists them under the » button.</summary>
    private void LayoutBar()
    {
        if (BarHost.Visibility != Visibility.Visible) return;
        var available = BarHost.ActualWidth - BarHost.Padding.Left - BarHost.Padding.Right;
        if (available <= 0) return;
        foreach (var (_, button) in _barButtons)
        {
            button.Visibility = Visibility.Visible;
            button.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        var total = _barButtons.Sum(b => b.Button.DesiredSize.Width + BarItems.Spacing);
        var limit = total <= available ? available : available - 40; // room for the » button
        var used = 0.0;
        var overflow = new List<Bookmark>();
        foreach (var (item, button) in _barButtons)
        {
            var width = button.DesiredSize.Width + BarItems.Spacing;
            if (overflow.Count == 0 && used + width <= limit)
            {
                used += width;
                continue;
            }
            button.Visibility = Visibility.Collapsed;
            overflow.Add(item);
        }
        BarOverflow.Visibility = overflow.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BarOverflowMenu.Items.Clear();
        foreach (var item in overflow) BarOverflowMenu.Items.Add(MenuFor(item, 0));
    }

    private Button BarButton(Bookmark item)
    {
        var text = new TextBlock { Text = item.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new FontIcon { Glyph = item.IsFolder ? "" : "", FontSize = 13, Foreground = ThemeBrush("PocketPrimary") });
        content.Children.Add(text);
        var button = new Button { Content = content, Style = (Style)Application.Current.Resources["NavButton"], MinHeight = 30, MinWidth = 0, Padding = new Thickness(8, 2, 8, 2) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, item.IsFolder ? item.Title + ", folder" : item.Title);
        ToolTipService.SetToolTip(button, item.IsFolder ? item.Title : item.Title + "\n" + Urls.Short(item.Url ?? ""));
        if (item.IsFolder)
        {
            var flyout = new MenuFlyout();
            flyout.Opening += (_, _) => FillFolderMenu(flyout.Items, item.Id, 0);
            button.Flyout = flyout;
        }
        else
        {
            button.Click += (_, _) => OpenBookmark(item, newTab: IsCtrlDown());
            // Middle-click opens in a new tab; a Button reports only the left button as a click.
            button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
            {
                if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonReleased)
                {
                    OpenBookmark(item, newTab: true);
                    e.Handled = true;
                }
            }), true);
        }
        button.ContextFlyout = ItemMenu(item);
        return button;
    }

    private void OpenBookmark(Bookmark item, bool newTab)
    {
        if (item.Url != null) OpenUrl(item.Url, newTab);
    }

    private void FillFolderMenu(IList<MenuFlyoutItemBase> items, long folderId, int depth)
    {
        items.Clear();
        var children = Engine.Data.Bookmarks.Children(folderId);
        if (children.Count == 0) items.Add(new MenuFlyoutItem { Text = "(empty)", IsEnabled = false });
        foreach (var child in children.Take(100)) items.Add(MenuFor(child, depth + 1));
    }

    /// <summary>A menu entry for a bookmark: a link opens, a folder opens a sub-menu (four levels deep at most).</summary>
    private MenuFlyoutItemBase MenuFor(Bookmark item, int depth)
    {
        if (item.IsFolder)
        {
            var sub = new MenuFlyoutSubItem { Text = item.Title };
            if (depth < 4) FillFolderMenu(sub.Items, item.Id, depth);
            return sub;
        }
        var entry = new MenuFlyoutItem { Text = item.Title.Length > 60 ? item.Title[..60] + "…" : item.Title };
        entry.Click += (_, _) => OpenBookmark(item, newTab: IsCtrlDown());
        return entry;
    }

    private MenuFlyout ItemMenu(Bookmark item)
    {
        var menu = new MenuFlyout();
        MenuFlyoutItem Entry(string text, Action action)
        {
            var entry = new MenuFlyoutItem { Text = text };
            entry.Click += (_, _) => action();
            return entry;
        }
        if (!item.IsFolder && item.Url != null)
        {
            menu.Items.Add(Entry("Open", () => OpenBookmark(item, false)));
            menu.Items.Add(Entry("Open in new tab", () => OpenBookmark(item, true)));
            menu.Items.Add(Entry("Open in private window", () => App.Current!.OpenWindow(true, [item.Url])));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(Entry(item.IsFolder ? "Rename…" : "Edit…", () => _ = EditBookmarkAsync(item)));
        menu.Items.Add(Entry("Delete", () =>
        {
            Engine.Data.Bookmarks.Delete(item.Id);
            RefreshBookmarksBar();
        }));
        return menu;
    }

    private async Task EditBookmarkAsync(Bookmark item)
    {
        var name = new TextBox { Header = "Name", Text = item.Title };
        var address = new TextBox { Header = "Address", Text = item.Url ?? "", Visibility = item.IsFolder ? Visibility.Collapsed : Visibility.Visible };
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(name);
        panel.Children.Add(address);
        var dialog = new ContentDialog { Title = item.IsFolder ? "Rename folder" : "Edit bookmark", Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(name.Text)) return;
        Engine.Data.Bookmarks.Rename(item.Id, name.Text.Trim(), item.IsFolder ? null : UrlInput.ToAddress(address.Text.Trim()) ?? item.Url);
        RefreshBookmarksBar();
    }

    /// <summary>Ctrl+Shift+B: show the bar everywhere, or hide it.</summary>
    private void ToggleBookmarksBar()
    {
        if (IsPrivate) return;
        var next = Engine.Settings.BookmarksBar == "ALWAYS" ? "NEVER" : "ALWAYS";
        Engine.UpdateSettings(s => s with { BookmarksBar = next });
        ShowNote(next == "ALWAYS" ? "Bookmarks bar shown" : "Bookmarks bar hidden");
    }
}
