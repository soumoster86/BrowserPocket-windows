using BrowsePocket.Browser;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace BrowsePocket.App;

public partial class App : Application
{
    private readonly List<BrowserWindow> _windows = [];
    private BrowserWindow? _lastActive;
    private DispatcherQueue? _queue;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Engine.Log($"Unhandled: {e.Exception}");
    }

    public static new App? Current => Application.Current as App;

    public IReadOnlyList<BrowserWindow> Windows => _windows;

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        Engine.Start();
        var url = AddressFrom(AppInstance.GetCurrent().GetActivatedEventArgs());
        var session = Engine.Sessions.Load();
        if (session.Windows.Count == 0)
        {
            OpenWindow(isPrivate: false, url != null ? [url] : []);
            return;
        }
        BrowserWindow? last = null;
        foreach (var saved in session.Windows)
            last = OpenWindow(isPrivate: false, saved.Tabs.Select(t => t.Url).ToList(), saved.Selected, saved.Tabs.Select(t => t.Title).ToList());
        if (url != null) last?.OpenTab(url, select: true);
    }

    /// <summary>A second launch handed its activation over: open its link in the window used last.</summary>
    internal void OnRedirected(AppActivationArguments args)
    {
        var url = AddressFrom(args);
        _queue?.TryEnqueue(() =>
        {
            var window = _lastActive ?? _windows.LastOrDefault(w => !w.IsPrivate) ?? OpenWindow(false, []);
            if (url != null) window.OpenTab(url, select: true);
            window.Activate();
        });
    }

    /// <summary>The web address or local page an activation carries: a protocol link, a file, or the command line.</summary>
    private static string? AddressFrom(AppActivationArguments args)
    {
        switch (args.Data)
        {
            case IProtocolActivatedEventArgs protocol when Urls.IsWeb(protocol.Uri.AbsoluteUri):
                return protocol.Uri.AbsoluteUri;
            case IFileActivatedEventArgs file when file.Files.Count > 0:
                return DefaultBrowser.FromCommandLine(["--single-argument", file.Files[0].Path]);
            case ILaunchActivatedEventArgs launch when !string.IsNullOrWhiteSpace(launch.Arguments):
                return DefaultBrowser.FromCommandLine(SplitArguments(launch.Arguments));
        }
        return DefaultBrowser.FromCommandLine(System.Environment.GetCommandLineArgs().Skip(1).ToList());
    }

    /// <summary>Splits a command line the way Windows does, dropping the program's own path when it is there.</summary>
    private static List<string> SplitArguments(string commandLine)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in commandLine)
        {
            if (c == '"') quoted = !quoted;
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) parts.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        if (parts.Count > 0 && parts[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
        return parts;
    }

    public BrowserWindow OpenWindow(bool isPrivate, IReadOnlyList<string> urls, int selected = 0, IReadOnlyList<string>? titles = null)
    {
        var window = new BrowserWindow(isPrivate, urls, selected, titles);
        _windows.Add(window);
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated && !window.IsPrivate) _lastActive = window;
        };
        window.Closed += (_, _) =>
        {
            // The last normal window keeps its tabs for next start; any other window's tabs go with it.
            var lastNormal = !window.IsPrivate && !_windows.Any(w => w != window && !w.IsPrivate);
            if (lastNormal) SaveSession();
            _windows.Remove(window);
            if (!lastNormal) SaveSession();
            if (_lastActive == window) _lastActive = null;
            if (_windows.Count == 0) OnLastWindowClosed();
        };
        window.Activate();
        return window;
    }

    private static void OnLastWindowClosed()
    {
        if (!Engine.Settings.ClearHistoryOnExit) return;
        try
        {
            Engine.Data.History.Clear(null);
        }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Engine.Log($"Clear on exit failed: {e.Message}");
        }
    }

    public bool HasOtherPrivateWindow(BrowserWindow except) => _windows.Any(w => w != except && w.IsPrivate);

    /// <summary>Writes the open normal windows and tabs, so a crash or restart loses at most the page in flight.</summary>
    public void SaveSession()
    {
        var normal = _windows.Where(w => !w.IsPrivate).ToList();
        // Closing the last window keeps its tabs for next time, as browsers do.
        if (normal.Count == 0) return;
        var session = new Data.Session { Windows = normal.Select(w => w.Snapshot()).Where(w => w.Tabs.Count > 0).ToList() };
        try
        {
            Engine.Sessions.Save(session);
        }
        catch (IOException e)
        {
            Engine.Log($"Session not saved: {e.Message}");
        }
    }
}
