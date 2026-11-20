using Microsoft.UI.Xaml;

namespace BrowsePocket.App;

/// <summary>
/// Shown instead of the browser when the Microsoft Edge WebView2 Runtime isn't installed (design doc 7.1):
/// the app can't draw a page without it, so it says why and where to get it.
/// </summary>
public sealed partial class RuntimeMissingWindow : Window
{
    private const string DownloadPage = "https://developer.microsoft.com/microsoft-edge/webview2/";

    public RuntimeMissingWindow()
    {
        InitializeComponent();
        Title = "BrowsePocket";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(640, 460));
    }

    private async void OnGetRuntime(object sender, RoutedEventArgs e) => await Windows.System.Launcher.LaunchUriAsync(new Uri(DownloadPage));

    private void OnCheckAgain(object sender, RoutedEventArgs e)
    {
        if (Engine.RuntimeVersion() == null)
        {
            Status.Text = "WebView2 still isn't installed. Finish the installer, then try again.";
            Status.Visibility = Visibility.Visible;
            return;
        }
        App.Current!.StartBrowsing();
        Close();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
