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
        UnhandledException += (_, e) => LogException("Unhandled", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogException("Fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => LogException("Unobserved task error", e.Exception);
#if DEBUG
        // BP_TRACE=1 logs the type, HRESULT and first frames of thrown exceptions.
        if (System.Environment.GetEnvironmentVariable("BP_TRACE") == "1")
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
                LogException("Thrown", e.Exception);
        }
#endif
    }

    private static void LogException(string context, Exception? error)
    {
        // Exception messages from browsing operations can contain URLs or local file names.
        var frames = (error?.StackTrace ?? "").Split('\n').Take(3).Select(line => line.Trim());
        Engine.Log($"{context} {error?.GetType().Name} (0x{error?.HResult:X8}) {string.Join(" < ", frames)}");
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
        var (open, ask) = Engine.Sessions.Load().AtStart(Engine.Settings.ContinueWhereLeftOff);
        // Set before the first window opens: it shows the question, and every save from here on keeps these tabs.
        _unanswered = ask;
        if (open.Count == 0)
        {
            RunAction(action, OpenWindow(isPrivate: false, url != null ? [url] : []), freshWindow: true);
            return;
        }
        BrowserWindow? last = null;
        foreach (var saved in open) last = OpenSaved(saved);
        if (url != null) last?.OpenTab(url, select: true);
        RunAction(action, last, freshWindow: false);
    }

    /// <summary>Opens a saved window: its tabs, groups and pins. Only the selected tab loads straight away.</summary>
    internal BrowserWindow OpenSaved(Data.SessionWindow saved) =>
        OpenWindow(isPrivate: false, saved.Tabs.Select(t => t.Url).ToList(), saved.Selected, saved.Tabs.Select(t => t.Title).ToList(),
            saved.Groups, saved.Tabs.Select(t => t.Group).ToList(), saved.Tabs.Select(t => t.Pinned).ToList());

    // ---- Tabs left by a crash or a Windows shutdown: ask before reopening them ------------------

    private List<Data.SessionWindow> _unanswered = [];

    /// <summary>The windows waiting for the person to restore them or not; empty when there is nothing to ask.</summary>
    internal IReadOnlyList<Data.SessionWindow> UnansweredWindows => _unanswered;

    /// <summary>Reopens the waiting windows. The window that asked closes if nothing was done in it.</summary>
    internal void RestorePreviousTabs(BrowserWindow asking)
    {
        if (_unanswered.Count == 0) return;
        var saved = _unanswered;
        _unanswered = [];
        var spare = asking.IsUnused;
        foreach (var window in saved) OpenSaved(window);
        RefreshRestoreBars();
        SaveSessionImmediate();
        // Closed once the click that got here has finished: it came from a button inside that window.
        if (spare) _queue?.TryEnqueue(asking.Close);
    }

    internal void DiscardPreviousTabs()
    {
        _unanswered = [];
        RefreshRestoreBars();
        SaveSessionImmediate();
    }

    private void RefreshRestoreBars()
    {
        foreach (var window in _windows) window.UpdateRestoreBar();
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
        IReadOnlyList<BrowsePocket.Browser.TabGroup>? groups = null, IReadOnlyList<string?>? tabGroups = null, IReadOnlyList<bool>? pinned = null)
    {
        var window = new BrowserWindow(isPrivate, urls, selected, titles, groups, tabGroups, pinned);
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
                if (Engine.Settings.ContinueWhereLeftOff || _restarting) SaveSessionImmediate();
                else ClearSession();
            }
            _windows.Remove(window);
            if (!lastNormal) SaveSessionImmediate();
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
                var savePower = PowerStatus.Saving;
                foreach (var window in _windows.ToList()) await window.TidyTabsAsync(lowMemory, scale, budget, savePower);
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

    private long? _lastBrowserRecovery;

    internal void RecoverBrowserProcess(uint processId)
    {
        var now = System.Environment.TickCount64;
        var reloadVisible = _lastBrowserRecovery is not { } last || now - last >= 10_000;
        _lastBrowserRecovery = now;
        var windows = _windows.ToArray();
        Engine.NormalProfile = null;
        ExtensionsHost.CloseProfileHolder(processId);
        foreach (var window in windows) window.ResetAfterBrowserExit(processId);
        if (reloadVisible)
        {
            foreach (var window in windows) _ = window.RestoreVisibleTabsAsync();
        }
    }

    /// <summary>Restarts BrowsePocket so it runs the engine Windows just updated; open tabs come back as they were.</summary>
    public bool RestartForEngineUpdate() => Restart();

    /// <summary>Restarts BrowsePocket with its tabs (a new engine, or a proxy change). False when Windows refused.</summary>
    private bool _restarting;

    /// <summary>
    /// Forgets the open tabs: the next start opens one window on the home page. A restore question nobody answered is
    /// kept, so closing the window doesn't lose those tabs (unless history is cleared on exit).
    /// </summary>
    private void ClearSession()
    {
        _sessionTimer?.Stop();
        Interlocked.Increment(ref _sessionSeq);
        if (Engine.Settings.ClearHistoryOnExit) _unanswered = [];
        lock (SessionWriteLock)
        {
            try
            {
                Engine.Sessions.Save(new Data.Session { Unanswered = [.. _unanswered] });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Log($"Session not cleared: {e.Message}");
            }
        }
    }

    public bool Restart()
    {
        _restarting = true;
        SaveStats();
        SaveSessionImmediate();
        var reason = AppInstance.Restart("");
        // Restart only returns when it did not happen.
        Engine.Log($"Restart failed: {reason}");
        _restarting = false;
        SaveSessionImmediate(); // takes back the "restarting" mark
        return false;
    }

    public bool HasOtherPrivateWindow(BrowserWindow except) => _windows.Any(w => w != except && w.IsPrivate);

    public bool HasOtherNormalWindow(BrowserWindow except) => _windows.Any(w => w != except && !w.IsPrivate);

    private static readonly Lock SessionWriteLock = new();
    private static long _sessionSeq;
    private DispatcherQueueTimer? _sessionTimer;

    /// <summary>Schedules a debounced session save so rapid tab/navigation updates don't thrash the UI thread or disk.</summary>
    public void SaveSession()
    {
        if (_queue == null)
        {
            SaveSessionImmediate();
            return;
        }
        if (_sessionTimer == null)
        {
            _sessionTimer = _queue.CreateTimer();
            _sessionTimer.Interval = TimeSpan.FromMilliseconds(500);
            _sessionTimer.IsRepeating = false;
            _sessionTimer.Tick += (_, _) =>
            {
                if (BuildSessionSnapshot() is { } session)
                {
                    var seq = Interlocked.Increment(ref _sessionSeq);
                    _ = Task.Run(() => WriteSession(session, seq));
                }
            };
        }
        _sessionTimer.Stop();
        _sessionTimer.Start();
    }

    /// <summary>Writes the open normal windows and tabs immediately (for window close and app restart).</summary>
    public void SaveSessionImmediate()
    {
        _sessionTimer?.Stop();
        var seq = Interlocked.Increment(ref _sessionSeq);
        if (BuildSessionSnapshot() is { } session) WriteSession(session, seq);
    }

    private Data.Session? BuildSessionSnapshot()
    {
        var normal = _windows.Where(w => !w.IsPrivate).ToList();
        // Closing the last window keeps its tabs for next time, as browsers do.
        if (normal.Count == 0) return null;
        return new Data.Session
        {
            Windows = normal.Select(w => w.Snapshot()).Where(w => w.Tabs.Count > 0).ToList(),
            Unanswered = [.. _unanswered],
            Resume = _restarting,
        };
    }

    private static void WriteSession(Data.Session session, long seq)
    {
        lock (SessionWriteLock)
        {
            if (seq != Interlocked.Read(ref _sessionSeq)) return;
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
}
