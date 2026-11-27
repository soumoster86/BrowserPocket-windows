using BrowsePocket.Blocking;
using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.Web.WebView2.Core;

namespace BrowsePocket.App;

/// <summary>
/// What every window shares: one WebView2 environment (so all tabs live in one browser process
/// tree), the content blocker, the database, settings, downloads and the session file. Only this
/// layer (Engine, BrowserTab, DownloadCenter) touches WebView2 types, mirroring the Android engine layer.
/// </summary>
public static class Engine
{
    /// <summary>
    /// The app's data folder. Unpackaged builds use %LOCALAPPDATA%\BrowsePocket; under MSIX Windows
    /// redirects the same path into the package's own storage, which is removed with the app.
    /// </summary>
    public static readonly string DataDirectory = ResolveDataDirectory();

    private static string ResolveDataDirectory()
    {
#if DEBUG
        // Debug builds can run on a throw-away data folder (BP_DATA_DIR), so tests never touch real data.
        if (System.Environment.GetEnvironmentVariable("BP_DATA_DIR") is { Length: > 0 } custom) return Path.GetFullPath(custom);
#endif
        return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "BrowsePocket");
    }

    public static ContentBlocker Blocker { get; } = new(Path.Combine(DataDirectory, "filters"));

    public static JsonStore<Session> Sessions { get; } = new(Path.Combine(DataDirectory, "session.json"));

    /// <summary>Sets of tabs saved under a name (Menu › Saved sessions).</summary>
    public static JsonStore<SavedSessionFile> SavedTabSets { get; } = new(Path.Combine(DataDirectory, "saved-sessions.json"));

    public static JsonStore<Settings> SettingsStore { get; } = new(Path.Combine(DataDirectory, "settings.json"));

    public static Settings Settings { get; private set; } = new();

    /// <summary>True on a fresh install (no settings file yet) until the first window has shown the welcome screens.</summary>
    public static bool ShowIntro { get; set; }

    private static BrowserData? _data;

    /// <summary>History, bookmarks, the reading list, site settings and downloads.</summary>
    public static BrowserData Data => _data ??= new BrowserData(Path.Combine(DataDirectory, "browsepocket.db"), Path.Combine(DataDirectory, "archives"));

    public static OmniboxSuggester Suggester => _suggester ??= new OmniboxSuggester(Data.History, Data.Bookmarks);
    private static OmniboxSuggester? _suggester;

    /// <summary>For search suggestions (opt-in) and filter lists only; pages never go through it.</summary>
    public static HttpClient Http { get; } = CreateHttp();

    public static DownloadCenter Downloads { get; } = new();

    /// <summary>Icons of sites visited in normal windows, for the new-tab page's top sites; cleared with history.</summary>
    public static BrowsePocket.Ui.SiteIcons Icons { get; } = new(Path.Combine(DataDirectory, "icons"));

    /// <summary>Forgets the saved site icons (they show where you've been, like history).</summary>
    public static void ClearIcons()
    {
        try
        {
            Icons.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Site icons not cleared: {e.Message}");
        }
    }

    /// <summary>Blocked ads and trackers, counted for the new-tab privacy dashboard (never from private windows).</summary>
    public static BrowsePocket.Blocking.PrivacyStats Stats { get; } = new(Path.Combine(DataDirectory, "privacy-stats.json"));

    /// <summary>Whether the engine started with extensions allowed; a different saved choice needs a restart.</summary>
    public static bool StartedExtensions { get; private set; }

    /// <summary>The proxy the engine started with; a different saved one needs a restart.</summary>
    public static ProxySettings StartedProxy { get; private set; } = new();

    /// <summary>The secure DNS choice this run's engine started with; a different saved one needs a restart.</summary>
    public static SecureDnsSettings StartedSecureDns { get; private set; } = new();

    /// <summary>Why the secure DNS choice couldn't be given to the engine, in words for Settings; null when it was.</summary>
    public static string? SecureDnsProblem { get; private set; }

    private static NewTabFeeds? _feeds;

    /// <summary>The new-tab page's weather and headlines (opt-in).</summary>
    public static NewTabFeeds Feeds => _feeds ??= new NewTabFeeds();

    private static BrowsePocket.Ai.AiAccount? _ai;

    /// <summary>The person's own OpenAI key and the calls made with it (FR-36); off until a key is saved.</summary>
    public static BrowsePocket.Ai.AiAccount Ai => _ai ??= new BrowsePocket.Ai.AiAccount(
        new JsonStore<BrowsePocket.Ai.AiSettings>(Path.Combine(DataDirectory, "ai.json")), new DpapiProtector(),
        new BrowsePocket.Ai.OpenAiClient(BrowsePocket.Ai.OpenAiClient.CreateHttpClient(), AiBaseUrl()));

    private static string AiBaseUrl()
    {
#if DEBUG
        // Debug builds can talk to a local test server instead of OpenAI (BP_AI_BASE_URL), so tests never use a real key.
        if (System.Environment.GetEnvironmentVariable("BP_AI_BASE_URL") is { Length: > 0 } custom) return custom.TrimEnd('/');
#endif
        return BrowsePocket.Ai.OpenAiClient.BaseUrl;
    }

    /// <summary>The normal profile, once a tab has created it: for clearing browsing data from Settings.</summary>
    public static CoreWebView2Profile? NormalProfile { get; set; }

    /// <summary>Raised on the UI thread after a setting changed, so open windows can follow it.</summary>
    public static event Action? SettingsChanged;

    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>The shared environment; created once, in the background, while the first window shows.</summary>
    public static Task<CoreWebView2Environment> Environment => _environment ??= CreateEnvironmentAsync();

    public static SearchEngine CurrentEngine => SearchEngine.Current(Data.SearchEngines.All(), Settings.SearchEngineId);

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BrowsePocket/0.7");
        return http;
    }

    public static void Start()
    {
        // A fresh install has no settings file; an update of an existing one never shows the welcome screens (they can be replayed from About).
        ShowIntro = !File.Exists(Path.Combine(DataDirectory, "settings.json"));
        Settings = SettingsStore.Load();
        if (Settings.IntroSeen) ShowIntro = false;
        StartedProxy = Settings.Proxy.Normalized();
        StartedSecureDns = (Settings.SecureDns ?? new SecureDnsSettings()).Normalized();
        StartedExtensions = Settings.ExtensionsEnabled;
        // BrowsePocket's own requests follow the proxy choice too; null keeps Windows' proxy settings.
        if (StartedProxy.CreateWebProxy() is { } proxy) HttpClient.DefaultProxy = proxy;
        Stats.Prune(DateOnly.FromDateTime(DateTime.Now));
#if DEBUG
        // Debug builds can seed a throw-away key (BP_AI_TEST_KEY) for tests against a local server.
        if (System.Environment.GetEnvironmentVariable("BP_AI_TEST_KEY") is { Length: > 0 } testKey) Ai.Save(testKey, "gpt-test");
#endif
        _ = Environment;
        _ = Data;
        _ = Task.Run(async () =>
        {
            await Blocker.LoadAsync(FilterList.Defaults);
            if (await new FilterUpdater(Http, Blocker).UpdateDueAsync(FilterList.Defaults))
                await Blocker.LoadAsync(FilterList.Defaults);
            Log($"Blocker ready: {Blocker.RuleCount} rules");
        });
    }

    /// <summary>Tells open windows to re-read what depends on settings (for example, the AI menu entries appear once a key is saved).</summary>
    public static void NotifySettingsChanged() => SettingsChanged?.Invoke();

    /// <summary>Changes and saves the settings. Blocking and HTTPS-only apply from the next request or navigation.</summary>
    public static void UpdateSettings(Func<Settings, Settings> change)
    {
        Settings = change(Settings);
        try
        {
            SettingsStore.Save(Settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Settings not saved: {e.Message}");
        }
        SettingsChanged?.Invoke();
    }

    /// <summary>Runs database work off the UI thread; failures are logged rather than crashing the app.</summary>
    public static Task Background(Action work) => Task.Run(() =>
    {
        try
        {
            work();
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            Log($"Background work failed: {e.Message}");
        }
    });

    private static async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            // Off by default (design doc 8.3), but enabled so the user can switch it on without a restart.
            EnableTrackingPrevention = true,
            AreBrowserExtensionsEnabled = StartedExtensions,
            // The proxy (Settings › Proxy) is read by the engine at start; an empty list keeps Windows' proxy settings.
            AdditionalBrowserArguments = string.Join(' ', StartedProxy.EngineArguments()),
        };
        var userData = Path.Combine(DataDirectory, "EBWebView");
        await ApplySecureDnsAsync(userData);
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, userData, options);
        environment.BrowserProcessExited += (_, e) =>
        {
            if (e.BrowserProcessExitKind != CoreWebView2BrowserProcessExitKind.Failed) return;
            var processId = e.BrowserProcessId;
            App.Current?.RunOnUi(() => App.Current?.RecoverBrowserProcess(processId));
        };
        // Windows updates the engine in the background; this process keeps running the old one until it restarts.
        environment.NewBrowserVersionAvailable += (_, _) => MarkEngineUpdateReady("a newer version was installed");
