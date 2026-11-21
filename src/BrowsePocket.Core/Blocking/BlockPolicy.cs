using BrowsePocket.Browser;

namespace BrowsePocket.Blocking;

/// <summary>
/// What to do with a request the filter lists matched. WebView2 can't cancel a request, only answer it, so a
/// blocked request gets an empty "204 No Content" reply. For a tracker on another site that works like a network
/// error (the reply carries no permission for the page to read it, so the page's call fails). For the site's
/// <em>own</em> XHR/fetch call (its API, its session and player-logging endpoints) it is a fake success with an
/// empty body, which the site's code then trips over: Netflix reported "a sign-in problem" when its player-logging
/// call (<c>/msl/playapi/cadmium/logblob/</c>, which EasyPrivacy lists) was answered this way.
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
    /// True when the matched request should be answered with the empty reply; false when it should go through
    /// because faking an answer to the site's own data calls does more harm than the tracking it stops.
    /// Scripts, images, frames and other resources are always fine to drop, as are third-party calls.
    /// </summary>
    public static bool ShouldAnswerWithEmptyReply(ResourceType? type, string requestHost, string pageHost)
    {
        if (type is not ResourceType.Xhr) return true;
        return !Domains.SameSite(requestHost, pageHost);
    }
}
