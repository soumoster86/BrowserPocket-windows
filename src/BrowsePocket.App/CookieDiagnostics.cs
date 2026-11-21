#if DEBUG
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Web.WebView2.Core;

namespace BrowsePocket.App;

/// <summary>
/// A debug-build aid (BP_DIAG_COOKIES=1) for finding why a site such as Netflix says the session has expired: for
/// each data request (not images, scripts, styles, fonts or video chunks) to the chosen hosts it records which
/// cookies the browser attached or refused and the reason, from the DevTools Protocol's Network events. Only cookie
/// NAMES, flags and reasons are written, to diag-cookies.log in the data folder; cookie values, request bodies and
/// query strings are never recorded. The events arrive on the UI thread, so they only queue a line; a background
/// task does the file work, and the log stops after a fixed number of lines.
/// </summary>
public static class CookieDiagnostics
{
    private const int MaxLines = 6000;
    private static readonly string LogPath = Path.Combine(Engine.DataDirectory, "diag-cookies.log");
    private static readonly Channel<string> Lines = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private static int _queued;
    private static bool _writerStarted;
    private static readonly object StartGate = new();

    /// <summary>Resource types that never carry the session logic (and are most of the traffic).</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "Image", "Stylesheet", "Font", "Media", "Script", "TextTrack", "Manifest" };

    private static long _events;

    public static bool Enabled => System.Environment.GetEnvironmentVariable("BP_DIAG_COOKIES") == "1";

    /// <summary>Which listeners to attach (a bit set, default all): 1 = request sent, 2 = request extra info, 4 = response extra info, 8 = only turn the Network domain on.</summary>
    private static int Parts => int.TryParse(System.Environment.GetEnvironmentVariable("BP_DIAG_PARTS"), out var p) ? p : 7;

    private static bool Interesting(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Host.Contains("netflix", StringComparison.OrdinalIgnoreCase) || u.Host.Contains("nflx", StringComparison.OrdinalIgnoreCase))
        && !u.Host.Contains("nflxvideo", StringComparison.OrdinalIgnoreCase);

