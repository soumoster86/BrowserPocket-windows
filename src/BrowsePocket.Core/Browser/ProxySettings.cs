using System.Text.RegularExpressions;

namespace BrowsePocket.Browser;

/// <summary>
/// How BrowsePocket reaches the web (Settings › Proxy). SYSTEM follows Windows' proxy settings, as every app does by
/// default; NONE connects directly; MANUAL uses one proxy server; PAC uses a proxy auto-config script.
///
/// The web engine reads it once, when it starts (as command-line switches of the engine), so a change needs a restart.
/// BrowsePocket's own requests (filter lists, weather, news, AI) follow the same choice, except that with a PAC script
/// they use Windows' proxy settings.
/// </summary>
public sealed record ProxySettings
{
    public string Mode { get; init; } = "SYSTEM";

    /// <summary>MANUAL: http, https or socks5.</summary>
    public string Scheme { get; init; } = "http";

    /// <summary>MANUAL: host name or IP address.</summary>
    public string Host { get; init; } = "";

    /// <summary>MANUAL: 1–65535.</summary>
    public int Port { get; init; } = 8080;

    /// <summary>MANUAL: addresses that skip the proxy, separated by semicolons or commas (for example "*.local; 192.168.*").</summary>
    public string Bypass { get; init; } = "";

    /// <summary>PAC: the address of the auto-config script (http or https).</summary>
    public string PacUrl { get; init; } = "";

    public static readonly IReadOnlyList<string> Modes = ["SYSTEM", "NONE", "MANUAL", "PAC"];
    public static readonly IReadOnlyList<string> Schemes = ["http", "https", "socks5"];

    /// <summary>A setting with anything unknown replaced, so a hand-edited or newer file can't break start-up.</summary>
    public ProxySettings Normalized() => this with
    {
        Mode = Modes.Contains(Mode.ToUpperInvariant()) ? Mode.ToUpperInvariant() : "SYSTEM",
        Scheme = Schemes.Contains(Scheme.ToLowerInvariant()) ? Scheme.ToLowerInvariant() : "http",
        Host = Host.Trim(),
        Bypass = Bypass.Trim(),
        PacUrl = PacUrl.Trim(),
    };

    private static readonly Regex HostPattern = new(@"^(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$|^\d{1,3}(?:\.\d{1,3}){3}$|^\[[0-9A-Fa-f:]+\]$", RegexOptions.CultureInvariant);
    private static readonly Regex BypassPattern = new(@"^[A-Za-z0-9.*\-:\[\]/<>]+$", RegexOptions.CultureInvariant);

    /// <summary>What is wrong with the setting, in words for the settings page; null when it can be used.</summary>
    public string? Problem()
    {
        var p = Normalized();
        switch (p.Mode)
        {
            case "MANUAL":
                if (p.Host.Length == 0) return "Enter the proxy server's name or address.";
                if (!HostPattern.IsMatch(p.Host)) return "The server name can only have letters, digits, dots and dashes (or be an IP address).";
                if (p.Port is < 1 or > 65535) return "The port is a number from 1 to 65535.";
                if (BypassEntries(p.Bypass).Any(e => !BypassPattern.IsMatch(e))) return "An address to skip has characters a proxy rule can't have.";
                return null;
            case "PAC":
                if (!Uri.TryCreate(p.PacUrl, UriKind.Absolute, out var pac) || pac.Scheme is not ("http" or "https"))
                    return "Enter the full address of the script, starting with http:// or https://.";
                return null;
            default:
                return null;
        }
    }

    private static IEnumerable<string> BypassEntries(string bypass) =>
        bypass.Split([';', ',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The engine switches for this setting, or an empty list for SYSTEM (or a setting with a problem, which falls back
    /// to Windows' proxy rather than leaving the browser unable to connect).
    /// </summary>
    public IReadOnlyList<string> EngineArguments()
    {
        var p = Normalized();
        if (p.Problem() != null) return [];
        return p.Mode switch
        {
            "NONE" => ["--no-proxy-server"],
            "MANUAL" => BypassEntries(p.Bypass).ToList() is { Count: > 0 } skip
                ? [$"--proxy-server={p.Scheme}://{p.Host}:{p.Port}", $"--proxy-bypass-list={string.Join(';', skip)}"]
                : [$"--proxy-server={p.Scheme}://{p.Host}:{p.Port}"],
            "PAC" => [$"--proxy-pac-url={new Uri(p.PacUrl).AbsoluteUri}"],
            _ => [],
        };
    }

    /// <summary>
    /// The proxy for BrowsePocket's own requests (weather, news, filter lists, AI), or null to keep Windows' proxy.
    /// A PAC script is left to Windows too: .NET can't run one, and Windows' own setting is the closest match.
    /// </summary>
    public System.Net.IWebProxy? CreateWebProxy()
    {
        var p = Normalized();
        if (p.Problem() != null) return null;
        return p.Mode switch
        {
            "NONE" => new System.Net.WebProxy(),
            "MANUAL" => new System.Net.WebProxy(new Uri($"{p.Scheme}://{p.Host}:{p.Port}"))
            {
                BypassProxyOnLocal = false,
                // WebProxy matches regular expressions against "scheme://host[:port]"; a proxy rule's * means "any characters".
                BypassList = BypassEntries(p.Bypass).Select(e => @"^(?:[a-z][a-z0-9+.\-]*://)?" + Regex.Escape(e).Replace(@"\*", ".*") + @"(?::\d+)?$").ToArray(),
            },
            _ => null,
        };
    }

    /// <summary>A short description for the settings page and the About page.</summary>
    public string Describe()
    {
        var p = Normalized();
        return p.Mode switch
        {
            "NONE" => "No proxy: BrowsePocket connects directly",
            "MANUAL" when p.Problem() == null => $"Proxy server {p.Scheme}://{p.Host}:{p.Port}",
            "PAC" when p.Problem() == null => "Automatic configuration script " + p.PacUrl,
            "MANUAL" or "PAC" => "Windows' proxy settings (the saved proxy isn't complete)",
            _ => "Windows' proxy settings",
        };
    }
}
