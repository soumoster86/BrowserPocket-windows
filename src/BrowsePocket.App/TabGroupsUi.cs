using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace BrowsePocket.App;

/// <summary>
/// Tab groups (FR-07). TabView has no groups, so a group is a name and a colour that tabs share: each member tab is
/// tinted with the colour, the first one in the strip carries the name as a small chip, and members are kept side by side.
/// Groups belong to one window and are saved with the session (not for private windows, which are never saved).
/// </summary>
public sealed partial class BrowserWindow
{
    private readonly Dictionary<string, TabGroup> _groups = [];

    /// <summary>True while tabs are being moved in the strip: the selection events that causes are not the person choosing a tab.</summary>
    private bool _regrouping;

    public TabGroup? GroupOf(BrowserTab tab) => tab.GroupId is { } id && _groups.TryGetValue(id, out var group) ? group : null;

    private List<string?> GroupIdsInStripOrder() => _tabs.Select(t => GroupOf(t)?.Id).ToList();

    /// <summary>Paints every tab for its group (or none), shows collapsed counts, and hides non-first tabs of collapsed groups.</summary>
    private void RefreshGroupLook()
    {
        // A group with no tabs left is gone.
        foreach (var id in _groups.Keys.Where(id => _tabs.All(t => t.GroupId != id)).ToList()) _groups.Remove(id);
        var groupIds = GroupIdsInStripOrder();
        var first = TabGroupLayout.FirstOfGroup(groupIds);
        var counts = new Dictionary<string, int>();
        foreach (var id in groupIds)
        {
            if (id != null) counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        for (var i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            var group = GroupOf(tab);
            var count = group != null ? counts.GetValueOrDefault(group.Id) : 0;
            tab.ApplyGroupLook(group, first[i], count);
            var hide = group is { Collapsed: true } && !first[i] && tab != _current;
            tab.Item.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        }
        RefreshSideTabs();
    }

    private void OnGroupChipTapped(string groupId) => ToggleGroupCollapsed(groupId);

    private void ToggleGroupCollapsed(string groupId)
    {
        if (!_groups.TryGetValue(groupId, out var group)) return;
        var collapsing = !group.Collapsed;
        _groups[groupId] = group with { Collapsed = collapsing };
        // If the active tab is inside the group being collapsed, move focus to its first tab so all others tuck cleanly away.
        if (collapsing && _current?.GroupId == groupId)
        {
            var firstTab = _tabs.FirstOrDefault(t => t.GroupId == groupId);
            if (firstTab != null && firstTab != _current) Tabs.SelectedItem = firstTab.Item;
        }
        RefreshGroupLook();
        SaveSession();
    }

    private void EnsureGroupExpanded(BrowserTab tab)
    {
        if (GroupOf(tab) is { Collapsed: true } group)
        {
            _groups[group.Id] = group with { Collapsed = false };
            RefreshGroupLook();
            SaveSession();
        }
    }

    /// <summary>Puts a tab at <paramref name="newIndex"/> in the strip (counted with the tab taken out), keeping it selected if it was.</summary>
    private void MoveTabInStrip(BrowserTab tab, int newIndex)
    {
        var oldIndex = _tabs.IndexOf(tab);
        if (oldIndex < 0 || newIndex == oldIndex) return;
        var wasCurrent = _current == tab;
        _regrouping = true;
        try
        {
            _tabs.RemoveAt(oldIndex);
            _tabs.Insert(newIndex, tab);
            Tabs.TabItems.RemoveAt(oldIndex);
            Tabs.TabItems.Insert(newIndex, tab.Item);
            if (_current != null) Tabs.SelectedItem = _current.Item;
        }
        finally
        {
            _regrouping = false;
        }
        if (wasCurrent) UpdateToolbar();
    }

    private void AddToGroup(BrowserTab tab, string groupId)
    {
        if (!_groups.ContainsKey(groupId) || tab.GroupId == groupId) return;
        tab.GroupId = groupId;
        MoveTabInStrip(tab, TabGroupLayout.InsertIndex(GroupIdsInStripOrder(), _tabs.IndexOf(tab), groupId));
        RefreshGroupLook();
        SaveSession();
    }

    private void RemoveFromGroup(BrowserTab tab)
    {
        if (tab.GroupId == null) return;
        tab.GroupId = null;
        RefreshGroupLook();
        SaveSession();
    }

    private TabGroup NewGroup(string name, string colour)
    {
        var group = new TabGroup(Guid.NewGuid().ToString("N")[..8], TabGroupLayout.CleanName(name), TabGroupColours.Normalize(colour));
        _groups[group.Id] = group;
        return group;
    }

    // ---- Dialogs ---------------------------------------------------------------------------------

    /// <summary>A name box and the colours; null when cancelled. <paramref name="existing"/> is the group being edited.</summary>
    private async Task<(string Name, string Colour)?> AskGroupAsync(TabGroup? existing)
    {
        var name = new TextBox { Header = "Name", Text = existing?.Name ?? "", PlaceholderText = "Work, Shopping, Trip…", MaxLength = TabGroupLayout.MaxNameLength };
        var chosen = existing?.Colour ?? TabGroupColours.Next(_groups.Values.Select(g => g.Colour));
        var colours = new RadioButtons { Header = "Colour", MaxColumns = 4 };
        var index = 0;
        foreach (var colour in TabGroupColours.Presets)
        {
            var rgb = TabGroupColours.Colour(colour.Key);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B)) });
            row.Children.Add(new TextBlock { Text = colour.Name });
            var option = new RadioButton { Content = row };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(option, colour.Name);
            colours.Items.Add(option);
            if (colour.Key == chosen) colours.SelectedIndex = index;
            index++;
        }
        if (colours.SelectedIndex < 0) colours.SelectedIndex = 0;
        var dialog = new ContentDialog
        {
            Title = existing == null ? "New tab group" : "Edit tab group",
            Content = new StackPanel { Spacing = 14, Width = 420, Children = { name, colours } },
            PrimaryButtonText = existing == null ? "Create group" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        return (TabGroupLayout.CleanName(name.Text), TabGroupColours.Presets[Math.Max(0, colours.SelectedIndex)].Key);
    }

    private async Task AddToNewGroupAsync(BrowserTab tab)
    {
        if (await AskGroupAsync(null) is not { } answer) return;
        var group = NewGroup(answer.Name, answer.Colour);
        AddToGroup(tab, group.Id);
    }

    private async Task EditGroupAsync(TabGroup group)
    {
        if (await AskGroupAsync(group) is not { } answer) return;
        _groups[group.Id] = group with { Name = answer.Name, Colour = answer.Colour };
        RefreshGroupLook();
        SaveSession();
    }

    private void UngroupAll(TabGroup group)
    {
        foreach (var tab in _tabs.Where(t => t.GroupId == group.Id)) tab.GroupId = null;
        RefreshGroupLook();
        SaveSession();
    }

    private void CloseGroup(TabGroup group)
    {
        foreach (var tab in _tabs.Where(t => t.GroupId == group.Id).ToList()) CloseTab(tab);
    }

    // ---- The tab's right-click menu ----------------------------------------------------------------

    /// <summary>The group entries of a tab's menu; their choices follow the groups that exist when the menu opens.</summary>
    private void AddGroupItems(MenuFlyout menu, BrowserTab tab)
    {
        var addNew = new MenuFlyoutItem { Text = "Add to new group…" };
        addNew.Click += async (_, _) => await AddToNewGroupAsync(tab);
        var addTo = new MenuFlyoutSubItem { Text = "Add to group" };
        var remove = new MenuFlyoutItem { Text = "Remove from group" };
        remove.Click += (_, _) => RemoveFromGroup(tab);
        var edit = new MenuFlyoutItem { Text = "Rename or recolour group…" };
        edit.Click += async (_, _) => { if (GroupOf(tab) is { } g) await EditGroupAsync(g); };
        var collapse = new MenuFlyoutItem { Text = "Collapse group" };
        collapse.Click += (_, _) => { if (GroupOf(tab) is { } g) ToggleGroupCollapsed(g.Id); };
        var ungroup = new MenuFlyoutItem { Text = "Ungroup these tabs" };
        ungroup.Click += (_, _) => { if (GroupOf(tab) is { } g) UngroupAll(g); };
        var closeGroup = new MenuFlyoutItem { Text = "Close this group" };
        closeGroup.Click += (_, _) => { if (GroupOf(tab) is { } g) CloseGroup(g); };

        menu.Items.Add(addNew);
        menu.Items.Add(addTo);
        menu.Items.Add(remove);
        menu.Items.Add(edit);
        menu.Items.Add(collapse);
        menu.Items.Add(ungroup);
        menu.Items.Add(closeGroup);
        menu.Opening += (_, _) =>
        {
            var current = GroupOf(tab);
            addTo.Items.Clear();
            foreach (var group in _groups.Values.Where(g => g.Id != current?.Id))
            {
                var rgb = TabGroupColours.Colour(group.Colour);
                var entry = new MenuFlyoutItem
                {
                    Text = group.Name,
                    Icon = new FontIcon { Glyph = "", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B)) },
                };
                var id = group.Id;
                entry.Click += (_, _) => AddToGroup(tab, id);
                addTo.Items.Add(entry);
            }
            addTo.Visibility = addTo.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var inGroup = current != null;
            if (current != null) collapse.Text = current.Collapsed ? "Expand group" : "Collapse group";
            remove.Visibility = edit.Visibility = collapse.Visibility = ungroup.Visibility = closeGroup.Visibility = inGroup ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    // ---- Saving and restoring --------------------------------------------------------------------

    /// <summary>The groups this window's tabs use, for the saved session.</summary>
    private List<TabGroup> GroupsForSession(IEnumerable<BrowserTab> saved) =>
        saved.Select(GroupOf).Where(g => g != null).Select(g => g!).DistinctBy(g => g.Id).ToList();

    /// <summary>Gives restored tabs back their groups (run once the window's tabs are open, in the order they were saved).</summary>
    private void RestoreGroups(IReadOnlyList<TabGroup>? groups, IReadOnlyList<string?>? tabGroups)
    {
        if (groups == null || tabGroups == null || tabGroups.Count == 0) return;
        var (safe, perTab) = TabGroupLayout.Restore(groups, tabGroups);
        foreach (var group in safe) _groups[group.Id] = group;
        for (var i = 0; i < _tabs.Count && i < perTab.Count; i++) _tabs[i].GroupId = perTab[i];
        RefreshGroupLook();
    }
}
