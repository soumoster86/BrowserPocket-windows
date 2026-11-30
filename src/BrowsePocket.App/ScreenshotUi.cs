using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using BrowsePocket.Browser;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;

namespace BrowsePocket.App;

/// <summary>
/// Screenshots (menu, Ctrl+Shift+S): the page as it is on screen, held still over the page. Drag over it to keep a
/// part, or take the whole page; then copy it or save it as a PNG. The picture stays in memory unless you save it.
/// </summary>
public sealed partial class BrowserWindow
{
    private byte[]? _shot;
    private int _shotWidth, _shotHeight;
    private bool _shotWholePage;
    private bool _shotBusy;
    private BrowserTab? _shotTab;
    private PixelRect? _shotPart;
    private Point? _shotAnchor;

    private double DisplayScale => Root.XamlRoot?.RasterizationScale ?? 1;

    private void OnScreenshot(object sender, RoutedEventArgs e) => _ = TakeScreenshotAsync();

    /// <summary>The menu's commands act on the page, so opening it puts the page back.</summary>
    private void OnMainMenuOpening(object sender, object e)
    {
        CloseScreenshot();
        ShowShortcutsInMenu((MenuFlyout)sender);
        VerticalTabsMenuItem.Text = Engine.Settings.VerticalTabs ? "Show tabs on top" : "Show tabs on the side";
    }

    private void OnToggleVerticalTabs(object sender, RoutedEventArgs e) => RunCommand("verticaltabs");

    private void OnShowPalette(object sender, RoutedEventArgs e) => DispatcherQueue.TryEnqueue(() => RunCommand("palette"));

    private async Task TakeScreenshotAsync()
    {
        if (LockService.Locked || _shotBusy || _current is not { } tab) return;
        // The shortcut again puts the page back.
        if (ShotOverlay.Visibility == Visibility.Visible)
        {
            CloseScreenshot();
            return;
        }
        if (!tab.CanScreenshot)
        {
            ShowNote("Open a web page to take a screenshot (close Reader view first).");
            return;
        }
        CloseFind();
        await CaptureAsync(tab, wholePage: false);
    }

    private async Task CaptureAsync(BrowserTab tab, bool wholePage)
    {
        _shotBusy = true;
        ShotCopy.IsEnabled = ShotSave.IsEnabled = ShotWhole.IsEnabled = false;
        try
        {
            if (wholePage)
            {
                // The engine only draws a page that is showing: it goes back under the picture for a moment.
                ContentHostGrid.Visibility = Visibility.Visible;
                await Task.Delay(150);
            }
            var (png, cut) = wholePage ? await tab.CaptureFullPageAsync(DisplayScale) : (await tab.CaptureVisibleAsync(), false);
            // The person may have moved on while the engine was drawing.
            if (_current != tab || LockService.Locked || (wholePage && _shotTab != tab)) return;
            var (width, height) = await PictureSizeAsync(png);
            if (_current != tab || LockService.Locked) return;
            _shot = png;
            _shotTab = tab;
            (_shotWidth, _shotHeight, _shotWholePage) = (width, height, wholePage);
            ShotOverlay.Visibility = Visibility.Visible;
            ContentHostGrid.Visibility = Visibility.Collapsed;
            ShotOverlay.UpdateLayout();
            await ShowPictureAsync();
            ShotCopy.Focus(FocusState.Programmatic);
            if (cut) ShotSay("The page is too long for one picture, so its end was left out.");
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException or FormatException
            or KeyNotFoundException or System.Text.Json.JsonException or OutOfMemoryException or TaskCanceledException)
        {
            tab.Log($"Screenshot failed: {e.GetType().Name}");
            ShotSay("The page couldn't be captured. Try again once it has loaded.");
        }
        finally
        {
            _shotBusy = false;
            ShotCopy.IsEnabled = ShotSave.IsEnabled = true;
            ShotWhole.IsEnabled = !_shotWholePage;
            if (ShotOverlay.Visibility == Visibility.Visible) ContentHostGrid.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>A message while the picture is up goes in its bar: the window's own notes sit with the hidden page.</summary>
    private void ShotSay(string text)
    {
        if (ShotOverlay.Visibility == Visibility.Visible) ShotHint.Text = text;
        else ShowNote(text);
    }

    private static async Task<InMemoryRandomAccessStream> StreamOfAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        return stream;
    }

    private static async Task<(int Width, int Height)> PictureSizeAsync(byte[] png)
    {
        using var stream = await StreamOfAsync(png);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    private (double Width, double Height) ShotSpace() => Screenshot.FitToSpace(
        ShotScroller.ActualWidth - ShotScroller.Padding.Left - ShotScroller.Padding.Right,
        ShotScroller.ActualHeight - ShotScroller.Padding.Top - ShotScroller.Padding.Bottom,
        _shotWidth, _shotHeight, DisplayScale, _shotWholePage);

    private async Task ShowPictureAsync()
    {
        if (_shot is not { } png) return;
        var (width, _) = ShotSpace();
        using var stream = await StreamOfAsync(png);
        // Decoded no larger than it is drawn: a long page would otherwise take a great deal of memory.
        var image = new BitmapImage { DecodePixelWidth = Math.Clamp((int)Math.Ceiling(width * DisplayScale), 1, _shotWidth) };
        await image.SetSourceAsync(stream);
        if (_shot != png) return;
        ShotImage.Source = image;
        LayoutPicture();
        ShotScroller.ChangeView(0, 0, null, true);
    }

    private void LayoutPicture()
    {
        var (width, height) = ShotSpace();
        ShotCanvas.Width = ShotImage.Width = width;
        ShotCanvas.Height = ShotImage.Height = height;
        ClearShotSelection();
    }

    private void OnShotAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_shot != null) LayoutPicture();
    }

