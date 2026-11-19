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

    public static JsonStore<Settings> SettingsStore { get; } = new(Path.Combine(DataDirectory, "settings.json"));

    public static Settings Settings { get; private set; } = new();

    private static BrowserData? _data;

    /// <summary>History, bookmarks, the reading list, site settings and downloads.</summary>
    public static BrowserData Data => _data ??= new BrowserData(Path.Combine(DataDirectory, "browsepocket.db"), Path.Combine(DataDirectory, "archives"));

    public static OmniboxSuggester Suggester => _suggester ??= new OmniboxSuggester(Data.History, Data.Bookmarks);
    private static OmniboxSuggester? _suggester;

    /// <summary>For search suggestions (opt-in) and filter lists only; pages never go through it.</summary>
    public static HttpClient Http { get; } = CreateHttp();

    public static DownloadCenter Downloads { get; } = new();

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
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BrowsePocket/0.2");
        return http;
    }

    public static void Start()
    {
        Settings = SettingsStore.Load();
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
            AreBrowserExtensionsEnabled = false,
        };
        return await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(DataDirectory, "EBWebView"), options);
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
