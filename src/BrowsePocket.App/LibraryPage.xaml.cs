using System.Globalization;
using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace BrowsePocket.App;

/// <summary>One row of the library: a day or folder heading, or an item.</summary>
public sealed class LibraryRow
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string Url { get; init; } = "";
    public long Id { get; init; }
    public bool IsHeader { get; init; }
    public bool IsItem => !IsHeader;
    public bool IsFolder { get; init; }
    public bool CanEdit { get; init; }
    public bool CanMarkRead { get; init; }
    public bool CanDelete { get; init; } = true;
    /// <summary>A reading-list item with an offline copy: the row opens the copy, and this button the live page.</summary>
    public bool CanOpenOnline { get; init; }
    public string Section { get; init; } = "";
}

/// <summary>
/// The library (Android screen S10): history grouped by day, bookmarks by folder, the reading list
/// and downloads, each with search. Opens as a tab, like Edge's and Chrome's own pages.
/// </summary>
public sealed partial class LibraryPage : UserControl
{
    private string _section = "history";
    private long? _folder;

    public LibraryPage() => InitializeComponent();

    public BrowserWindow? Owner { get; set; }

    /// <summary>Switches to a section: history, bookmarks, reading or downloads.</summary>
    public void Show(string? section)
    {
        if (section == null) return;
        var item = section switch
        {
            "bookmarks" => BookmarksItem,
            "reading" => ReadingItem,
            "downloads" => DownloadsItem,
            _ => HistoryItem,
        };
        Sections.SelectedItem = item;
        _section = (string)item.Tag;
        Refresh();
    }

