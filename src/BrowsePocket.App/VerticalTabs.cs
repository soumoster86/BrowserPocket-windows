using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BrowsePocket.App;

/// <summary>
/// Tabs on the side (Settings › Appearance, Ctrl+Shift+,): the window's tabs in a column down the left, wide with their
/// titles or narrow with only their icons. The tab strip stays the record of the tabs, hidden; the column mirrors it, so
/// selecting, closing, reordering, groups and the tab menu work the same in both.
/// </summary>
public sealed partial class BrowserWindow
{
    private const double SideWideWidth = 248;
    private const double SideNarrowWidth = 56;

    private ListView? _sideList;
    private Button _sideNarrowButton = null!;
    private Button _sideNewTab = null!;
    private TextBlock _sideNewTabText = null!;
    private StackPanel _sidePrivate = null!;
    private bool _sideSyncing;
    private bool _waitingForStrip;
    private bool? _verticalShown;
    private bool? _narrowShown;
    private readonly HashSet<BrowserTab> _sideWatched = [];

    private bool SideTabsShown => _verticalShown == true;

    /// <summary>Shows the tabs along the top or down the side, as the settings say.</summary>
    private void ApplyTabLayout()
    {
        var s = Engine.Settings;
        if (s.VerticalTabs == _verticalShown && s.VerticalTabsNarrow == _narrowShown) return;
        _verticalShown = s.VerticalTabs;
        _narrowShown = s.VerticalTabsNarrow;
        var vertical = s.VerticalTabs;
        // The strip keeps the record of the tabs and the selection, and only does that once it has loaded: a window that
        // starts with tabs on the side lets it load unseen first, then hides it.
        if (vertical && !Tabs.IsLoaded)
        {
            Tabs.Opacity = 0;
            if (!_waitingForStrip)
            {
                _waitingForStrip = true;
                Tabs.Loaded += (_, _) =>
                {
                    if (!_waitingForStrip) return;
                    _waitingForStrip = false;
                    Tabs.Opacity = 1;
                    if (Engine.Settings.VerticalTabs) Tabs.Visibility = Visibility.Collapsed;
                };
            }
        }
        else Tabs.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        TitleStrip.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        SideTabs.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        SideTabsColumn.Width = new GridLength(!vertical ? 0 : s.VerticalTabsNarrow ? SideNarrowWidth : SideWideWidth);
        SetTitleBar(vertical ? TitleStrip : DragRegion);
        if (!vertical) return;
        TitleStripText.Text = IsPrivate ? "BrowsePocket — Private" : "BrowsePocket";
        TitleStripIcon.Glyph = IsPrivate ? "" : "";
        BuildSidePane();
        var narrow = s.VerticalTabsNarrow;
        ((FontIcon)_sideNarrowButton.Content).Glyph = narrow ? "" : "";
        var toggle = narrow ? "Show tab titles" : "Show only tab icons";
        ToolTipService.SetToolTip(_sideNarrowButton, toggle);
        AutomationProperties.SetName(_sideNarrowButton, toggle);
        _sideNewTabText.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        _sideNewTab.HorizontalContentAlignment = narrow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _sidePrivate.Visibility = IsPrivate && !narrow ? Visibility.Visible : Visibility.Collapsed;
        RefreshSideTabs();
    }

