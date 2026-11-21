namespace BrowsePocket.Browser;

/// <summary>
/// Which protected-video (DRM) systems pages are offered.
///
/// Inside an app, the WebView2 engine says PlayReady is available but cannot start it ("Failed to initialize CDM"),
/// while Widevine works. Netflix and Prime Video see an Edge browser that offers PlayReady, pick it, and fail
/// (Netflix E100, "session expired", or an endless spinner). Hiding PlayReady makes them use Widevine, as they do in Chrome.
/// </summary>
public static class MediaDrm
{
    /// <summary>The key-system names that are hidden from pages.</summary>
    public const string HiddenPrefix = "com.microsoft.playready";

    /// <summary>True when a page asking for this key system should be told it isn't available.</summary>
    public static bool IsHidden(string? keySystem) =>
        keySystem != null && keySystem.Trim().StartsWith(HiddenPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs in every page and frame before the page's own scripts: refuses PlayReady, passes everything else on.</summary>
    public const string PageScript = """
        (() => {
          const nav = Navigator.prototype;
          const original = nav.requestMediaKeySystemAccess;
          if (typeof original !== 'function') return;
          const wrapped = {
            requestMediaKeySystemAccess(keySystem, configs) {
              if (String(keySystem).trim().toLowerCase().startsWith('com.microsoft.playready')) {
                return Promise.reject(new DOMException('Unsupported keySystem or supportedConfigurations.', 'NotSupportedError'));
              }
              return original.call(this, keySystem, configs);
            }
          }.requestMediaKeySystemAccess;
          Object.defineProperty(nav, 'requestMediaKeySystemAccess', { value: wrapped, writable: true, configurable: true, enumerable: true });
        })();
        """;
}
