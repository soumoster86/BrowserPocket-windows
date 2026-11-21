namespace BrowsePocket.Browser;

/// <summary>
/// WebView2 reports a bad certificate for every request a page makes, not just for the page itself. BrowsePocket
/// never proceeds past a bad certificate, but only the page's own address earns the full-page "isn't trusted"
/// error: a hidden background request to another server fails quietly, as in other browsers. (Netflix calls
/// privatecrosspartner.tls.prod.netflix.net, which uses a private certificate and fails everywhere; showing an
/// error for it replaced the whole Netflix page.)
/// </summary>
public static class CertificatePolicy
{
    /// <summary>
    /// True when <paramref name="requestUri"/> is the page being loaded or shown (the address being navigated to,
    /// or the one on screen), ignoring any #fragment: only then does the failure become the error page.
    /// </summary>
    public static bool IsThePageItself(string? requestUri, params string?[] pageUris)
    {
        if (string.IsNullOrEmpty(requestUri)) return false;
        var request = WithoutFragment(requestUri);
        return pageUris.Any(p => !string.IsNullOrEmpty(p) && string.Equals(WithoutFragment(p), request, StringComparison.OrdinalIgnoreCase));
    }

    private static string WithoutFragment(string uri)
    {
        var hash = uri.IndexOf('#');
        return hash < 0 ? uri : uri[..hash];
    }
}
