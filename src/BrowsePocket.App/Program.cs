using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace BrowsePocket.App;

/// <summary>
/// The entry point. BrowsePocket runs as one process: a second launch (a link opened from another
/// app, the taskbar, "Open with") hands its activation to the running instance and exits, so the
/// link opens as a tab in the window used last.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var instanceKey = "BrowsePocket.Main";
#if DEBUG
        if (Environment.GetEnvironmentVariable("BP_DATA_DIR") is { Length: > 0 } directory)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
            var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path));
            instanceKey += "." + Convert.ToHexString(digest.AsSpan(0, 16));
        }
#endif
        var main = AppInstance.FindOrRegisterForKey(instanceKey);
        if (!main.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Wait for the hand-over on another thread, so this one keeps pumping COM messages.
            var done = new ManualResetEventSlim();
            Task.Run(async () =>
            {
                try
                {
                    await main.RedirectActivationToAsync(activation);
                }
                finally
                {
                    done.Set();
                }
            });
            done.Wait(TimeSpan.FromSeconds(10));
            AllowSetForegroundWindow(-1);
            return 0;
        }
        main.Activated += (_, e) => App.Current?.OnRedirected(e);
        Application.Start(_p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
