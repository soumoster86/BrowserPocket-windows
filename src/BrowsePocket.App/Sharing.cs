using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace BrowsePocket.App;

/// <summary>Share, copy link and the QR code for the current page (FR-27, FR-35).</summary>
public static class Sharing
{
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow(IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    private static readonly Guid DataTransferManagerId = new("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");

    /// <summary>Opens the Windows share sheet for the address.</summary>
    public static void Share(Window window, string title, string url)
    {
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var interop = DataTransferManager.As<IDataTransferManagerInterop>();
            var id = DataTransferManagerId;
            var manager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(interop.GetForWindow(handle, ref id));
            void OnRequested(DataTransferManager sender, DataRequestedEventArgs args)
            {
                sender.DataRequested -= OnRequested;
                args.Request.Data.Properties.Title = string.IsNullOrWhiteSpace(title) ? Urls.DisplayHost(url) : title;
                args.Request.Data.SetWebLink(new Uri(url));
            }
            manager.DataRequested += OnRequested;
            interop.ShowShareUIForWindow(handle);
            Engine.Log("Share sheet requested");
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UriFormatException or System.Reflection.TargetInvocationException)
        {
            Engine.Log($"Share failed: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}");
        }
    }

    public static void CopyLink(string url)
    {
        var data = new DataPackage();
        data.SetText(url);
        Clipboard.SetContent(data);
        Clipboard.Flush();
    }

    /// <summary>
    /// Shows the address as a QR code to scan with a phone. It is drawn black on white whatever the
    /// theme, because scanners need that, and is made on this PC.
    /// </summary>
    public static async Task ShowQrAsync(BrowserWindow window, string title, string url)
    {
        bool[,] matrix;
        try
        {
            matrix = QrCode.Matrix(url);
        }
        catch (ArgumentException)
        {
            await window.MessageAsync("Can't make a QR code", "This address is too long for a QR code. Use Copy link instead.");
            return;
        }
        const int Scale = 6;
        var size = matrix.GetLength(0);
        var pixels = size * Scale;
        var bitmap = new WriteableBitmap(pixels, pixels);
        var buffer = new byte[pixels * pixels * 4];
        for (var y = 0; y < pixels; y++)
        {
            for (var x = 0; x < pixels; x++)
            {
                var value = matrix[y / Scale, x / Scale] ? (byte)0 : (byte)255;
                var at = (y * pixels + x) * 4;
                buffer[at] = buffer[at + 1] = buffer[at + 2] = value;
                buffer[at + 3] = 255;
            }
        }
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(buffer, 0, buffer.Length);
        bitmap.Invalidate();

        var panel = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new Image { Source = bitmap, Width = pixels, Height = pixels, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center });
        var label = new TextBlock { Text = url, TextWrapping = TextWrapping.Wrap, MaxWidth = pixels + 40, Opacity = 0.7, IsTextSelectionEnabled = true, FontSize = 12 };
        panel.Children.Add(label);
        panel.Children.Add(new TextBlock { Text = "Point your phone's camera at the code to open this page there. The code is made on this PC.", TextWrapping = TextWrapping.Wrap, MaxWidth = pixels + 40 });
        var dialog = new ContentDialog
        {
            Title = string.IsNullOrWhiteSpace(title) ? "Send to your phone" : "Send to your phone: " + (title.Length > 40 ? title[..40] + "…" : title),
            Content = panel,
            CloseButtonText = "Close",
            PrimaryButtonText = "Copy link",
        };
        if (await window.ShowDialogAsync(dialog) == ContentDialogResult.Primary) CopyLink(url);
    }
}
