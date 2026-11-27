using BrowsePocket.Data;
using System.Text;
using System.Text.Json;
using BrowsePocket.Feeds;

namespace BrowsePocket.App;

/// <summary>
/// The weather and headlines on the new-tab page (opt-in; both off until chosen in Settings). Requests go from
/// this PC straight to Open-Meteo and to the news feeds the person picked: no account, no cookies, no referrer,
/// and nothing about what they browse. Results are kept for 30 minutes and saved to a cache file so the page
/// can show them straight away, even offline.
/// </summary>
public sealed class NewTabFeeds
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);
    private const int MaxBytes = 3_000_000;
    private const int NewsTotal = 12;
    private const int NewsPerSource = 4;

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 3,
            AutomaticDecompression = System.Net.DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BrowsePocket/0.7");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.9, application/json;q=0.9, */*;q=0.5");
        return http;
    }

    private sealed class Cache
    {
        public string WeatherKey { get; set; } = "";
        public string WeatherJson { get; set; } = "";
        public DateTimeOffset WeatherAt { get; set; }
        public string NewsKey { get; set; } = "";
        public List<NewsItem> News { get; set; } = [];
        public DateTimeOffset NewsAt { get; set; }
        public string RatesJson { get; set; } = "";
        public DateTimeOffset RatesAt { get; set; }
    }

    private readonly string _cachePath = Path.Combine(Engine.DataDirectory, "cache", "newtab.json");
    private Cache _cache = new();
    private bool _loaded;
    private bool _busy;

    public Forecast? Weather { get; private set; }
    public string WeatherUnitsKey { get; private set; } = "";
    public IReadOnlyList<NewsItem> News { get; private set; } = [];
    public string? WeatherProblem { get; private set; }
    public string? NewsProblem { get; private set; }

    /// <summary>The ECB's latest rates for the currency converter, and what went wrong fetching them.</summary>
    public BrowsePocket.Home.ExchangeRates? Rates { get; private set; }
    public string? RatesProblem { get; private set; }

    /// <summary>The ECB publishes once each working day, so rates are asked for at most every 6 hours.</summary>
    public static readonly TimeSpan RatesMaxAge = TimeSpan.FromHours(6);
    public bool Loading { get; private set; }

    /// <summary>Raised on the UI thread when something new is ready to show.</summary>
    public event Action? Changed;

    private static string WeatherKey(Settings s) =>
        s.WeatherPlace == null ? "" : $"{s.WeatherPlace.Latitude:0.####},{s.WeatherPlace.Longitude:0.####},{(s.WeatherFahrenheit ? "F" : "C")}";

    private static string NewsKey(Settings s) => string.Join('|', NewsSources.Effective(s.NewsFeeds));

    private void LoadCache()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(_cachePath)) _cache = JsonSerializer.Deserialize<Cache>(File.ReadAllText(_cachePath)) ?? new Cache();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _cache = new Cache();
        }
        var s = Engine.Settings;
        if (s.ShowWeather && _cache.WeatherKey == WeatherKey(s) && OpenMeteo.ParseForecast(_cache.WeatherJson) is { } forecast)
        {
            Weather = forecast;
            WeatherUnitsKey = _cache.WeatherKey;
        }
        if (s.ShowNews && _cache.NewsKey == NewsKey(s)) News = _cache.News;
        if (s.ShowCurrency) Rates = BrowsePocket.Home.ExchangeRates.Parse(_cache.RatesJson);
    }

    private void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Feed cache not saved: {e.Message}");
        }
    }

    /// <summary>Forgets what was loaded, for when the person turns a feature off, so nothing stale shows if it comes back.</summary>
    public void Forget(bool weather, bool news)
    {
        if (weather)
        {
            Weather = null;
            _cache.WeatherJson = "";
            _cache.WeatherKey = "";
        }
        if (news)
        {
            News = [];
            _cache.News = [];
            _cache.NewsKey = "";
        }
        SaveCache();
    }

    /// <summary>What the cache already holds, to draw at once before any request finishes.</summary>
    public void LoadFromCache() => LoadCache();

    /// <summary>Asks again for anything that is switched on and older than 30 minutes (or all of it when <paramref name="force"/>).</summary>
    public async Task RefreshAsync(bool force)
    {
        LoadCache();
        if (_busy) return;
        var s = Engine.Settings;
        var needWeather = s.ShowWeather && s.WeatherPlace != null && (force || _cache.WeatherKey != WeatherKey(s) || DateTimeOffset.UtcNow - _cache.WeatherAt > MaxAge);
        var needNews = s.ShowNews && (force || _cache.NewsKey != NewsKey(s) || DateTimeOffset.UtcNow - _cache.NewsAt > MaxAge);
        var needRates = s.ShowCurrency && (Rates == null || DateTimeOffset.UtcNow - _cache.RatesAt > RatesMaxAge);
        if (!needWeather && !needNews && !needRates) return;
        _busy = true;
        Loading = true;
        Changed?.Invoke();
        try
        {
            await Task.WhenAll(needWeather ? LoadWeatherAsync(s) : Task.CompletedTask, needNews ? LoadNewsAsync(s) : Task.CompletedTask,
                needRates ? LoadRatesAsync() : Task.CompletedTask);
            SaveCache();
        }
        finally
        {
            _busy = false;
            Loading = false;
            Changed?.Invoke();
        }
    }

    private async Task LoadWeatherAsync(Settings s)
    {
        try
        {
            var json = await GetTextAsync(OpenMeteo.ForecastUrl(s.WeatherPlace!, s.WeatherFahrenheit));
            var forecast = OpenMeteo.ParseForecast(json) ?? throw new InvalidDataException("not a forecast");
            Weather = forecast;
            WeatherProblem = null;
            _cache.WeatherKey = WeatherKey(s);
            _cache.WeatherJson = json;
            _cache.WeatherAt = DateTimeOffset.UtcNow;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            Engine.Log($"Weather not loaded: {e.GetType().Name}: {e.Message}");
            WeatherProblem = Weather == null ? "Couldn't load the weather. Check your connection." : "Couldn't refresh the weather; showing the last forecast.";
        }
    }

    private async Task LoadRatesAsync()
    {
        try
        {
            var json = await GetTextAsync(BrowsePocket.Home.ExchangeRates.Url);
            Rates = BrowsePocket.Home.ExchangeRates.Parse(json) ?? throw new InvalidDataException("not exchange rates");
            RatesProblem = null;
            _cache.RatesJson = json;
            _cache.RatesAt = DateTimeOffset.UtcNow;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            Engine.Log($"Exchange rates not loaded: {e.GetType().Name}: {e.Message}");
            RatesProblem = Rates == null ? "Couldn't load exchange rates. Check your connection." : "Couldn't refresh the rates; showing the last ones.";
        }
    }

    private async Task LoadNewsAsync(Settings s)
    {
        var feeds = NewsSources.Effective(s.NewsFeeds);
        var results = await Task.WhenAll(feeds.Select(async url =>
        {
            try
            {
                return FeedParser.Parse(await GetTextAsync(url), NewsSources.NameFor(url));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
            {
                Engine.Log($"Feed not loaded ({Browser.Urls.DisplayHost(url)}): {e.GetType().Name}: {e.Message}");
                return (IReadOnlyList<NewsItem>)[];
            }
        }));
        var combined = NewsMerge.Combine(results, NewsTotal, feeds.Count == 1 ? NewsTotal : NewsPerSource);
        if (combined.Count == 0)
        {
            NewsProblem = News.Count == 0 ? "Couldn't load headlines. Check your connection or the sources in Settings." : "Couldn't refresh the headlines; showing the last ones.";
            return;
        }
        News = combined;
        NewsProblem = null;
        _cache.NewsKey = NewsKey(s);
        _cache.News = [.. combined];
        _cache.NewsAt = DateTimeOffset.UtcNow;
    }

    /// <summary>Looks a city up by name (Settings › New tab page). Only what was typed is sent.</summary>
    public async Task<IReadOnlyList<WeatherPlace>> SearchPlacesAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 80) return [];
        try
        {
            return OpenMeteo.ParsePlaces(await GetTextAsync(OpenMeteo.GeocodeUrl(query)));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
        {
            Engine.Log($"Place search failed: {e.GetType().Name}: {e.Message}");
            throw new InvalidDataException("Couldn't search for places. Check your connection.");
        }
    }

    /// <summary>One bounded GET over https. Redirects are followed (at most three) but must end on https too.</summary>
    private static async Task<string> GetTextAsync(string url)
    {
        var mock = false;
#if DEBUG
        // Debug builds can send every request to a local test server (BP_FEEDS_MOCK=http://localhost:8777), keeping the path.
        if (System.Environment.GetEnvironmentVariable("BP_FEEDS_MOCK") is { Length: > 0 } mockBase)
        {
            url = mockBase.TrimEnd('/') + new Uri(url).PathAndQuery;
            mock = true;
        }
#endif
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (!mock && response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("not https");
        if (response.Content.Headers.ContentLength > MaxBytes) throw new InvalidDataException("too large");
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var buffer = new MemoryStream();
        var chunk = new byte[32 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes) throw new InvalidDataException("too large");
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync();
    }
}