#if DEBUG
        if (System.Environment.GetEnvironmentVariable("BP_FAKE_ENGINE_UPDATE") == "1")
            _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => App.Current?.RunOnUi(() => MarkEngineUpdateReady("test")), TaskScheduler.Default);
#endif
        return environment;
    }

    /// <summary>
    /// Writes the secure DNS choice into the engine's state file before the engine starts. The engine of a run that has
    /// only just ended may still be closing (after a restart), and would write the file back, so it is waited for.
    /// </summary>
    private static async Task ApplySecureDnsAsync(string userData)
    {
        var folder = Path.Combine(userData, "EBWebView");
        var state = Path.Combine(folder, "Local State");
        var address = StartedSecureDns.Address();
        try
        {
            if (!EngineLocalState.NeedsChange(state, address)) return;
            var running = Path.Combine(folder, "lockfile");
            for (var i = 0; i < 25 && InUse(running); i++) await Task.Delay(200);
            if (InUse(running))
            {
                SecureDnsProblem = "The web engine was still running, so the secure DNS choice isn't in use yet. Close BrowsePocket, wait a few seconds and open it again.";
            }
            else
            {
                EngineLocalState.Apply(state, address);
                Log($"Secure DNS: {StartedSecureDns.Describe()}");
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            SecureDnsProblem = "The web engine's settings file couldn't be changed, so the secure DNS choice isn't in use.";
        }
        Log($"Secure DNS not applied: {SecureDnsProblem}");
    }

    /// <summary>True while another process holds the file open.</summary>
    private static bool InUse(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return File.Exists(path);
        }
    }

    /// <summary>The installed WebView2 Runtime's version, or null when it isn't installed.</summary>
    public static string? RuntimeVersion()
    {
#if DEBUG
        if (System.Environment.GetEnvironmentVariable("BP_FAKE_NO_RUNTIME") == "1") return null;
#endif
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString() is { Length: > 0 } version ? version : null;
        }
        catch (Exception e) when (e is FileNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log($"WebView2 runtime not found: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    /// <summary>True once Windows installed a newer engine than the one this process started with.</summary>
    public static bool EngineUpdateReady { get; private set; }

    /// <summary>Raised on the UI thread when a newer engine is waiting for a restart, so every window can say so.</summary>
    public static event Action? EngineUpdateAvailable;

    private static void MarkEngineUpdateReady(string reason)
    {
        if (EngineUpdateReady) return;
        EngineUpdateReady = true;
        Log($"Engine update ready: {reason}");
        EngineUpdateAvailable?.Invoke();
    }

    private static readonly Lock LogLock = new();

#if DEBUG
    private static readonly bool Logging = true;
#else
    // Release builds log only when asked (BP_LOG=1), for measuring a release build on a test PC.
    private static readonly bool Logging = System.Environment.GetEnvironmentVariable("BP_LOG") == "1";
#endif

    /// <summary>A local log for development and measurement only; it never leaves the PC.</summary>
    public static void Log(string message)
    {
        if (!Logging) return;
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.AppendAllText(Path.Combine(DataDirectory, "debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {message}{System.Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
