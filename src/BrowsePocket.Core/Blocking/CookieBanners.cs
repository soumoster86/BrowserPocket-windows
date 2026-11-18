using System.Text;

namespace BrowsePocket.Blocking;

/// <summary>
/// Hides cookie-consent pop-ups (FR-14) from the consent platforms most sites use. It only hides
/// them: nothing is clicked or accepted, so under the GDPR the site has no consent to track.
/// The same selectors as the Android app.
/// </summary>
public static class CookieBanners
{
    /// <summary>Elements the consent platforms add to the page.</summary>
    public static readonly IReadOnlyList<string> Selectors =
    [
        // OneTrust
        "#onetrust-consent-sdk", "#onetrust-banner-sdk", ".onetrust-pc-dark-filter",
        // Cookiebot
        "#CybotCookiebotDialog", "#CybotCookiebotDialogBodyUnderlay",
        // Quantcast Choice
        ".qc-cmp2-container", "#qc-cmp2-container",
        // Didomi
        "#didomi-host",
        // Usercentrics
        "#usercentrics-root", "#usercentrics-cmp-ui",
        // TrustArc
        "#truste-consent-track", "#consent_blackbar", ".truste_overlay", ".truste_box_overlay",
        // consentmanager.net
        "#cmpbox", "#cmpbox2", ".cmpboxBG",
        // CookieYes
        ".cky-consent-container", ".cky-overlay",
        // Complianz
        "#cmplz-cookiebanner-container",
        // Osano and the cookieconsent library it grew from
        ".osano-cm-window", ".cc-window.cc-banner", ".cc-window.cc-floating",
        // iubenda
        "#iubenda-cs-banner",
        // Termly
        "#termly-code-snippet-support",
        // Klaro
        ".klaro .cookie-notice", ".klaro .cookie-modal",
        // Borlabs Cookie
        "#BorlabsCookieBox",
        // Cookie Notice, CookieLawInfo, GDPR Cookie Compliance (WordPress plug-ins)
        "#cookie-notice", "#cookie-law-info-bar", ".cli-modal-backdrop", "#moove_gdpr_cookie_info_bar",
        // Google Funding Choices
        ".fc-consent-root",
        // Sourcepoint
        "div[id^=\"sp_message_container_\"]",
        // HubSpot
        "#hs-eu-cookie-confirmation",
        // Axeptio
        "#axeptio_overlay",
        // tarteaucitron
        "#tarteaucitronRoot",
        // Evidon / Crownpeak
        "#_evidon_banner", ".evidon-banner",
        // CookieScript
        "#cookiescript_injected",
    ];

    /// <summary>Classes vendors put on the page to stop it scrolling under their pop-up.</summary>
    private static readonly string[] ScrollLocks =
    [
        "body.didomi-popup-open", "html.sp-message-open", "body.qc-cmp-ui-showing",
        "body.cmp-open", "body.cky-modal-open", "body.osano-cm-scroll-lock", "html.with-featherlight",
    ];

    /// <summary>Pop-ups that lock scrolling without a class of their own: free the page while they are there.</summary>
    private static readonly string[] LockingPopups =
    [
        ".onetrust-pc-dark-filter", "#CybotCookiebotDialog", ".qc-cmp2-container", "div[id^=\"sp_message_container_\"]",
        ".fc-consent-root", "#usercentrics-root", "#cmpbox", ".cky-overlay",
    ];

    public static readonly string Css = BuildCss();

    private static string BuildCss()
    {
        var sb = new StringBuilder();
        // One rule per selector, so a selector the engine does not understand cannot void the rest.
        foreach (var s in Selectors) sb.Append(s).Append("{display:none!important}");
        foreach (var s in ScrollLocks) sb.Append(s).Append("{overflow:auto!important}");
        var popups = string.Join(",", LockingPopups);
        sb.Append("html:has(").Append(popups).Append("),body:has(").Append(popups).Append("){overflow:auto!important}");
        return sb.ToString();
    }
}