    private void OnSectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _section = (string)(sender.SelectedItem?.Tag ?? "history");
        Search.Text = "";
        Refresh();
    }

    public void Refresh()
    {
        Owner?.RefreshBookmarksBar();
        var bookmarks = _section == "bookmarks";
        var downloads = _section == "downloads";
        UpButton.Visibility = bookmarks && _folder != null ? Visibility.Visible : Visibility.Collapsed;
        NewFolderButton.Visibility = ImportButton.Visibility = ExportButton.Visibility = bookmarks ? Visibility.Visible : Visibility.Collapsed;
        ClearHistoryButton.Visibility = _section == "history" ? Visibility.Visible : Visibility.Collapsed;
        ClearDownloadsButton.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
        Search.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
        DownloadsView.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
        Rows.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
        if (downloads)
        {
            Empty.Visibility = Visibility.Collapsed;
            return;
        }
        var filter = Search.Text.Trim();
        var rows = _section switch
        {
            "bookmarks" => BookmarkRows(filter),
            "reading" => ReadingRows(filter),
            _ => HistoryRows(filter),
        };
        Rows.ItemsSource = rows;
        Empty.Text = filter.Length > 0 ? "Nothing matches." : _section switch
        {
            "bookmarks" => "No bookmarks here yet. Press Ctrl+D on a page to add one.",
            "reading" => "Your reading list is empty. Choose Add to reading list in the menu to save a page for later.",
            _ => "No history yet. Pages you visit appear here; private windows never add to it.",
        };
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static List<LibraryRow> HistoryRows(string filter)
    {
        var rows = new List<LibraryRow>();
        string? day = null;
        foreach (var h in Engine.Data.History.Recent(500, filter))
        {
            var local = DateTimeOffset.FromUnixTimeMilliseconds(h.LastVisit).ToLocalTime();
            var label = local.Date == DateTime.Today ? "Today" : local.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
                : local.ToString("dddd d MMMM yyyy", CultureInfo.CurrentCulture);
            if (label != day)
            {
                rows.Add(new LibraryRow { Title = label, IsHeader = true });
                day = label;
            }
            rows.Add(new LibraryRow
            {
                Title = string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title,
                Detail = $"{local:t} · {Urls.Short(h.Url)}",
                Glyph = "",
                Url = h.Url,
                Id = h.Id,
                Section = "history",
            });
        }
        return rows;
    }

    private List<LibraryRow> BookmarkRows(string filter)
    {
        var data = Engine.Data.Bookmarks;
        IEnumerable<Bookmark> items = filter.Length > 0 ? data.Search(filter, 200) : data.Children(_folder);
        var rows = new List<LibraryRow>();
        if (filter.Length == 0 && _folder is { } folder && data.ById(folder) is { } current)
            rows.Add(new LibraryRow { Title = current.Title, IsHeader = true });
        foreach (var b in items)
        {
            var root = b.ParentId == null && b.IsFolder && BookmarkStore.Roots.Contains(b.Title);
            rows.Add(new LibraryRow
            {
                Title = b.Title,
                Detail = b.IsFolder ? Items(data.Children(b.Id).Count) : Urls.Short(b.Url ?? ""),
                Glyph = b.IsFolder ? "" : "",
                Url = b.Url ?? "",
                Id = b.Id,
                IsFolder = b.IsFolder,
                CanEdit = !root,
                CanDelete = !root,
                Section = "bookmarks",
            });
        }
        return rows;
    }

    private static string Items(int n) => n == 1 ? "1 item" : $"{n} items";

    private static List<LibraryRow> ReadingRows(string filter) => Engine.Data.ReadingList.List()
        .Where(r => filter.Length == 0 || r.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || r.Url.Contains(filter, StringComparison.OrdinalIgnoreCase))
        .Select(r => new LibraryRow
        {
            Title = r.Title,
            Detail = (r.ReadAt != null ? "Read · " : "") + (HasCopy(r) ? "Offline copy · " : "") + Urls.Short(r.Url),
            Glyph = r.ReadAt != null ? "" : "",
            Url = r.Url,
            Id = r.Id,
            CanMarkRead = true,
            CanOpenOnline = HasCopy(r),
            Section = "reading",
        }).ToList();

    private static bool HasCopy(ReadingItem item) => item.ArchiveFile != null && File.Exists(Engine.Data.ArchivePath(item.ArchiveFile));

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Refresh();
    }

    private void OnRowClick(object sender, ItemClickEventArgs e)
    {
        Engine.Log($"Library row clicked: {(e.ClickedItem as LibraryRow)?.Title}");
        if (e.ClickedItem is not LibraryRow { IsHeader: false } row) return;
        if (row.IsFolder)
        {
            _folder = row.Id;
            Search.Text = "";
            Refresh();
            return;
        }
        if (row.Section == "reading")
        {
            Engine.Data.ReadingList.MarkRead(row.Id, true);
            if (row.CanOpenOnline && Engine.Data.ReadingList.ById(row.Id) is { } saved)
            {
                Owner?.OpenOfflineCopy(saved);
                return;
            }
        }
        if (Urls.IsWeb(row.Url)) Owner?.OpenUrl(row.Url, newTab: BrowserWindow.IsCtrlDown());
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        _folder = _folder is { } id ? Engine.Data.Bookmarks.ById(id)?.ParentId : null;
        Refresh();
    }

    private static LibraryRow Row(object sender) => (LibraryRow)((FrameworkElement)sender).Tag;

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        switch (row.Section)
        {
            case "history":
                Engine.Data.History.Delete(row.Id);
                break;
            case "reading":
                Engine.Data.DeleteReadingItem(row.Id);
                break;
            case "bookmarks":
                if (row.IsFolder && Owner != null && Engine.Data.Bookmarks.Children(row.Id).Count > 0 &&
                    !await Owner.ConfirmAsync($"Delete \"{row.Title}\"?", "The folder and everything in it will be deleted.", "Delete", "Cancel"))
                    return;
                if (row.IsFolder && !row.CanEdit) return;
                Engine.Data.Bookmarks.Delete(row.Id);
                break;
        }
        Refresh();
    }

    private void OnOpenOnline(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        Engine.Data.ReadingList.MarkRead(row.Id, true);
        Owner?.OpenUrl(row.Url, newTab: BrowserWindow.IsCtrlDown());
    }

    private void OnMarkRead(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        var item = Engine.Data.ReadingList.List().FirstOrDefault(r => r.Id == row.Id);
        if (item != null) Engine.Data.ReadingList.MarkRead(row.Id, item.ReadAt == null);
        Refresh();
    }

    /// <summary>Renames a folder, or edits a bookmark's name, address and folder.</summary>
    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        var row = Row(sender);
        if (Owner == null) return;
        var data = Engine.Data.Bookmarks;
        var bookmark = data.ById(row.Id);
        if (bookmark == null) return;
        var name = new TextBox { Header = "Name", Text = bookmark.Title };
        var address = new TextBox { Header = "Address", Text = bookmark.Url ?? "", Visibility = bookmark.IsFolder ? Visibility.Collapsed : Visibility.Visible };
        var folders = data.All().Where(b => b.IsFolder && b.Id != bookmark.Id).ToList();
        var folderBox = new ComboBox { Header = "Folder", ItemsSource = folders.Select(f => f.Title).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        folderBox.SelectedIndex = folders.FindIndex(f => f.Id == bookmark.ParentId);
        var dialog = new ContentDialog
        {
            Title = bookmark.IsFolder ? "Rename folder" : "Edit bookmark",
            Content = new StackPanel { Spacing = 12, Width = 380, Children = { name, address, folderBox } },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        var url = bookmark.IsFolder ? null : UrlInput.ToAddress(address.Text) ?? bookmark.Url;
        data.Rename(bookmark.Id, string.IsNullOrWhiteSpace(name.Text) ? bookmark.Title : name.Text.Trim(), url);
        if (folderBox.SelectedIndex >= 0 && folders[folderBox.SelectedIndex].Id != bookmark.ParentId && !data.Move(bookmark.Id, folders[folderBox.SelectedIndex].Id))
            await Owner.MessageAsync("Can't move it there", "A folder can't go inside itself or one of its own folders.");
        Refresh();
    }

    private async void OnNewFolder(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var name = new TextBox { PlaceholderText = "Folder name" };
        var dialog = new ContentDialog { Title = "New folder", Content = name, PrimaryButtonText = "Create", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
        if (await Owner.ShowDialogAsync(dialog) != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(name.Text)) return;
        Engine.Data.Bookmarks.AddFolder(name.Text.Trim(), _folder ?? Engine.Data.Bookmarks.RootId(BookmarkStore.Other));
        Refresh();
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add(".html");
        picker.FileTypeFilter.Add(".htm");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        try
        {
            var info = new FileInfo(file.Path);
            if (info.Length > 50 * 1024 * 1024)
            {
                await Owner.MessageAsync("That file is too large", "A bookmarks file over 50 MB isn't something BrowsePocket can read.");
                return;
            }
            var html = await File.ReadAllTextAsync(file.Path);
            var added = await Task.Run(() => Engine.Data.Bookmarks.ImportTree(BookmarksHtml.Parse(html)));
            Owner.ShowNote(added == 0 ? "No new bookmarks in that file" : $"Imported {added} bookmarks");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Owner.MessageAsync("Couldn't read that file", ex.Message);
        }
        Refresh();
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (Owner == null) return;
        var picker = new FileSavePicker { SuggestedFileName = $"BrowsePocket bookmarks {DateTime.Now:yyyy-MM-dd}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("Bookmarks file", [".html"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(Owner));
        var file = await picker.PickSaveFileAsync();
        if (file == null) return;
        await File.WriteAllTextAsync(file.Path, BookmarksHtml.Export(Engine.Data.Bookmarks.ExportTree()));
        Owner.ShowNote($"Exported to {file.Name}");
    }

    private async void OnClearHistory(object sender, RoutedEventArgs e)
    {
        if (Owner != null) await SettingsPage.ClearBrowsingDataAsync(Owner);
        Refresh();
    }

    private void OnClearDownloads(object sender, RoutedEventArgs e) => Engine.Downloads.ClearFinished();
}
