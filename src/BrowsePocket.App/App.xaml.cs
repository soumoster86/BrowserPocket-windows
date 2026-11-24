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
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Engine.Log($"Fatal: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => Engine.Log($"Unobserved task error: {e.Exception}");
#if DEBUG
        // BP_TRACE=1 logs every exception as it is thrown (type, message, first frames), for finding a crash.
        if (System.Environment.GetEnvironmentVariable("BP_TRACE") == "1")
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
                Engine.Log($"Thrown {e.Exception.GetType().Name}: {e.Exception.Message.Split('\n')[0]} @ {string.Join(" < ", (e.Exception.StackTrace ?? "").Split('\n').Take(3).Select(l => l.Trim()))}");
        }
#endif
    }

    public static new App? Current => Application.Current as App;

    public IReadOnlyList<BrowserWindow> Windows => _windows;

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        _activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (Engine.RuntimeVersion() == null)
        {
            // Without the WebView2 Runtime there is nothing to draw a page with: say so, with where to get it.
            _missingRuntime = new RuntimeMissingWindow();
            _missingRuntime.Activate();
            return;
        }
        StartBrowsing();
    }

    private AppActivationArguments? _activation;
    private RuntimeMissingWindow? _missingRuntime;
    private bool _started;

    /// <summary>Opens the browser windows: at launch, or after the missing-runtime page found the runtime installed.</summary>
    internal void StartBrowsing()
    {
        _started = true;
        _missingRuntime = null;
        Engine.Start();
        WebToasts.Register();
        Appearance.Apply();
        Engine.SettingsChanged += () =>
        {
            if (Appearance.Apply()) RefreshAppearance();
        };
        LockService.Start();
        StartTabJanitor();
        _ = JumpListService.UpdateAsync();
        var activation = _activation ?? AppInstance.GetCurrent().GetActivatedEventArgs();
        var url = AddressFrom(activation);
        var action = ActionFrom(activation);
        var session = Engine.Sessions.Load();
        if (session.Windows.Count == 0)
        {
            RunAction(action, OpenWindow(isPrivate: false, url != null ? [url] : []), freshWindow: true);
            return;
        }
        BrowserWindow? last = null;
        foreach (var saved in session.Windows)
            last = OpenWindow(isPrivate: false, saved.Tabs.Select(t => t.Url).ToList(), saved.Selected, saved.Tabs.Select(t => t.Title).ToList(),
                saved.Groups, saved.Tabs.Select(t => t.Group).ToList());
        if (url != null) last?.OpenTab(url, select: true);
        RunAction(action, last, freshWindow: false);
    }

    /// <summary>What a jump-list item asked for: a new tab, window or private window.</summary>
    private void RunAction(LaunchAction action, BrowserWindow? window, bool freshWindow)
    {
        switch (action)
        {
            case LaunchAction.PrivateWindow:
                OpenWindow(true, []);
                break;
            case LaunchAction.NewWindow when !freshWindow:
                OpenWindow(false, []);
                break;
            case LaunchAction.NewTab when !freshWindow:
                window?.OpenTab(null, select: true);
                break;
        }
    }

    /// <summary>Opens a page in the window used last (a new one when none is open): where a clicked toast goes when its tab is gone.</summary>
    internal void OpenLinkInLastWindow(string url)
    {
        var existing = _lastActive ?? _windows.LastOrDefault(w => !w.IsPrivate);
        var window = existing ?? OpenWindow(false, []);
        window.OpenTab(url, select: true);
        window.Activate();
    }

    /// <summary>A second launch handed its activation over: open its link in the window used last.</summary>
    internal void OnRedirected(AppActivationArguments args)
    {
        var url = AddressFrom(args);
        var action = ActionFrom(args);
        _queue?.TryEnqueue(() =>
        {
            if (!_started)
            {
                _missingRuntime?.Activate();
                return;
            }
            var existing = _lastActive ?? _windows.LastOrDefault(w => !w.IsPrivate);
            var window = existing ?? OpenWindow(false, []);
            if (url != null) window.OpenTab(url, select: true);
            RunAction(action, window, freshWindow: existing == null);
            if (action != LaunchAction.PrivateWindow) window.Activate();
        });
    }

    private static LaunchAction ActionFrom(AppActivationArguments args) =>
        args.Data is ILaunchActivatedEventArgs { Arguments.Length: > 0 } launch
            ? LaunchActions.FromCommandLine(SplitArguments(launch.Arguments))
            : LaunchActions.FromCommandLine(System.Environment.GetCommandLineArgs().Skip(1).ToList());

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

    public BrowserWindow OpenWindow(bool isPrivate, IReadOnlyList<string> urls, int selected = 0, IReadOnlyList<string>? titles = null,
        IReadOnlyList<BrowsePocket.Browser.TabGroup>? groups = null, IReadOnlyList<string?>? tabGroups = null)
    {
        var window = new BrowserWindow(isPrivate, urls, selected, titles, groups, tabGroups);
        _windows.Add(window);
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated && !window.IsPrivate) _lastActive = window;
        };
        window.Closed += (_, _) =>
        {
            // Closing a window closes its tabs. The last normal window keeps them for next start only when the person asked
            // to continue where they left off (or BrowsePocket is restarting itself, which must bring them back).
            var lastNormal = !window.IsPrivate && !_windows.Any(w => w != window && !w.IsPrivate);
            if (lastNormal)
            {
                if (Engine.Settings.ContinueWhereLeftOff || _restarting) SaveSession();
                else ClearSession();
            }
            _windows.Remove(window);
            if (!lastNormal) SaveSession();
            if (_lastActive == window) _lastActive = null;
            if (_windows.Count == 0) OnLastWindowClosed();
        };
        window.Activate();
        return window;
    }

    /// <summary>Writes the dashboard counts if they changed; called every minute and when the last window closes.</summary>
    public static void SaveStats()
    {
        try
        {
            Engine.Stats.SaveIfChanged();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Privacy counts not saved: {e.Message}");
        }
    }

    private static void OnLastWindowClosed()
    {
        if (Engine.Settings.ClearHistoryOnExit)
        {
            Engine.Stats.ForgetNames(null);
            Engine.ClearIcons();
        }
        SaveStats();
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

    // ---- Memory (NFR-06) ---------------------------------------------------------------------

    private DispatcherQueueTimer? _janitor;
    private bool _tidying;

    /// <summary>Every 30 seconds, suspends and discards hidden tabs, sooner when Windows is short of memory.</summary>
    private void StartTabJanitor()
    {
        // Debug builds can speed the clock up (BP_FAST_TABS=30 makes 10 s count as 5 minutes) to test this.
        var scale = 1.0;
#if DEBUG
        if (double.TryParse(System.Environment.GetEnvironmentVariable("BP_FAST_TABS"), out var fast) && fast > 0) scale = fast;
#endif
        _janitor = _queue!.CreateTimer();
        _janitor.Interval = TimeSpan.FromSeconds(scale > 1 ? 5 : 30);
        _janitor.Tick += async (_, _) =>
        {
            if (_tidying) return;
            _tidying = true;
            _ = Task.Run(SaveStats);
            try
            {
                var lowMemory = MemoryLoadPercent() >= TabLifecycle.HighMemoryLoadPercent;
                var budget = new BrowserWindow.DiscardBudget(lowMemory ? 1 : int.MaxValue);
                foreach (var window in _windows.ToList()) await window.TidyTabsAsync(lowMemory, scale, budget);
            }
            finally
            {
                _tidying = false;
            }
        };
        _janitor.Start();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    /// <summary>The share of physical memory in use, 0–100, as Task Manager shows it.</summary>
    private static int MemoryLoadPercent()
    {
        var status = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? (int)status.MemoryLoad : 0;
    }

    /// <summary>The accent changed: every open window re-reads its colours.</summary>
    public void RefreshAppearance()
    {
        foreach (var window in _windows.ToList()) window.RefreshAppearance();
    }

    /// <summary>Runs work on the UI thread from any other thread.</summary>
    public void RunOnUi(Action work) => _queue?.TryEnqueue(() => work());

    /// <summary>Restarts BrowsePocket so it runs the engine Windows just updated; open tabs come back as they were.</summary>
    public bool RestartForEngineUpdate() => Restart();

    /// <summary>Restarts BrowsePocket with its tabs (a new engine, or a proxy change). False when Windows refused.</summary>
    private bool _restarting;

    /// <summary>Forgets the saved tabs: the next start opens one window on the home page.</summary>
    private static void ClearSession()
    {
        try
        {
            Engine.Sessions.Save(new Data.Session());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Session not cleared: {e.Message}");
        }
    }

    public bool Restart()
    {
        _restarting = true;
        SaveStats();
        SaveSession();
        var reason = AppInstance.Restart("");
        // Restart only returns when it did not happen.
        Engine.Log($"Restart failed: {reason}");
        _restarting = false;
        return false;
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Session not saved: {e.Message}");
        }
    }
}
