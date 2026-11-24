using System.Text.Json;

namespace BrowsePocket.Blocking;

/// <summary>One day's counts: blocked requests in all, by the site you were on and by the tracker's own site.</summary>
public sealed class PrivacyDay
{
    public int Total { get; set; }
    public Dictionary<string, int> Sites { get; set; } = [];
    public Dictionary<string, int> Trackers { get; set; } = [];
}

/// <summary>What the privacy dashboard shows for a period.</summary>
public sealed record PrivacySummary(
    int Blocked, long AllTime, long BytesSaved, IReadOnlyList<KeyValuePair<string, int>> TopTrackers,
    IReadOnlyList<KeyValuePair<string, int>> TopSites, IReadOnlyList<int> LastSevenDays, DateOnly? CountingSince);

/// <summary>
/// Counts of blocked ads and trackers for the new-tab privacy dashboard, kept only on this PC (privacy-stats.json).
/// Days are kept for <see cref="KeepDays"/> days, plus an all-time total. The names of the sites you were on and of the
/// trackers are like history, so they go when history is cleared; the totals (how many were blocked each day) name no
/// site, so they stay. Private windows never add to it.
/// </summary>
public sealed class PrivacyStats
{
    public const int KeepDays = 90;

    /// <summary>
    /// The size of a typical blocked request, for the "data saved" estimate. Tracker pixels are tiny, ad scripts and
    /// images large; 20 KB is a deliberately cautious middle.
    /// </summary>
    public const long EstimatedBytesPerRequest = 20 * 1024;

    private sealed class Store
    {
        public long AllTime { get; set; }
        public string? Since { get; set; }
        public SortedDictionary<string, PrivacyDay> Days { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string? _path;
    private readonly Lock _lock = new();
    private Store _store = new();
    private bool _dirty;

    /// <param name="path">The file to keep the counts in, or null to keep them in memory only (tests).</param>
    public PrivacyStats(string? path)
    {
        _path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            _store = JsonSerializer.Deserialize<Store>(File.ReadAllText(path), Options) ?? new Store();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _store = new Store();
        }
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static DateOnly Day(string key) => DateOnly.ParseExact(key, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One blocked request on <paramref name="site"/> to <paramref name="tracker"/> (both registrable domains).</summary>
    public void Record(DateOnly day, string site, string tracker)
    {
        lock (_lock)
        {
            var key = Key(day);
            if (!_store.Days.TryGetValue(key, out var counts)) _store.Days[key] = counts = new PrivacyDay();
            counts.Total++;
            if (site.Length > 0) counts.Sites[site] = counts.Sites.GetValueOrDefault(site) + 1;
            if (tracker.Length > 0) counts.Trackers[tracker] = counts.Trackers.GetValueOrDefault(tracker) + 1;
            _store.AllTime++;
            _store.Since ??= key;
            _dirty = true;
        }
    }

    /// <summary>The last <paramref name="days"/> days up to <paramref name="today"/>; 0 means every day kept.</summary>
    public PrivacySummary Summarize(DateOnly today, int days, int top = 5)
    {
        lock (_lock)
        {
            var from = days > 0 ? Key(today.AddDays(1 - days)) : "";
            var chosen = _store.Days.Where(d => string.CompareOrdinal(d.Key, from) >= 0 && string.CompareOrdinal(d.Key, Key(today)) <= 0).Select(d => d.Value).ToList();
            static List<KeyValuePair<string, int>> Top(IEnumerable<Dictionary<string, int>> maps, int n) =>
                maps.SelectMany(m => m).GroupBy(p => p.Key).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(p => p.Value)))
                    .OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(n).ToList();
            var blocked = chosen.Sum(d => d.Total);
            var week = Enumerable.Range(0, 7).Select(i => _store.Days.TryGetValue(Key(today.AddDays(i - 6)), out var d) ? d.Total : 0).ToList();
            return new PrivacySummary(blocked, _store.AllTime, blocked * EstimatedBytesPerRequest,
                Top(chosen.Select(d => d.Trackers), top), Top(chosen.Select(d => d.Sites), top), week,
                _store.Since is { } since ? Day(since) : null);
        }
    }

    /// <summary>
    /// Forgets the names of sites and trackers on the days from <paramref name="from"/> on (everything when null), as clearing
    /// history does, and keeps how many were blocked each day and in all. Returns how many days lost their names.
    /// </summary>
    public int ForgetNames(DateOnly? from)
    {
        lock (_lock)
        {
            var key = from == null ? "" : Key(from.Value);
            var changed = 0;
            foreach (var (day, counts) in _store.Days)
            {
                if (string.CompareOrdinal(day, key) < 0 || (counts.Sites.Count == 0 && counts.Trackers.Count == 0)) continue;
                counts.Sites.Clear();
                counts.Trackers.Clear();
                changed++;
            }
            if (changed > 0) _dirty = true;
            return changed;
        }
    }

    /// <summary>Forgets the days from <paramref name="from"/> on, with their totals, or everything when null (the "Reset the counts" button).</summary>
    public void Clear(DateOnly? from)
    {
        lock (_lock)
        {
            if (from == null)
            {
                _store = new Store();
            }
            else
            {
                var key = Key(from.Value);
                foreach (var day in _store.Days.Keys.Where(k => string.CompareOrdinal(k, key) >= 0).ToList())
                {
                    _store.AllTime = Math.Max(0, _store.AllTime - _store.Days[day].Total);
                    _store.Days.Remove(day);
                }
                if (_store.Days.Count == 0 && _store.AllTime == 0) _store.Since = null;
            }
            _dirty = true;
        }
    }

    /// <summary>Drops days older than <see cref="KeepDays"/>; the all-time total keeps counting them.</summary>
    public void Prune(DateOnly today)
    {
        lock (_lock)
        {
            var cutoff = Key(today.AddDays(-KeepDays));
            foreach (var day in _store.Days.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToList())
            {
                _store.Days.Remove(day);
                _dirty = true;
            }
        }
    }

    /// <summary>Writes the counts when they changed since the last save. Safe to call from any thread.</summary>
    public void SaveIfChanged()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty || _path == null) return;
            json = JsonSerializer.Serialize(_store, Options);
            _dirty = false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lock (_lock) _dirty = true; // try again next time
            throw;
        }
    }
}
