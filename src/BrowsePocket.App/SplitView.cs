using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BrowsePocket.App;

/// <summary>A grid that exposes the horizontal resize cursor for the split-view divider.</summary>
public sealed partial class SplitterGrip : Grid
{
    public SplitterGrip()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}

/// <summary>
/// Split view: two tabs side by side in one window. Each side is an ordinary tab (it keeps its own history,
/// zoom and place in the tab strip); the window shows both pages, and the side you last clicked into is the
/// one the address bar, find and shortcuts act on. Choosing a tab that isn't in the pair, or closing one of
/// the two, ends the split.
/// </summary>
public sealed partial class BrowserWindow
{
    private const int LeftColumn = 0;
    private const int RightColumn = 2;

    private BrowserTab? _splitLeft;
    private BrowserTab? _splitRight;
    private double _splitRatio = 0.5;
    private bool _draggingDivider;

    public bool IsSplit => _splitLeft != null && _splitRight != null;

    private bool InSplit(BrowserTab? tab) => tab != null && IsSplit && (tab == _splitLeft || tab == _splitRight);

    private BrowserTab? SplitPartner(BrowserTab tab) => tab == _splitLeft ? _splitRight : tab == _splitRight ? _splitLeft : null;

    private void OnToggleSplit(object sender, RoutedEventArgs e) => ToggleSplit();

    private void ToggleSplit()
    {
        if (IsSplit) ExitSplit();
        else OpenInSplit(null);
    }

    /// <summary>
    /// Opens an address beside the current page. Without a split yet, a new tab takes the right side (an empty
    /// one when <paramref name="url"/> is null); in a split, the side you are not using loads it.
    /// </summary>
    public void OpenInSplit(string? url)
    {
        if (_current == null) return;
        if (IsSplit)
        {
            if (url != null && SplitPartner(_current) is { } other)
            {
                other.Navigate(url, ContentHostGrid, false);
                ApplySplitLayout();
            }
            return;
        }
        var left = _current;
        var right = OpenTab(url, select: false, opener: left, at: _tabs.IndexOf(left) + 1);
        StartSplit(left, right, activateRight: true);
        if (url != null) _ = right.EnsureViewAsync(ContentHostGrid);
    }

    /// <summary>"Open in split view" from a tab's menu: that tab joins the current one.</summary>
    private void SplitWith(BrowserTab other)
    {
        if (_current == null || other == _current || IsSplit) return;
        StartSplit(_current, other, activateRight: true);
    }

    private void StartSplit(BrowserTab left, BrowserTab right, bool activateRight)
    {
        _splitLeft = left;
        _splitRight = right;
        left.SetPane(LeftColumn);
        right.SetPane(RightColumn);
        ApplySplitLayout();
        if (activateRight) Tabs.SelectedItem = right.Item;
        else _ = ShowSplitPartnerAsync(left);
    }

    private void ExitSplit()
    {
        var (left, right) = (_splitLeft, _splitRight);
        _splitLeft = _splitRight = null;
        left?.SetPane(0);
        right?.SetPane(0);
        foreach (var tab in new[] { left, right })
        {
            if (tab != null && tab != _current) tab.Show(false);
        }
        ApplySplitLayout();
        UpdateToolbar();
        // A page that was hidden for the split should come back at full size.
        _current?.Show(true);
    }

    /// <summary>Makes sure the other side's page is created and showing next to the active one.</summary>
    private async Task ShowSplitPartnerAsync(BrowserTab active)
    {
        if (!IsSplit || SplitPartner(active) is not { } partner) return;
        if (partner.Page == InternalPage.None && !partner.IsBlank && partner.Url.Length > 0)
        {
            await partner.EnsureViewAsync(ContentHostGrid);
            if (IsSplit && InSplit(partner)) partner.Show(true);
        }
        ApplySplitLayout();
    }

    /// <summary>Sets the columns, moves the active tab's overlays (new-tab page, settings, errors…) to its side, and marks that side.</summary>
    private void ApplySplitLayout()
    {
        var on = IsSplit;
        PaneCol0.Width = new GridLength(on ? _splitRatio : 1, GridUnitType.Star);
        PaneDivCol.Width = new GridLength(on ? 8 : 0);
        PaneCol2.Width = new GridLength(on ? 1 - _splitRatio : 0, GridUnitType.Star);
        SplitDivider.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SplitMenuItem.Text = on ? "Close split view" : "Split view";

        var activeColumn = on && _current == _splitRight ? RightColumn : LeftColumn;
        foreach (var overlay in new FrameworkElement[] { NewTabPage, Library, SettingsView, AboutView, ReaderPanel, ErrorPanel })
            Grid.SetColumn(overlay, on ? activeColumn : 0);
        PaneRing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(PaneRing, activeColumn);

        // A side that isn't showing a web page (a new tab, Settings…) and isn't the active one says what it holds.
        void Note(Border note, TextBlock title, BrowserTab? tab)
        {
            var hidden = on && tab != null && tab != _current && (tab.Page != InternalPage.None || tab.IsBlank);
            note.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            if (hidden) title.Text = tab!.IsBlank ? "New tab" : tab.Title;
        }
        Note(LeftPaneNote, LeftPaneTitle, _splitLeft);
        Note(RightPaneNote, RightPaneTitle, _splitRight);
    }

    /// <summary>A click inside a side's page: that side becomes the active one.</summary>
    public void OnPageActivity(BrowserTab tab)
    {
        if (InSplit(tab) && tab != _current) Tabs.SelectedItem = tab.Item;
    }

    private void OnPaneNoteTapped(object sender, TappedRoutedEventArgs e)
    {
        var tab = (sender as FrameworkElement)?.Tag as string == "L" ? _splitLeft : _splitRight;
        if (tab != null) Tabs.SelectedItem = tab.Item;
    }

    // ---- The divider ------------------------------------------------------------------------------

    private void OnDividerPressed(object sender, PointerRoutedEventArgs e)
    {
        _draggingDivider = true;
        SplitDivider.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnDividerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingDivider || ContentHostGrid.ActualWidth <= 16) return;
        var x = e.GetCurrentPoint(ContentHostGrid).Position.X;
        _splitRatio = Math.Clamp((x - 4) / (ContentHostGrid.ActualWidth - 8), 0.2, 0.8);
        ApplySplitLayout();
    }

    private void OnDividerReleased(object sender, PointerRoutedEventArgs e)
    {
        _draggingDivider = false;
        SplitDivider.ReleasePointerCaptures();
    }

    private void OnDividerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _splitRatio = 0.5;
        ApplySplitLayout();
    }
}