    private void ClearShotSelection()
    {
        _shotPart = null;
        _shotAnchor = null;
        ShotSelection.Visibility = Visibility.Collapsed;
        ShotHint.Text = _shotWholePage ? "The whole page. Drag over it to keep only a part." : "Drag over the picture to keep only a part.";
    }

    private void OnShotPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(ShotCanvas);
        if (_shot == null || _shotBusy || !point.Properties.IsLeftButtonPressed) return;
        ClearShotSelection();
        _shotAnchor = point.Position;
        ShotCanvas.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnShotMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_shotAnchor is not { } from) return;
        var to = e.GetCurrentPoint(ShotCanvas).Position;
        var x = Math.Clamp(Math.Min(from.X, to.X), 0, ShotCanvas.Width);
        var y = Math.Clamp(Math.Min(from.Y, to.Y), 0, ShotCanvas.Height);
        Canvas.SetLeft(ShotSelection, x);
        Canvas.SetTop(ShotSelection, y);
        ShotSelection.Width = Math.Clamp(Math.Max(from.X, to.X), 0, ShotCanvas.Width) - x;
        ShotSelection.Height = Math.Clamp(Math.Max(from.Y, to.Y), 0, ShotCanvas.Height) - y;
        ShotSelection.Visibility = Visibility.Visible;
    }

    private void OnShotReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_shotAnchor is not { } from) return;
        // Forgotten first: releasing the pointer raises this again, as "capture lost".
        _shotAnchor = null;
        var to = e.GetCurrentPoint(ShotCanvas).Position;
        var part = Screenshot.Selection(ShotCanvas.Width, ShotCanvas.Height, _shotWidth, _shotHeight, from.X, from.Y, to.X, to.Y);
        ShotCanvas.ReleasePointerCapture(e.Pointer);
        if (part is not { } chosen)
        {
            ClearShotSelection();
            return;
        }
        _shotPart = chosen;
        ShotHint.Text = $"Selected {chosen.Width} × {chosen.Height} pixels.";
    }

    /// <summary>The picture to hand over: the selected part, or all of it.</summary>
    private async Task<byte[]?> ChosenPictureAsync()
    {
        if (_shot is not { } png) return null;
        if (_shotPart is not { } part) return png;
        using var source = await StreamOfAsync(png);
        var decoder = await BitmapDecoder.CreateAsync(source);
        var bounds = new BitmapBounds { X = (uint)part.X, Y = (uint)part.Y, Width = (uint)part.Width, Height = (uint)part.Height };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { Bounds = bounds }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, bounds.Width, bounds.Height, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        output.Seek(0);
        using var bytes = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(bytes);
        return bytes.ToArray();
    }

    private async void OnShotCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ChosenPictureAsync() is not { } png) return;
            var stream = await StreamOfAsync(png);
            var data = new DataPackage();
            data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(data);
            // Kept on the clipboard after BrowsePocket closes.
            Clipboard.Flush();
            CloseScreenshot();
            ShowNote("Screenshot copied");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or OutOfMemoryException)
        {
            ShotSay("The screenshot couldn't be copied. Try saving it instead.");
        }
    }

    private async void OnShotSave(object sender, RoutedEventArgs e)
    {
        if (_shotTab is not { } tab) return;
        try
        {
            if (await ChosenPictureAsync() is not { } png) return;
            var picker = new FileSavePicker
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(Screenshot.FileName(tab.Title, DateTime.Now)),
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            };
            picker.FileTypeChoices.Add("PNG picture", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            await FileIO.WriteBytesAsync(file, png);
            CloseScreenshot();
            ShowNote($"Saved {file.Name}");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or IOException or OutOfMemoryException)
        {
            ShotSay("The screenshot couldn't be saved there.");
        }
    }

    private async void OnShotWholePage(object sender, RoutedEventArgs e)
    {
        if (_shotTab is { } tab && !_shotBusy && tab.CanScreenshot) await CaptureAsync(tab, wholePage: true);
    }

    private void OnShotClose(object sender, RoutedEventArgs e) => CloseScreenshot();

    private void OnShotKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseScreenshot();
    }

    private void CloseScreenshot()
    {
        if (ShotOverlay.Visibility != Visibility.Visible) return;
        ShotOverlay.Visibility = Visibility.Collapsed;
        ShotImage.Source = null;
        _shot = null;
        _shotTab = null;
        _shotWholePage = false;
        ClearShotSelection();
        // The lock and the welcome screens keep pages hidden on their own account.
        if (LockService.Locked || IntroScreen.Visibility == Visibility.Visible) return;
        ContentHostGrid.Visibility = Visibility.Visible;
        _current?.Focus();
    }
}
