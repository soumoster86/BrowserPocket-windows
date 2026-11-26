using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace BrowsePocket.App;

/// <summary>
/// Files dragged from Explorer onto the window. WebView2 inside a WinUI window doesn't pass them to the
/// page, so the window catches them: a page that wants them (an upload box, a file input) gets them as if
/// they had been dropped there; otherwise each file BrowsePocket can show opens in its own tab, as in other browsers.
/// </summary>
/// <summary>A file the person dropped: where it is, its name, the type Windows gives it, and its size.</summary>
public sealed record DroppedFile(string Path, string Name, string ContentType, long Length);

public sealed partial class BrowserWindow
{
    private const int MaxDroppedFiles = 50;

    private void OnContentDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Open or upload";
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private async void OnContentDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var files = new List<DroppedFile>();
            foreach (var file in items.OfType<StorageFile>().Where(f => !string.IsNullOrEmpty(f.Path)).Take(MaxDroppedFiles))
            {
                long length;
                try
                {
                    length = new FileInfo(file.Path).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                files.Add(new DroppedFile(file.Path, file.Name, string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType, length));
            }
            var folders = items.OfType<StorageFolder>().Count();
            var point = e.GetPosition(ContentHostGrid);
            if (!IsPrivate) Engine.Log($"Dropped {files.Count} file(s), {folders} folder(s) at {point.X:0},{point.Y:0}");
            if (files.Count == 0)
            {
                if (folders > 0) ShowNote("BrowsePocket can't open folders. Drop files instead.");
                return;
            }
            // In split view the side under the pointer is the target.
            var tab = _current;
            var x = point.X;
            if (IsSplit)
            {
                var right = point.X >= PaneCol0.ActualWidth + PaneDivCol.ActualWidth;
                tab = right ? _splitRight : _splitLeft;
                if (right) x -= PaneCol0.ActualWidth + PaneDivCol.ActualWidth;
            }
            if (tab != null) await HandleDroppedFilesAsync(tab, files, x, point.Y);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // A drag from some other program can hand over items that can't be read: say so, never crash.
            if (!IsPrivate) Engine.Log($"Drop failed: {ex.GetType().Name}: {ex.Message}");
            ShowNote("BrowsePocket couldn't read what was dropped.");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task HandleDroppedFilesAsync(BrowserTab tab, IReadOnlyList<DroppedFile> files, double x, double y)
    {
        // A web page that takes drops (an upload box, a file input) gets the files first.
        if (tab.Page == InternalPage.None && !tab.IsBlank && await tab.OfferFilesToPageAsync(files, x, y))
        {
            tab.Log("Dropped files were taken by the page");
            return;
        }
        var unsupported = new List<string>();
        var opened = 0;
        foreach (var dropped in files)
        {
            var path = dropped.Path;
            // Only types a browser displays (web pages, images, PDF, text, audio, video) open; programs and scripts never do.
            if (LocalFiles.ToAddress(path) is { } address)
            {
                OpenTab(address, select: opened == 0, title: dropped.Name);
                opened++;
            }
            else
            {
                unsupported.Add(dropped.Name);
            }
        }
        if (unsupported.Count > 0)
        {
            ShowNote(opened == 0
                ? $"BrowsePocket can't open {(unsupported.Count == 1 ? $"“{unsupported[0]}”" : $"{unsupported.Count} of these files")}. It shows web pages, images, PDFs, text, audio and video."
                : $"Opened {opened}; BrowsePocket can't open {unsupported.Count} of the others.");
        }
    }
}