    private void BuildSidePane()
    {
        if (_sideList != null) return;
        var grid = new Grid { RowSpacing = 4, Padding = new Thickness(6, 6, 6, 6) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        _sidePrivate = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _sidePrivate.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        _sidePrivate.Children.Add(new TextBlock { Text = "Private", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        header.Children.Add(_sidePrivate);
        _sideNarrowButton = new Button { Style = NavStyle, Content = new FontIcon { Glyph = "", FontSize = 12 }, HorizontalAlignment = HorizontalAlignment.Right };
        _sideNarrowButton.Click += (_, _) => Engine.UpdateSettings(s => s with { VerticalTabsNarrow = !s.VerticalTabsNarrow });
        header.Children.Add(_sideNarrowButton);
        grid.Children.Add(header);

        _sideList = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single, CanReorderItems = true, CanDragItems = true, AllowDrop = true,
            Padding = new Thickness(0), Margin = new Thickness(-4, 0, -4, 0),
        };
        AutomationProperties.SetName(_sideList, "Tabs");
        _sideList.SelectionChanged += OnSideSelectionChanged;
        _sideList.DragItemsCompleted += OnSideReordered;
        Grid.SetRow(_sideList, 1);
        grid.Children.Add(_sideList);

        var plus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        plus.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        _sideNewTabText = new TextBlock { Text = "New tab" };
        plus.Children.Add(_sideNewTabText);
        _sideNewTab = new Button
        {
            Content = plus, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(_sideNewTab, "New tab");
        AutomationProperties.SetName(_sideNewTab, "New tab");
        _sideNewTab.Click += (_, _) => NewTab();
        Grid.SetRow(_sideNewTab, 2);
        grid.Children.Add(_sideNewTab);
        SideTabs.Children.Add(grid);
    }

    /// <summary>Draws the column again from the tab strip: one row per tab, in the same order, the selected one selected.</summary>
    private void RefreshSideTabs()
    {
        if (!SideTabsShown || _sideList == null) return;
        _sideSyncing = true;
        try
        {
            _sideList.Items.Clear();
            foreach (var tab in _tabs)
            {
                WatchForSide(tab);
                _sideList.Items.Add(SideRow(tab));
            }
            SyncSideSelection();
        }
        finally
        {
            _sideSyncing = false;
        }
    }

    /// <summary>Redraws one tab's row (its title, icon or sound changed).</summary>
    private void UpdateSideRow(BrowserTab tab)
    {
        if (!SideTabsShown || _sideList == null) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0 || index >= _sideList.Items.Count || _sideList.Items[index] is not ListViewItem row || row.Tag != tab)
        {
            RefreshSideTabs();
            return;
        }
        FillSideRow(row, tab);
    }

    private void SyncSideSelection()
    {
        if (!SideTabsShown || _sideList == null || _current == null) return;
        var wasSyncing = _sideSyncing;
        _sideSyncing = true;
        try
        {
            var row = _sideList.Items.OfType<ListViewItem>().FirstOrDefault(r => r.Tag == _current);
            _sideList.SelectedItem = row;
            if (row != null) _sideList.ScrollIntoView(row);
        }
        finally
        {
            _sideSyncing = wasSyncing;
        }
    }

    /// <summary>A tab's title, icon and sound show in its tab strip item; the row follows them.</summary>
    private void WatchForSide(BrowserTab tab)
    {
        if (!_sideWatched.Add(tab)) return;
        void Changed(DependencyObject _, DependencyProperty __)
        {
            if (_tabs.Contains(tab)) UpdateSideRow(tab);
        }
        tab.Item.RegisterPropertyChangedCallback(TabViewItem.HeaderProperty, Changed);
        tab.Item.RegisterPropertyChangedCallback(TabViewItem.IconSourceProperty, Changed);
        tab.Item.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, Changed);
    }

    private ListViewItem SideRow(BrowserTab tab)
    {
        var row = new ListViewItem
        {
            Tag = tab, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 40, MinWidth = 0, Padding = new Thickness(8, 0, 4, 0),
            ContextFlyout = tab.Item.ContextFlyout, Margin = new Thickness(0, 1, 0, 1),
        };
        row.PointerPressed += (_, e) =>
        {
            // The middle button closes a tab, as on the strip.
            if (e.GetCurrentPoint(row).Properties.IsMiddleButtonPressed)
            {
                e.Handled = true;
                CloseTab(tab);
            }
        };
        FillSideRow(row, tab);
        return row;
    }

    private void FillSideRow(ListViewItem row, BrowserTab tab)
    {
        var narrow = Engine.Settings.VerticalTabsNarrow;
        var group = GroupOf(tab);
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // The group's colour as a bar along the row's edge.
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(-4, 8, 0, 8) };
        if (group != null)
        {
            var rgb = TabGroupColours.Colour(group.Colour);
            bar.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B));
        }
        grid.Children.Add(bar);

        var icon = new IconSourceElement { IconSource = tab.Item.IconSource, Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        if (!narrow)
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var first = group != null && _tabs.FirstOrDefault(t => t.GroupId == group.Id) == tab;
            if (first)
            {
                var rgb = TabGroupColours.Colour(group!.Colour);
                var count = _tabs.Count(t => t.GroupId == group.Id);
                var chip = new Border
                {
                    Padding = new Thickness(6, 1, 6, 1), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B)),
                    Child = new TextBlock { Text = group.Collapsed ? $"{group.Name} · {count}" : group.Name, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
                };
                ToolTipService.SetToolTip(chip, group.Collapsed ? "Expand group" : "Collapse group");
                var id = group.Id;
                chip.Tapped += (_, e) => { e.Handled = true; ToggleGroupCollapsed(id); };
                words.Children.Add(chip);
            }
            if (tab.Pinned) words.Children.Add(new FontIcon { Glyph = "", FontSize = 11, Opacity = 0.7 });
            words.Children.Add(new TextBlock { Text = tab.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(words, 2);
            grid.Children.Add(words);

            var close = new Button { Style = NavStyle, Content = new FontIcon { Glyph = "", FontSize = 10 }, MinWidth = 28, MinHeight = 28, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(close, "Close tab");
            AutomationProperties.SetName(close, $"Close {tab.Title}");
            close.Click += (_, _) => CloseTab(tab);
            Grid.SetColumn(close, 3);
            grid.Children.Add(close);
        }
        if (narrow)
        {
            // Only the icon, in the middle of the narrow column (the group bar stays along the edge).
            grid.Children.Remove(icon);
            grid.ColumnDefinitions.Clear();
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            bar.Margin = new Thickness(-2, 8, 0, 8);
            grid.Children.Add(icon);
        }
        row.Padding = narrow ? new Thickness(0) : new Thickness(8, 0, 4, 0);
        row.Content = grid;
        row.Visibility = tab.Item.Visibility;
        row.Background = group != null && !narrow ? tab.Item.Background : null;
        ToolTipService.SetToolTip(row, ToolTipService.GetToolTip(tab.Item) ?? tab.Title);
        AutomationProperties.SetName(row, AutomationProperties.GetName(tab.Item) is { Length: > 0 } name ? name : tab.Title);
    }

    private void OnSideSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_sideSyncing || _sideList?.SelectedItem is not ListViewItem { Tag: BrowserTab tab } || tab == _current) return;
        EnsureGroupExpanded(tab);
        Tabs.SelectedItem = tab.Item;
    }

    /// <summary>A row was dragged to a new place: the tab moves there in the strip too.</summary>
    private void OnSideReordered(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (_sideList == null || args.Items.FirstOrDefault() is not ListViewItem { Tag: BrowserTab tab }) return;
        var order = _sideList.Items.OfType<ListViewItem>().Select(r => r.Tag as BrowserTab).ToList();
        var to = order.IndexOf(tab);
        if (to >= 0) MoveTabInStrip(tab, to);
        RefreshGroupLook();
        SaveSession();
        RefreshSideTabs();
    }
}
