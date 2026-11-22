using BrowsePocket.Browser;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace BrowsePocket.App;

/// <summary>
/// Web notifications as Windows toasts (W-09). A site asks permission like for the camera (per site, remembered), and
/// the engine then hands each notification to <see cref="Show"/> instead of drawing its own Edge-branded toast. The
/// toast says which site it is from, carries the site's icon when one is saved, replaces an earlier one with the same
/// tag, and takes the person back to the page when clicked. Never from private windows; a site that floods is held back.
/// </summary>
public static class WebToasts
{
    private sealed record Live(CoreWebView2Notification Notification, WeakReference<BrowserTab> Tab, string Url, string Tag);

    private const string ArgumentKey = "web";
    private const string UrlKey = "url";

    private static readonly Dictionary<string, Live> Shown = [];
    private static readonly NotificationLimiter Limiter = new(() => DateTimeOffset.UtcNow);

    /// <summary>True once Windows accepted BrowsePocket's registration for toasts; without it sites aren't offered notifications.</summary>
    public static bool Available { get; private set; }

    public static void Register()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, args) => OnInvoked(args);
            AppNotificationManager.Default.Register();
            Available = true;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Engine.Log($"Toast registration failed: {e.Message}");
            Available = false;
        }
    }

    public static void Unregister()
    {
        if (!Available) return;
        try
        {
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Engine.Log($"Toast unregister: {e.Message}");
        }
    }

    /// <summary>Shows one site's notification. The caller has already taken it over from the engine (Handled = true).</summary>
    public static void Show(BrowserTab tab, string senderUri, CoreWebView2Notification notification)
    {
        if (!Available) return;
        var origin = Urls.Origin(senderUri);
        var host = Urls.DisplayHost(senderUri);
        if (origin.Length == 0) return;

        switch (Limiter.Check(origin))
        {
            case NotificationLimiter.Verdict.Dropped:
                return;
            case NotificationLimiter.Verdict.StartedHolding:
                tab.ShowNoteFromPage($"{host} is sending a lot of notifications. BrowsePocket is holding the rest back for a minute.");
                return;
        }

        var title = WebNotifications.Clean(notification.Title, WebNotifications.MaxTitle);
        var body = WebNotifications.Clean(notification.Body, WebNotifications.MaxBody);
        if (title.Length == 0) title = host;
        var tag = WebNotifications.TagFor(origin, notification.Tag);
        var id = Guid.NewGuid().ToString("N");

        try
        {
            var builder = new AppNotificationBuilder()
                .AddArgument(ArgumentKey, id)
                .AddArgument(UrlKey, senderUri)
                .AddText(title);
            if (body.Length > 0) builder.AddText(body);
            builder.AddText("from " + host);
            if (Engine.Icons.PathFor(Urls.Host(senderUri)) is { } icon) builder.SetAppLogoOverride(new Uri(icon), AppNotificationImageCrop.Default);
            if (notification.IsSilent) builder.MuteAudio();
            var toast = builder.BuildNotification();
            toast.Tag = tag;
            toast.Group = "web";
            lock (Shown) Shown[id] = new Live(notification, new WeakReference<BrowserTab>(tab), senderUri, tag);
            AppNotificationManager.Default.Show(toast);
            notification.ReportShown();
            Engine.Log($"Toast from {host}: id {toast.Id}, windows setting {AppNotificationManager.Default.Setting}");
            // The page asked for this one to go away (Notification.close()).
            notification.CloseRequested += (_, _) => Remove(id, tag);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or UriFormatException)
        {
            Engine.Log($"Toast from {host} failed: {e.Message}");
            lock (Shown) Shown.Remove(id);
        }
    }

    private static void Remove(string id, string tag)
    {
        lock (Shown) Shown.Remove(id);
        _ = Task.Run(async () =>
        {
            try
            {
                await AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, "web");
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Engine.Log($"Toast removal: {e.Message}");
            }
        });
    }

    /// <summary>A toast was clicked: back to the page that sent it, or, if that page is gone, the site.</summary>
    private static void OnInvoked(AppNotificationActivatedEventArgs args)
    {
        args.Arguments.TryGetValue(ArgumentKey, out var id);
        args.Arguments.TryGetValue(UrlKey, out var url);
        App.Current?.RunOnUi(() =>
        {
            Live? live = null;
            if (id != null) lock (Shown) Shown.TryGetValue(id, out live);
            try
            {
                live?.Notification.ReportClicked();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Engine.Log($"Toast click report: {e.Message}");
            }
            if (live != null && live.Tab.TryGetTarget(out var tab) && tab.Owner.FocusTab(tab)) return;
            // Only ever a web address a site sent from its own origin; anything else is ignored.
            var target = live?.Url ?? url;
            if (target != null && Urls.IsWeb(target)) App.Current?.OpenLinkInLastWindow(target);
        });
    }
}
