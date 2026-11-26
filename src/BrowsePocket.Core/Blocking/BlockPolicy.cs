using BrowsePocket.Browser;

namespace BrowsePocket.Blocking;

/// <summary>
/// Compatibility exceptions for matched requests that break when WebView2 supplies an empty 204 response.
/// </summary>
public static class BlockPolicy
{
    /// <summary>
    /// The kind of resource to judge a request as. A CORS preflight (an OPTIONS request the browser sends before a
    /// cross-origin XHR/fetch) is judged as the XHR it belongs to: letting the call through but faking the preflight
    /// fails the call anyway, and sites such as Netflix then retry in a tight loop.
    /// </summary>
    public static ResourceType? EffectiveType(string method, ResourceType? type) =>
        method.Equals("OPTIONS", StringComparison.OrdinalIgnoreCase) ? ResourceType.Xhr : type;

    /// <summary>
    /// Netflix expects a real response from its player-log endpoint, including when it preflights the request.
    /// </summary>
    public static bool ShouldAnswerWithEmptyReply(ResourceType? type, string requestUrl, string pageHost)
    {
        if (type is not ResourceType.Xhr || !Uri.TryCreate(requestUrl, UriKind.Absolute, out var request)
            || request.Scheme != Uri.UriSchemeHttps || !request.IsDefaultPort
            || !request.AbsolutePath.Equals("/msl/playapi/cadmium/logblob/", StringComparison.Ordinal))
            return true;
        return Domains.Registrable(pageHost) != "netflix.com" || Domains.Registrable(request.IdnHost) != "netflix.com";
    }
}
