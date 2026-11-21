namespace BrowsePocket.Browser;

/// <summary>
/// Streaming sites whose protected (DRM) video doesn't play in BrowsePocket, and the way to hand a page to Edge.
///
/// They only license video to browsers they approve. In BrowsePocket's WebView2 engine, Widevine licences are refused
/// (Prime Video answers 403, Netflix shows E100) and PlayReady doesn't start, while the same account plays in Chrome
/// and Edge. Nothing an app can change fixes that, so these sites get a one-click "Open in Microsoft Edge".
/// </summary>
public static class ProtectedVideo
{
    private static readonly (string Domain, string Name)[] Sites =
    [
        ("netflix.com", "Netflix"),
        ("primevideo.com", "Prime Video"),
        ("disneyplus.com", "Disney+"),
        ("hotstar.com", "JioHotstar"),
        ("jiohotstar.com", "JioHotstar"),
        ("hulu.com", "Hulu"),
        ("max.com", "Max"),
        ("peacocktv.com", "Peacock"),
        ("paramountplus.com", "Paramount+"),
        ("tv.apple.com", "Apple TV"),
        ("sonyliv.com", "Sony LIV"),
        ("zee5.com", "ZEE5"),
    ];

    /// <summary>The service's name when the page is one of these sites, otherwise null.</summary>
    public static string? SiteName(string url)
    {
        if (!Urls.IsWeb(url)) return null;
        var host = Urls.Host(url).ToLowerInvariant().TrimEnd('.');
        foreach (var (domain, name) in Sites)
        {
            if (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal)) return name;
        }
        return null;
    }

    /// <summary>The link that opens this page in Microsoft Edge, or null for anything but a web page.</summary>
    public static string? EdgeUri(string url) => Urls.IsWeb(url) ? "microsoft-edge:" + url : null;
}
