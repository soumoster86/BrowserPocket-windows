// Measures the content blocker against the design's targets (NFR-04): index load at most 300 ms,
// lookup at most 0.1 ms median. Uses the EasyList and EasyPrivacy files BrowsePocket downloaded.
//   dotnet run -c Release --project tools/BlockerBench [filters folder]
using System.Diagnostics;

using BrowsePocket.Blocking;

var folder = args.Length > 0 ? args[0]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrowsePocket", "filters");
var lists = Directory.GetFiles(folder, "*.txt").OrderBy(f => f).ToList();
if (lists.Count == 0)
{
    Console.WriteLine($"No filter lists in {folder}. Run BrowsePocket once so it downloads them.");
    return 1;
}

// ---- Load: the app's own ContentBlocker.LoadAsync, with lists stored as 1.txt, 2.txt -----------------
var memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
var loadTimes = new List<double>();
var blocker = new ContentBlocker(folder);
for (var run = 0; run < 5; run++)
{
    var watch = Stopwatch.StartNew();
    await blocker.LoadAsync(FilterList.Defaults);
    loadTimes.Add(watch.Elapsed.TotalMilliseconds);
    // Drop the previous index's garbage between runs, as a real start-up has none.
    GC.Collect();
}
var index = blocker.Index;
var memoryAfter = GC.GetTotalMemory(forceFullCollection: true);
Console.WriteLine($"Lists: {string.Join(", ", lists.Select(Path.GetFileName))} ({lists.Sum(f => new FileInfo(f).Length) / 1024:N0} KB)");
Console.WriteLine($"Rules: {index.NetworkRuleCount:N0} network, {index.CosmeticRuleCount:N0} cosmetic");
Console.WriteLine($"Load:  first {loadTimes[0]:N0} ms, warm median {Median(loadTimes.Skip(1).ToList()):N0} ms (target 300 ms, off the UI thread)");
Console.WriteLine($"Index memory: about {(memoryAfter - memoryBefore) / (1024.0 * 1024):N1} MB");

// ---- Lookups: a mix shaped like real pages ---------------------------------------------------------
// Real ad and tracker hosts from the lists themselves, and ordinary first- and third-party resources.
var adHosts = lists.SelectMany(File.ReadLines)
    .Where(l => l.StartsWith("||") && l.EndsWith("^") && !l.Contains('*') && !l.Contains('/') && !l.Contains('$'))
    .Select(l => l[2..^1]).Distinct().Take(400).ToArray();
string[] sites = ["news.example.com", "shop.example.co.uk", "video.example.org", "blog.example.net", "mail.example.dk", "docs.example.io"];
string[] cdnHosts = ["cdn.jsdelivr.net", "fonts.gstatic.com", "ajax.googleapis.com", "cdnjs.cloudflare.com", "images.example-cdn.com", "static.example.com"];
string[] paths = ["/assets/app.4f3a2b.js", "/css/main.css?v=12", "/img/photo-1920x1080.jpg", "/api/v2/articles?page=3&sort=new", "/fonts/inter.woff2",
    "/video/seg-00042.m4s", "/static/js/vendor.chunk.js", "/images/logo.svg", "/collect?v=1&tid=UA-1&cid=555", "/pixel.gif?event=view&id=9",
    "/ads/banner/300x250.png", "/tracking/beacon.js", "/widgets/share.js", "/wp-content/uploads/2026/11/header.webp", "/graphql?query=%7Bfeed%7D"];
ResourceType[] types = [ResourceType.Script, ResourceType.Image, ResourceType.Stylesheet, ResourceType.Xhr, ResourceType.Font, ResourceType.Media, ResourceType.Subdocument];

var random = new Random(42);
var requests = new List<(string Url, string Page, ResourceType Type)>();
for (var i = 0; i < 20_000; i++)
{
    var page = sites[random.Next(sites.Length)];
    var roll = random.Next(100);
    var host = roll < 45 ? page                                   // first-party resources
        : roll < 75 ? cdnHosts[random.Next(cdnHosts.Length)]       // CDNs and fonts
        : adHosts.Length > 0 ? adHosts[random.Next(adHosts.Length)] : "doubleclick.net"; // ad and tracker hosts
    var sub = random.Next(3) == 0 ? "www." : "";
    requests.Add(($"https://{sub}{host}{paths[random.Next(paths.Length)]}", page, types[random.Next(types.Length)]));
}

// Warm up the JIT and caches, then time each lookup on its own.
foreach (var r in requests.Take(2_000)) index.ShouldBlock(r.Url, r.Page, r.Type);
var times = new double[requests.Count];
var blocked = 0;
var tick = 1_000_000.0 / Stopwatch.Frequency; // microseconds per tick
for (var i = 0; i < requests.Count; i++)
{
    var r = requests[i];
    var start = Stopwatch.GetTimestamp();
    if (index.ShouldBlock(r.Url, r.Page, r.Type)) blocked++;
    times[i] = (Stopwatch.GetTimestamp() - start) * tick;
}
Array.Sort(times);
Console.WriteLine($"Lookups: {requests.Count:N0}, blocked {blocked:N0} ({100.0 * blocked / requests.Count:N0}%)");
Console.WriteLine($"Lookup:  median {times[times.Length / 2]:N1} µs, p90 {times[(int)(times.Length * 0.9)]:N1} µs, p99 {times[(int)(times.Length * 0.99)]:N1} µs, max {times[^1]:N0} µs (target median 100 µs)");

// Cosmetic CSS is built once per navigation.
var cssWatch = Stopwatch.StartNew();
var cssBytes = 0;
foreach (var site in sites) cssBytes += index.CosmeticCss(site)?.Length ?? 0;
Console.WriteLine($"Cosmetic CSS: {cssWatch.Elapsed.TotalMilliseconds / sites.Length:N2} ms per site, {cssBytes / sites.Length:N0} bytes on average");

var ok = Median(loadTimes.Skip(1).ToList()) <= 300 && times[times.Length / 2] <= 100;
Console.WriteLine(ok ? "Within the NFR-04 targets." : "OUTSIDE the NFR-04 targets.");
return ok ? 0 : 2;

static double Median(List<double> values)
{
    var sorted = values.OrderBy(v => v).ToList();
    return sorted[sorted.Count / 2];
}
