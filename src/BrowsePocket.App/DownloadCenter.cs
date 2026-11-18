using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Pickers;

namespace BrowsePocket.App;

/// <summary>One row of the downloads panel.</summary>
public sealed partial class DownloadItem : INotifyPropertyChanged
{
    internal CoreWebView2DownloadOperation? Operation;

    public DownloadItem(DownloadRecord record, bool isPrivate = false)
    {
        Record = record;
        IsPrivate = isPrivate;
    }

    /// <summary>Made in a private window: kept in memory only, and dropped when the private session ends.</summary>
    public bool IsPrivate { get; }

    public DownloadRecord Record { get; private set; }

    public string FileName => Record.FileName;

    public bool IsRunning => Record.Status is DownloadRecord.Running or DownloadRecord.Paused;
    public bool IsDone => Record.Status == DownloadRecord.Done;
    public bool IsPaused => Record.Status == DownloadRecord.Paused;
    public double Progress => Record.TotalBytes > 0 ? 100.0 * Record.ReceivedBytes / Record.TotalBytes : 0;
    public bool IsIndeterminate => IsRunning && Record.TotalBytes <= 0;
    public string PauseGlyph => IsPaused ? "" : "";

    public string Detail => Record.Status switch
    {
        DownloadRecord.Running when Record.TotalBytes > 0 => $"{DownloadFiles.Size(Record.ReceivedBytes)} of {DownloadFiles.Size(Record.TotalBytes)}",
        DownloadRecord.Running => DownloadFiles.Size(Record.ReceivedBytes),
        DownloadRecord.Paused => $"Paused · {DownloadFiles.Size(Record.ReceivedBytes)}",
        DownloadRecord.Done when !File.Exists(Record.Path) => "File moved or deleted",
        DownloadRecord.Done => $"{DownloadFiles.Size(Record.TotalBytes > 0 ? Record.TotalBytes : Record.ReceivedBytes)} · {Urls.DisplayHost(Record.Url)}",
        DownloadRecord.Blocked => "Blocked: Microsoft Defender SmartScreen flagged this file",
        _ => "Failed or cancelled",
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(DownloadRecord record)
    {
        Record = record;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>
/// Downloads (FR-31, W-04): WebView2's own flyout is replaced by the downloads panel. Files go to
/// the Downloads folder, or where the user picks; program files get a plain-words confirmation;
/// SmartScreen and Defender check every file, and a file they block is shown as blocked with no
/// "keep anyway" (design doc 6.4).
/// </summary>
public sealed class DownloadCenter
{
    public ObservableCollection<DownloadItem> Items { get; } = [];

    /// <summary>Raised on the UI thread when a download starts, so its window can show the panel.</summary>
    public event Action<DownloadItem, BrowserWindow>? Started;

    private bool _loaded;

    /// <summary>Fills the list from the database the first time it is shown.</summary>
    public void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        foreach (var record in Engine.Data.Downloads.List(50)) Items.Add(new DownloadItem(record));
    }

    public static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var path) == 0) return path;
        }
        catch (COMException)
        {
        }
        return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);

    public async void OnDownloadStarting(CoreWebView2DownloadStartingEventArgs e, BrowserWindow window, bool isPrivate)
    {
        var deferral = e.GetDeferral();
        try
        {
            // Hides WebView2's own download flyout; the downloads panel takes its place.
            e.Handled = true;
            var operation = e.DownloadOperation;
            var suggested = Path.GetFileName(e.ResultFilePath);
            var name = DownloadFiles.Clean(string.IsNullOrEmpty(suggested) ? "download" : suggested);

            if (DownloadFiles.IsProgram(name) && !await window.ConfirmAsync("Keep this program file?",
                    $"\"{name}\" from {Urls.DisplayHost(operation.Uri)} can run code and change your PC. Keep it only if you trust where it came from.",
                    "Keep", "Cancel"))
            {
                e.Cancel = true;
                return;
            }

            string path;
            if (Engine.Settings.AskWhereToSave)
            {
                var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name), SuggestedStartLocation = PickerLocationId.Downloads };
                var extension = Path.GetExtension(name);
                picker.FileTypeChoices.Add(extension.Length > 0 ? extension.TrimStart('.').ToUpperInvariant() + " file" : "File", [extension.Length > 0 ? extension : "."]);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
                var file = await picker.PickSaveFileAsync();
                if (file == null)
                {
                    e.Cancel = true;
                    return;
                }
                path = file.Path;
            }
            else
            {
                var folder = DownloadsFolder();
                Directory.CreateDirectory(folder);
                path = DownloadFiles.Unique(folder, name);
            }
            e.ResultFilePath = path;

            var total = operation.TotalBytesToReceive is { } t ? (long)t : -1;
            // Private windows keep their downloads list in memory only.
            var id = isPrivate ? -Items.Count - 1 : Engine.Data.Downloads.Add(operation.Uri, Path.GetFileName(path), path, operation.MimeType ?? "", total);
            var item = new DownloadItem(new DownloadRecord(id, operation.Uri, Path.GetFileName(path), path, operation.MimeType ?? "", total, 0, DownloadRecord.Running,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), isPrivate) { Operation = operation };
            EnsureLoaded();
            Items.Insert(0, item);
            Track(item, operation, isPrivate);
            Started?.Invoke(item, window);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void Track(DownloadItem item, CoreWebView2DownloadOperation operation, bool isPrivate)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        var lastSaved = 0L;
        void Refresh(bool persist)
        {
            var status = operation.State switch
            {
                CoreWebView2DownloadState.Completed => DownloadRecord.Done,
                CoreWebView2DownloadState.Interrupted => IsSecurityBlock(operation.InterruptReason) ? DownloadRecord.Blocked : DownloadRecord.Failed,
                // WebView2 reports a paused download as still in progress; the panel remembers the pause.
                _ => item.Record.Status == DownloadRecord.Paused ? DownloadRecord.Paused : DownloadRecord.Running,
            };
            var total = operation.TotalBytesToReceive is { } t ? (long)t : item.Record.TotalBytes;
            var record = item.Record with { ReceivedBytes = operation.BytesReceived, TotalBytes = total, Status = status };
            item.Update(record);
            if (!isPrivate && (persist || Environment.TickCount64 - lastSaved > 2000))
            {
                lastSaved = Environment.TickCount64;
                _ = Engine.Background(() => Engine.Data.Downloads.Update(record.Id, record.ReceivedBytes, record.TotalBytes, record.Status));
            }
        }
        operation.BytesReceivedChanged += (_, _) => queue.TryEnqueue(() => Refresh(false));
        operation.StateChanged += (_, _) => queue.TryEnqueue(() =>
        {
            Refresh(true);
            if (operation.State != CoreWebView2DownloadState.InProgress) item.Operation = null;
        });
    }

    /// <summary>SmartScreen, Defender or policy stopped the file; read by name so new SDK values don't break the build.</summary>
    private static bool IsSecurityBlock(CoreWebView2DownloadInterruptReason reason)
    {
        var name = reason.ToString();
        return name.Contains("Malicious") || name.Contains("SecurityCheck") || name.Contains("BlockedByPolicy") || name.Contains("VirusInfected");
    }

    public void PauseOrResume(DownloadItem item)
    {
        var operation = item.Operation;
        if (operation == null) return;
        if (item.IsPaused)
        {
            if (operation.CanResume) operation.Resume();
            item.Update(item.Record with { Status = DownloadRecord.Running });
        }
        else
        {
            operation.Pause();
            item.Update(item.Record with { Status = DownloadRecord.Paused });
        }
    }

    public void Cancel(DownloadItem item) => item.Operation?.Cancel();

    public static void Open(DownloadItem item)
    {
        if (!item.IsDone || !File.Exists(item.Record.Path)) return;
        // Windows checks the Mark of the Web and asks again before running a downloaded program.
        Process.Start(new ProcessStartInfo(item.Record.Path) { UseShellExecute = true });
    }

    public static void ShowInFolder(DownloadItem item)
    {
        var path = item.Record.Path;
        if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        else if (Directory.Exists(Path.GetDirectoryName(path))) Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(path)}\"");
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsRunning) return;
        Items.Remove(item);
        if (item.Record.Id > 0) _ = Engine.Background(() => Engine.Data.Downloads.Delete(item.Record.Id));
    }

    /// <summary>The last private window closed: its downloads leave the list (the files stay where they were saved).</summary>
    public void ForgetPrivate()
    {
        foreach (var item in Items.Where(i => i.IsPrivate).ToList())
        {
            item.Operation?.Cancel();
            Items.Remove(item);
        }
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.IsRunning).ToList()) Items.Remove(item);
        _ = Engine.Background(() => Engine.Data.Downloads.ClearFinished());
    }
}