    public static void Attach(CoreWebView2 core)
    {
        if (!Enabled) return;
        StartWriter();
        StartHeartbeat();
        var requests = new Dictionary<string, string>();
        try
        {
            if ((Parts & 1) != 0) core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent").DevToolsProtocolEventReceived += (_, e) => Safely(() =>
            {
                Interlocked.Increment(ref _events);
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var root = doc.RootElement;
                var request = root.GetProperty("request");
                var url = request.GetProperty("url").GetString() ?? "";
                if (!Interesting(url)) return;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                if (Skipped.Contains(type)) return;
                var id = root.GetProperty("requestId").GetString() ?? "";
                var what = $"{request.GetProperty("method").GetString()} {type} {Strip(url)}";
                lock (requests) requests[id] = what;
                Write($"REQUEST {id} {what}");
            });
            if ((Parts & 2) != 0) core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSentExtraInfo").DevToolsProtocolEventReceived += (_, e) => Safely(() =>
            {
                Interlocked.Increment(ref _events);
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var root = doc.RootElement;
                var id = root.GetProperty("requestId").GetString() ?? "";
                if (!Known(requests, id, out var what)) return;
                var attached = new List<string>();
                var refused = new List<string>();
                if (root.TryGetProperty("associatedCookies", out var cookies))
                {
                    foreach (var item in cookies.EnumerateArray())
                    {
                        var cookie = item.GetProperty("cookie");
                        var flags = $"{(cookie.TryGetProperty("sameSite", out var ss) ? ss.GetString() : "-")}{(cookie.GetProperty("secure").GetBoolean() ? ",Secure" : "")}{(cookie.GetProperty("httpOnly").GetBoolean() ? ",HttpOnly" : "")}@{cookie.GetProperty("domain").GetString()}";
                        var reasons = item.GetProperty("blockedReasons").EnumerateArray().Select(r => r.GetString()).ToList();
                        var name = cookie.GetProperty("name").GetString();
                        if (reasons.Count == 0) attached.Add($"{name}({flags})");
                        else refused.Add($"{name}({flags}) BLOCKED[{string.Join("|", reasons)}]");
                    }
                }
                // Names only, from the Cookie header the network stack actually sent.
                var sent = "";
                if (root.TryGetProperty("headers", out var headers) && headers.TryGetProperty("Cookie", out var cookieHeader))
                    sent = string.Join(",", (cookieHeader.GetString() ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(c => c.Split('=')[0]));
                Write($"  COOKIES {id} {what} | attached: {string.Join(", ", attached)} | refused: {string.Join(", ", refused)} | Cookie header names: {sent}");
            });
            if ((Parts & 4) != 0) core.GetDevToolsProtocolEventReceiver("Network.responseReceivedExtraInfo").DevToolsProtocolEventReceived += (_, e) => Safely(() =>
            {
                Interlocked.Increment(ref _events);
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var root = doc.RootElement;
                var id = root.GetProperty("requestId").GetString() ?? "";
                if (!Known(requests, id, out var what)) return;
                var refused = new List<string>();
                if (root.TryGetProperty("blockedCookies", out var blocked))
                {
                    foreach (var item in blocked.EnumerateArray())
                    {
                        var line = item.GetProperty("cookieLine").GetString() ?? "";
                        var reasons = item.GetProperty("blockedReasons").EnumerateArray().Select(r => r.GetString());
                        refused.Add($"{line.Split('=')[0]} BLOCKED[{string.Join("|", reasons)}]");
                    }
                }
                var status = root.TryGetProperty("statusCode", out var sc) ? sc.GetInt32() : 0;
                var setCookie = "";
                if (root.TryGetProperty("headers", out var headers))
                {
                    foreach (var h in headers.EnumerateObject().Where(h => h.Name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase)))
                        setCookie = string.Join(",", (h.Value.GetString() ?? "").Split('\n').Select(l => l.Split('=')[0]));
                }
                Write($"  RESPONSE {id} {what} status={status} | Set-Cookie names: {setCookie} | refused: {string.Join(", ", refused)}");
            });
            // Fire and forget: the page must never wait on the diagnostics.
            _ = core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            Write("diagnostics attached");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Write($"diagnostics failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>An event handler that can't fail the app: whatever goes wrong with one event is dropped.</summary>
    private static void Safely(Action work)
    {
        try
        {
            work();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
        }
    }

    private static bool Known(Dictionary<string, string> requests, string id, out string what)
    {
        lock (requests) return requests.TryGetValue(id, out what!);
    }

    /// <summary>The address without its query or fragment, which can carry tokens.</summary>
    private static string Strip(string url) => url.Split('?', '#')[0];

    private static void Write(string line)
    {
        if (Interlocked.Increment(ref _queued) > MaxLines) return;
        Lines.Writer.TryWrite($"{DateTime.Now:HH:mm:ss.fff} {line}");
    }

    /// <summary>A line every few seconds saying how many protocol events have arrived, so a silent log can be told from a silent page.</summary>
    private static void StartHeartbeat()
    {
        _ = Task.Run(async () =>
        {
            long last = -1;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                var now = Interlocked.Read(ref _events);
                if (now != last) Write($"[heartbeat] protocol events so far: {now}");
                last = now;
            }
        });
    }

    private static void StartWriter()
    {
        lock (StartGate)
        {
            if (_writerStarted) return;
            _writerStarted = true;
        }
        _ = Task.Run(async () =>
        {
            var batch = new List<string>();
            while (await Lines.Reader.WaitToReadAsync())
            {
                batch.Clear();
                while (batch.Count < 500 && Lines.Reader.TryRead(out var line)) batch.Add(line);
                try
                {
                    File.AppendAllLines(LogPath, batch);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
                await Task.Delay(250);
            }
        });
    }
}
#endif
