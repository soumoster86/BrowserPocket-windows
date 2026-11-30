using System.Text.Json;
using BrowsePocket.Blocking;
using BrowsePocket.Browser;
using BrowsePocket.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace BrowsePocket.App;

/// <summary>BrowsePocket's own pages, shown in a tab without a WebView2.</summary>
public enum InternalPage { None, Library, Settings, About }

/// <summary>
/// One tab: its strip item and, once it has a web address, its WebView2. This is the Windows
/// counterpart of the Android EngineSession: blocking, privacy headers, cosmetic CSS, per-site
/// settings, permissions, certificate errors, pop-ups, downloads and crashes are handled here, so
/// the window only sees page state.
/// </summary>
public sealed class BrowserTab
{
    public const string LibraryUrl = "browsepocket://library";
    public const string SettingsUrl = "browsepocket://settings";
    public const string AboutUrl = "browsepocket://about";

    /// <summary>The address an internal page is known by (in the address bar and the saved session).</summary>
    public static string UrlFor(InternalPage page) => page switch
    {
        InternalPage.Library => LibraryUrl,
        InternalPage.About => AboutUrl,
        _ => SettingsUrl,
    };

    private readonly BrowserWindow _owner;
    private WebView2? _view;
    private Task? _ready;
    private string? _pendingNavigation;
    private string _pageHost = "";
    private string _pageRegistrable = "";
    private long _lastBlockedNotify = long.MinValue / 2;
    private SiteSettings _site = new("");
    private string? _cosmeticScriptId;
    private string? _zoomScriptId;
    /// <summary>The page's own address while this tab shows its saved copy (FR-11); null for a normal tab.</summary>
    public string? OfflineOf { get; private set; }
    private int _zoomPercent = Zoom.Default;
    private string? _initialUrl;
    private string? _appNavigation;
    private bool _typed;
    private string? _lastVisit;
    private bool _downloadStarted;

    /// <summary>Hosts the user chose to open over plain http this session, after HTTPS-only mode could not reach them securely.</summary>
    public static readonly HashSet<string> AllowedInsecureHosts = new(StringComparer.OrdinalIgnoreCase);

    private string? _httpsUpgradedFrom;

    /// <summary>Set when HTTPS-only mode could not load the secure page: the http address the user may still choose.</summary>
    public string? InsecureFallbackUrl { get; private set; }

    /// <summary>The user chose to load the plain http page, for this host and this session.</summary>
    public void ContinueInsecure(Grid host)
    {
        if (InsecureFallbackUrl is not { } url) return;
        AllowedInsecureHosts.Add(Urls.Host(url));
        InsecureFallbackUrl = null;
        Error = null;
        Navigate(url, host);
    }

    /// <summary>Hosts the user chose to open although their name imitates a well-known site, this session.</summary>
    public static readonly HashSet<string> AllowedLookalikeHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Set while the page waits behind the look-alike warning: what the address imitates.</summary>
    public LookalikeMatch? Imitation { get; private set; }

    private string? _lookalikeUrl;

    /// <summary>The user chose to open the page the look-alike warning stopped, for this host and this session.</summary>
    public void ContinueLookalike(Grid host)
    {
        if (_lookalikeUrl is not { } url) return;
        AllowedLookalikeHosts.Add(Urls.Host(url));
        Imitation = null;
        _lookalikeUrl = null;
        Navigate(url, host);
    }

    public BrowserTab(BrowserWindow owner, bool isPrivate, string? url, string? title)
    {
        _owner = owner;
        IsPrivate = isPrivate;
        Item = new TabViewItem { Tag = this, IconSource = new SymbolIconSource { Symbol = Symbol.World } };
        Url = "";
        Title = "New tab";
        if (url != null && PageFor(url) is var page && page != InternalPage.None) ShowInternal(page);
        else
        {
            _initialUrl = url;
            Url = url ?? "";
            Title = string.IsNullOrEmpty(title) ? (url == null ? "New tab" : Urls.DisplayHost(url)) : title;
        }
        SetHeader(Title);
    }

    public TabViewItem Item { get; }
    public bool IsPrivate { get; }
    public string Url { get; private set; }
    public string Title { get; private set; }
    public InternalPage Page { get; private set; }
    public bool Loading { get; private set; }
    public bool CanGoBack => Page == InternalPage.None && (_view?.CoreWebView2?.CanGoBack ?? false);
    public bool CanGoForward => Page == InternalPage.None && (_view?.CoreWebView2?.CanGoForward ?? false);
    public int Blocked { get; private set; }
    public bool Crashed { get; private set; }
    public bool Unresponsive { get; private set; }
    private bool _waitingForRenderer;
    private bool _editedDocument;
    private bool _captureRequested;
    private uint _browserProcessId;
    public string? Error { get; private set; }
    public bool Readerable { get; private set; }
    public bool ReaderOpen { get; set; }

    /// <summary>The per-site overrides for the page on show, read when its navigation started.</summary>
    public SiteSettings Site => _site;

    /// <summary>The tab whose script opened this one as a pop-up; closing the pop-up returns to it.</summary>
    public WeakReference<BrowserTab>? Opener { get; set; }

    /// <summary>The window this tab belongs to.</summary>
    public BrowserWindow Owner => _owner;

    /// <summary>A short message in the window, for things the page did (a flood of notifications held back).</summary>
    public void ShowNoteFromPage(string text) => _owner.ShowNote(text);

    public bool BlockingOnHere => Engine.Settings.Blocking && _site.Blocking != false;

    /// <summary>A tab with no address shows the new-tab page and holds no WebView2.</summary>
    public bool IsBlank => Page == InternalPage.None && Url.Length == 0;

    public WebView2? View => _view;

    public CoreWebView2? Core => _view?.CoreWebView2;

    /// <summary>Raised on the UI thread whenever anything the toolbar shows has changed.</summary>
    public event Action<BrowserTab>? Changed;

    /// <summary>Raised on the UI thread when the blocked-request counter increments, without triggering a full toolbar/session refresh.</summary>
    public event Action<BrowserTab>? BlockedChanged;

    internal void Log(string message)
    {
        if (!IsPrivate) Engine.Log(message);
    }

    private void Notify() => Changed?.Invoke(this);

    public static InternalPage PageFor(string url) => url.ToLowerInvariant() switch
    {
        LibraryUrl or LibraryUrl + "/" => InternalPage.Library,
        SettingsUrl or SettingsUrl + "/" => InternalPage.Settings,
        AboutUrl or AboutUrl + "/" => InternalPage.About,
        _ => InternalPage.None,
    };

    public void ShowInternal(InternalPage page)
    {
        Page = page;
        Url = UrlFor(page);
        Title = page switch { InternalPage.Library => "Library", InternalPage.About => "About BrowsePocket", _ => "Settings" };
        Item.IconSource = new SymbolIconSource { Symbol = page switch { InternalPage.Library => Symbol.Library, InternalPage.About => Symbol.Help, _ => Symbol.Setting } };
        Loading = false;
        Error = null;
        Crashed = false;
        Unresponsive = false;
        Readerable = false;
        _view?.CoreWebView2?.Stop();
        SetHeader(Title);
        Notify();
    }

    /// <summary>Creates the WebView2 the first time the tab needs it; restored tabs wait until they are selected.</summary>
    public Task EnsureViewAsync(Grid host) => _ready ??= CreateViewAsync(host);

    private async Task CreateViewAsync(Grid host)
    {
        Discarded = false;
        var view = new WebView2 { Visibility = Visibility.Collapsed };
        // Behind the window's own overlays (new-tab page, reader, error panel).
        host.Children.Insert(0, view);
        Grid.SetColumn(view, PaneColumn);
        _view = view;
        var environment = await Engine.Environment;
        if (_view != view) return;
        var options = environment.CreateCoreWebView2ControllerOptions();
        // Private tabs run InPrivate: nothing they store reaches the normal profile, and WebView2
        // discards it once the last InPrivate view closes (design doc 7.2).
        options.IsInPrivateModeEnabled = IsPrivate;
        options.ProfileName = IsPrivate ? "Private" : "Default";
        // WebView2 can only start once its control is in a shown window. The first tab is created
        // while its window is still being built, so wait for the control to load.
        if (!view.IsLoaded)
        {
            var loaded = new TaskCompletionSource();
            RoutedEventHandler onLoaded = (_, _) => loaded.TrySetResult();
            view.Loaded += onLoaded;
            if (!view.IsLoaded) await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            view.Loaded -= onLoaded;
            if (_view != view) return; // closed while waiting
        }
        view.CoreWebView2Initialized += (_, args) =>
        {
            if (args.Exception != null) Log($"WebView2 initialisation error: 0x{args.Exception.HResult:X8} {args.Exception.Message}");
        };
        try
        {
            await view.EnsureCoreWebView2Async(environment, options);
            if (_view != view || view.CoreWebView2 is not { } core) return;
            await ConfigureAsync(core, environment);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            if (_view != view) return;
            // The engine could not start (its data folder is locked, the runtime is damaged…): the tab says so.
            Log($"WebView2 failed to start: {e.GetType().Name}: {e.Message}");
            Error = "BrowsePocket couldn't start its web engine for this tab. Close the tab and try again, or restart the app.";
            Loading = false;
            Notify();
            return;
        }
        if (_view != view) return;
        if (_initialUrl != null)
        {
            var url = _initialUrl;
            _initialUrl = null;
            StartNavigation(url, typed: false);
        }
    }

    /// <summary>Settings that can change while tabs are open: SmartScreen, password saving, autofill, DevTools.</summary>
    public void ApplyPrivacySettings(CoreWebView2 core)
    {
        var s = Engine.Settings;
        core.Settings.IsReputationCheckingRequired = s.SafeBrowsing;
        // WebView2 keeps saved passwords in its own store: off unless the user asks, and never in private windows.
        core.Settings.IsPasswordAutosaveEnabled = s.SavePasswords && !IsPrivate;
        core.Settings.IsGeneralAutofillEnabled = !IsPrivate;
#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = s.DevToolsEnabled;
#endif
    }

    private bool _cookieControlsOn;
    private bool? _appliedCookieRestriction;

    /// <summary>Whether Chromium's forced dark mode is on for this tab (Settings per site: "Dark mode for this site").</summary>
    private bool _appliedDark;

    /// <summary>
    /// Dark mode for a site that has none (FR-26). WebView2 has no per-site setting, but the DevTools Protocol's
    /// Emulation.setAutoDarkModeOverride turns Chromium's own forced-dark algorithm on for this tab only, and a
    /// page that already has a dark design keeps it. Applied when a navigation starts, from the site's saved choice.
    /// </summary>
    public async Task ApplyDarkModeAsync(CoreWebView2 core)
    {
        var want = _site.Darkening == true;
        if (want == _appliedDark) return;
        _appliedDark = want;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Emulation.setAutoDarkModeOverride", want ? "{\"enabled\":true}" : "{}");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            if (Core != core) return;
            _appliedDark = !want;
            Log($"Dark mode for a site failed: {e.Message}");
        }
    }

    /// <summary>The site's saved settings changed from the site panel: read them again and apply what takes effect at once.</summary>
    public void SiteChanged()
    {
        if (!Urls.IsWeb(Url)) return;
        _site = Engine.Data.Sites.For(Url);
        if (Core is { } core) _ = ApplyDarkModeAsync(core);
    }

    /// <summary>
    /// Third-party cookies (FR-15). WebView2 has no setting for this, so the DevTools Protocol
    /// command Network.setCookieControls turns Chromium's own restriction on for this tab: a
    /// cookie set by another site is not stored or sent. The site panel can lift it per site.
    /// Chromium's two compatibility rules stay on: the list of sites known to break, and the exception for a sign-in
    /// pop-up (a page opens another site's pop-up and you interact with it), which "Sign in with Google" and similar rely
    /// on. Without them the sign-in's last step can't hand its result back to the page that asked for it.
    /// </summary>
    public Task ApplyCookiePolicyAsync(CoreWebView2 core)
    {
        var restrict = Engine.Settings.Block3pCookies && _site.Cookies3p != true;
        // Callers that need the policy in place (a navigation about to start) wait on the command
        // already in flight, so a page's first requests never race it.
        if (_appliedCookieRestriction == restrict) return _cookieTask;
        _appliedCookieRestriction = restrict;
        var previous = _cookieTask;
        return _cookieTask = ApplyCookiePolicyCoreAsync(core, restrict, previous);
    }

    private Task _cookieTask = Task.CompletedTask;

    private async Task ApplyCookiePolicyCoreAsync(CoreWebView2 core, bool restrict, Task previous)
    {
        await previous;
        if (Core != core) return;
        try
        {
            if (!_cookieControlsOn)
            {
                await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                if (Core != core) return;
                _cookieControlsOn = true;
            }
            var answer = await core.CallDevToolsProtocolMethodAsync("Network.setCookieControls",
                $"{{\"enableThirdPartyCookieRestriction\":{(restrict ? "true" : "false")},\"disableThirdPartyCookieMetadata\":false,\"disableThirdPartyCookieHeuristics\":false}}");
            Log($"Cookie restriction {(restrict ? "on" : "off")} for {Urls.DisplayHost(Url)} -> {answer}");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            if (Core != core) return;
            _appliedCookieRestriction = null;
            Log($"Cookie policy failed: {e.Message}");
        }
    }

    private async Task ConfigureAsync(CoreWebView2 core, CoreWebView2Environment environment)
    {
        _browserProcessId = core.BrowserProcessId;
        var settings = Engine.Settings;
        if (!IsPrivate && Engine.NormalProfile == null)
        {
            Engine.NormalProfile = core.Profile;
#if DEBUG
            ExtensionsHost.DebugAdd();
#endif
        }
        core.Settings.IsReputationCheckingRequired = settings.SafeBrowsing;
        ApplyPrivacySettings(core);
        _ = ApplyCookiePolicyAsync(core);
        core.Settings.AreHostObjectsAllowed = false;
        // Zoom is BrowsePocket's own (per site, remembered): the keys and Ctrl+wheel are forwarded by the input script.
        core.Settings.IsZoomControlEnabled = false;
        // A touchpad pinch arrives as Ctrl+wheel; BrowsePocket's own zoom handles it, not the engine's.
        core.Settings.IsPinchZoomEnabled = false;
        core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Auto;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) => OnRequest(environment, e);

        if (settings.Gpc)
        {
            _ = core.AddScriptToExecuteOnDocumentCreatedAsync(
                "Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:()=>true,configurable:true});");
        }

        // Browser shortcuts while the page has focus (see BrowserWindow.RunPageShortcut), and
        // real clicks and key presses, which decide whether a pop-up may open.
        var inputScript = core.AddScriptToExecuteOnDocumentCreatedAsync(InputScript);
        core.WebMessageReceived += (_, e) => OnInputMessage(Message(e), topLevel: true);
        // Frames report clicks too (a share button in an embed), but never shortcuts.
        core.FrameCreated += (_, f) => f.Frame.WebMessageReceived += (_, e) => OnInputMessage(Message(e), topLevel: false);

        core.NavigationStarting += OnNavigationStarting;
        core.ContentLoading += (_, _) =>
            _editedDocument = _captureRequested = _waitingForRenderer = Unresponsive = false;
        core.SourceChanged += (sender, e) =>
        {
            if (Page != InternalPage.None || _atHome) return;
            Url = core.Source;
            Notify();
            // No new document means no NavigationCompleted, so the visit is recorded from here.
            if (!e.IsNewDocument) _ = RecordInPageVisitAsync(core);
        };
        core.DocumentTitleChanged += (_, _) => SetTitle(core.DocumentTitle);
        core.IsDocumentPlayingAudioChanged += (_, _) => RefreshHeader();
        core.IsMutedChanged += (_, _) => RefreshHeader();
        core.HistoryChanged += (_, _) => Notify();
        core.ContentLoading += (_, _) =>
        {
            _ = ApplyCosmeticCssAsync(core);
            _ = Run(core, ZoomScript(_zoomPercent));
        };
        core.NavigationCompleted += async (_, e) =>
        {
            Loading = false;
            if (_downloadStarted)
            {
                // A link that turned out to be a download leaves the tab on the page it was on.
                _downloadStarted = false;
                Url = core.Source;
                Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? Title : core.DocumentTitle;
                SetHeader(Title);
                Notify();
                return;
            }
            if (e.IsSuccess) _httpsUpgradedFrom = null;
            else if (_httpsUpgradedFrom != null && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                // The secure version of the page did not load: show the HTTPS-only page instead of a bare error.
                InsecureFallbackUrl = _httpsUpgradedFrom;
                Url = _httpsUpgradedFrom; // the address bar shows the plain address that is on offer, not a lock
                _httpsUpgradedFrom = null;
                Error = null;
                Notify();
                return;
            }
            // The engine counts a page the server sent with an error status as a failed load. That page is the site's own:
            // its "not found" page, or a security check such as Cloudflare's "Just a moment…" (sent as 403 or 503, and
            // sometimes waiting for a click). It is shown, as other browsers do; only a load that got no answer is an error.
            var serverPage = !e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.Unknown && e.HttpStatusCode >= 400
                && _certificateError == null;
            Error = e.IsSuccess || serverPage || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ? Error : _certificateError ?? Describe(e.WebErrorStatus);
            // Not a visit: a mistyped address's 404 stays out of history, and a check page is recorded once it lets you through.
            if (e.IsSuccess) RecordVisit(core.Source, core.DocumentTitle);
            LogLoadStats(e.IsSuccess, e.WebErrorStatus, e.HttpStatusCode);
            Notify();
            if (e.IsSuccess) await CheckReaderableAsync(core);
        };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync(core);
        core.NewWindowRequested += OnNewWindowRequested;
        // A page closing itself with window.close(): a sign-in pop-up does this when it has finished.
        core.WindowCloseRequested += (_, _) => _owner.CloseFromPage(this);
        core.PermissionRequested += OnPermissionRequested;
        core.ScreenCaptureStarting += (_, _) => _captureRequested = true;
        core.NotificationReceived += OnNotificationReceived;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.WebResourceResponseReceived += OnResponseReceived;
#if DEBUG
        if (!IsPrivate) CookieDiagnostics.Attach(core);
#endif
        core.DownloadStarting += async (_, e) =>
        {
            // A link that turned out to be a download leaves the tab on the page it was on. WebView2
            // may report the navigation as failed before or after this event, so both places clean up.
            _downloadStarted = Loading;
            Loading = false;
            Error = null;
            // A download typed into a new tab leaves the new-tab page showing.
            Url = Urls.IsWeb(core.Source) ? core.Source : "";
            Notify();
            // Internet Download Manager takes the file instead, when the person chose that; if it can't, BrowsePocket saves it.
            if (Engine.Settings.SendDownloadsToIdm && IdmService.CanHandle(e.DownloadOperation.Uri))
            {
                var deferral = e.GetDeferral();
                try
                {
                    if (await IdmService.SendAsync(core, e.DownloadOperation.Uri, core.Source, IsPrivate))
                    {
                        e.Cancel = true;
                        _owner.ShowNote("Sent to Internet Download Manager" + PrivateNote);
                        return;
                    }
                }
                finally
                {
                    deferral.Complete();
                }
                _owner.ShowNote("Internet Download Manager didn't take it, so BrowsePocket is saving it.");
            }
            // A tab with a running download is never suspended or discarded.
            var operation = e.DownloadOperation;
            _downloads++;
            operation.StateChanged += (_, _) =>
            {
                if (operation.State != CoreWebView2DownloadState.InProgress) _downloads = Math.Max(0, _downloads - 1);
            };
            Engine.Downloads.OnDownloadStarting(e, _owner, IsPrivate);
        };
        core.ServerCertificateErrorDetected += (_, e) =>
        {
            // There is no "proceed anyway" (Android design doc 10.1): the request is always refused.
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            // Only the page itself becomes an error page. A background request to another server (Netflix's private
            // partner endpoint) just fails, as in other browsers; showing an error for it replaced the whole page.
            if (!CertificatePolicy.IsThePageItself(e.RequestUri, _pendingNavigation, core.Source))
            {
                Log($"Certificate refused for a background request to {Urls.DisplayHost(e.RequestUri)} ({e.ErrorStatus})");
                return;
            }
            // Remembered, because refusing the request also fails the navigation, whose generic "offline" text must not replace this.
            _certificateError = $"The certificate for {Urls.DisplayHost(e.RequestUri)} isn't trusted ({e.ErrorStatus}). BrowsePocket won't open it.";
            Error = _certificateError;
            Notify();
        };
        core.ProcessFailed += (_, e) =>
        {
            if (Core != core) return;
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                if (_waitingForRenderer || Unresponsive) return;
                Unresponsive = true;
                Notify();
            }
            else if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                Crashed = true;
                Unresponsive = false;
                _waitingForRenderer = false;
                Loading = false;
                Notify();
            }
        };
        core.ContainsFullScreenElementChanged += (_, _) => _owner.SetFullScreen(core.ContainsFullScreenElement);
        _inputScriptId = await inputScript;
    }

    /// <summary>
    /// Right-click menus (FR-30): WebView2's own menu with Pocket's items added on top: open a
    /// link in a new tab or a private window, search for the selected text, and open or copy an
    /// image's address. Items that duplicate ours are taken out of the default list.
    /// </summary>
    private void OnContextMenuRequested(CoreWebView2 core, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var target = e.ContextMenuTarget;
        var items = e.MenuItems;
        Log("Context menu: " + string.Join(", ", items.Select(i => i.Name)));
        var environment = core.Environment;
        var custom = new List<CoreWebView2ContextMenuItem>();

        void Add(string label, Action action)
        {
            var item = environment.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (_, _) => _owner.DispatcherQueue.TryEnqueue(() => action());
            custom.Add(item);
        }

        var link = target.HasLinkUri && Urls.IsWeb(target.LinkUri) ? target.LinkUri : null;
        if (link != null)
        {
            Add("Open link in new tab", () => _owner.OpenTab(link, select: true, opener: this));
            Add("Open link in private window", () => App.Current!.OpenWindow(true, [link]));
            Add("Open link in split view", () => _owner.OpenInSplit(link));
        }

        var selection = target.HasSelection ? target.SelectionText?.Trim() : null;
        if (!string.IsNullOrEmpty(selection) && selection.Length <= 2_000)
        {
            var shown = selection.Length > 30 ? selection[..30].TrimEnd() + "…" : selection;
            Add($"Search for \"{shown}\"", () =>
                _owner.OpenTab(UrlInput.SearchUrl(Engine.CurrentEngine.SearchUrl, selection), select: true, opener: this));
        }

        var image = target.Kind == CoreWebView2ContextMenuTargetKind.Image && target.HasSourceUri && Urls.IsWeb(target.SourceUri) ? target.SourceUri : null;
        if (image != null)
        {
            Add("Open image in new tab", () => _owner.OpenTab(image, select: true, opener: this));
            Add("Copy image address", () =>
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(image);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            });
        }

        // Internet Download Manager: links, images, videos and audio.
        if (IdmService.Available)
        {
            var media = target.Kind is CoreWebView2ContextMenuTargetKind.Video or CoreWebView2ContextMenuTargetKind.Audio
                && target.HasSourceUri && Urls.IsWeb(target.SourceUri) ? target.SourceUri : null;
            var (idmUrl, idmLabel) = media != null ? (media, target.Kind == CoreWebView2ContextMenuTargetKind.Audio ? "Download audio with IDM" : "Download video with IDM")
                : image != null ? (image, "Download image with IDM")
                : link != null ? (link, "Download link with IDM")
                : (null, "");
            if (idmUrl != null) Add(idmLabel, () => _ = SendToIdmAsync(idmUrl));
        }

        // AI (never in a private window; only once a key is saved): explain a selection, or summarise the page.
        if (_owner.AiAvailable && Urls.IsWeb(core.Source))
        {
            if (!string.IsNullOrEmpty(selection) && selection.Length <= 2_000 * 3)
                Add("Explain with AI", () => _ = _owner.ExplainAsync(selection, Title));
            else if (target.Kind == CoreWebView2ContextMenuTargetKind.Page && link == null)
                Add("Summarise this page with AI", () => _ = _owner.SummarisePageAsync());
        }

        if (custom.Count == 0) return;
        // WebView2 offers "Open link in new window" itself; ours open a tab or a private window instead.
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Name == "openLinkInNewWindow") items.RemoveAt(i);
        }
        // Our items first, then a separator, then what WebView2 offers (copy, save image, inspect…).
        var at = 0;
        foreach (var item in custom) items.Insert(at++, item);
        items.Insert(at, environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
    }

    /// <summary>The visible text of the page (at most 200,000 characters), for the AI actions.</summary>
    public async Task<string> PageTextAsync()
    {
        if (Core is not { } core || Page != InternalPage.None) throw new BrowsePocket.Ai.AiException("Open a web page first.");
        try
        {
            var json = await core.ExecuteScriptAsync("(document.body ? document.body.innerText : '').slice(0, 200000)");
            return JsonSerializer.Deserialize<string>(json) ?? "";
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or JsonException or ArgumentException)
        {
            Log($"Page text not read: {e.Message}");
            throw new BrowsePocket.Ai.AiException("BrowsePocket couldn't read this page. Reload it and try again.");
        }
    }

    // ---- Files dropped from Explorer -----------------------------------------------------------

    private TaskCompletionSource<bool>? _dropReply;

    /// <summary>The most file data handed to one page by a drop: it travels through shared memory and is copied once more in the page.</summary>
    public const long MaxDropBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Hands files the person dropped on this page to the page, as drag events and file inputs would get them.
    /// Each file goes to the page through a shared-memory buffer (no network, so a page's security policy can't
    /// block it). True when the page took them (it handled the drag, or a file input was under the pointer);
    /// false when it doesn't take drops, the files are too big, or nothing could be sent, so the window can open them instead.
    /// </summary>
    public async Task<bool> OfferFilesToPageAsync(IReadOnlyList<DroppedFile> files, double x, double y)
    {
        if (Core is not { } core || !Urls.IsWeb(core.Source) || Page != InternalPage.None) return false;
        var sendable = files.Where(f => f.Length > 0).ToList();
        if (sendable.Count == 0 || sendable.Sum(f => f.Length) > MaxDropBytes) return false;
        var buffers = new List<CoreWebView2SharedBuffer>();
        try
        {
            var reply = _dropReply = new TaskCompletionSource<bool>();
            var id = Guid.NewGuid().ToString("N");
            for (var i = 0; i < sendable.Count; i++)
            {
                var file = sendable[i];
                var buffer = core.Environment.CreateSharedBuffer((ulong)file.Length);
                buffers.Add(buffer);
                using (var target = buffer.OpenStream().AsStreamForWrite())
                await using (var source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
                    await source.CopyToAsync(target);
                // No secret goes to the page here: it can read these files either way, but must never learn the shared one.
                core.PostSharedBufferToScript(buffer, CoreWebView2SharedBufferAccess.ReadOnly,
                    JsonSerializer.Serialize(new { bp = "drop", id, i, n = sendable.Count, name = file.Name, type = file.ContentType, x, y }));
            }
            var finished = await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            return finished == reply.Task && reply.Task.Result;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or IOException or OutOfMemoryException)
        {
            Log($"Files not offered to the page: {e.GetType().Name}: {e.Message}");
            return false;
        }
        finally
        {
            foreach (var buffer in buffers) (buffer as IDisposable)?.Dispose();
        }
    }

    // ---- Internet Download Manager -------------------------------------------------------------

    private readonly List<MediaFind> _media = [];

    /// <summary>Videos, audio and streams this page has loaded, newest last (at most six); empty without IDM.</summary>
    public IReadOnlyList<MediaFind> MediaFinds => _media;

    /// <summary>The person closed the "Download this video" bar for this page.</summary>
    public bool MediaBarDismissed { get; set; }

    /// <summary>IDM keeps its own list of what it downloaded, which a private window can't clean up; the note says so.</summary>
    private string PrivateNote => IsPrivate ? ". IDM keeps its own record of it." : "";

    /// <summary>Sends an address to IDM with this page's cookies, and says how it went.</summary>
    public async Task SendToIdmAsync(string url)
    {
        if (Core is not { } core) return;
        var sent = await IdmService.SendAsync(core, url, core.Source, IsPrivate);
        _owner.ShowNote(sent ? "Sent to Internet Download Manager" + PrivateNote : "Internet Download Manager couldn't take that. Is it installed and allowed to run?");
    }

    private void OnResponseReceived(CoreWebView2 core, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (!Engine.Settings.IdmMediaBar || !IdmService.Available) return;
        try
        {
            var response = e.Response;
            string? Header(string name) => response.Headers.Contains(name) ? response.Headers.GetHeader(name) : null;
            // Runs for every response a page loads, on the UI thread: one cheap header read rules out nearly all of them.
            var type = Header("Content-Type") ?? "";
            var uri = e.Request.Uri;
            if (!MediaSniffer.MightBeMedia(uri, type)) return;
            long? length = long.TryParse(Header("Content-Length"), out var l) ? l : null;
            var find = MediaSniffer.Classify(uri, response.StatusCode, type, length, Header("Content-Range"));
            if (find == null) return;
            _media.RemoveAll(m => m.Key == find.Key);
            _media.Add(find);
            if (_media.Count > 6) _media.RemoveAt(0);
            Notify();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Log($"Media check failed: {ex.Message}");
        }
    }

    /// <summary>A secret for this run of the app, so a page can't post fake shortcut messages.</summary>
    private static readonly string KeyNonce = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// Runs in every document before page scripts. It forwards BrowsePocket's own shortcuts (Ctrl+T,
    /// Ctrl+L, Ctrl+Shift+N…) from a focused page to the app, and reports real clicks and key presses
    /// (isTrusted: a page's script can't fake them) at most twice a second. postMessage and the
    /// secret are captured in a closure before any page script can replace or read them.
    /// </summary>
    private static string InputScript
    {
        get
        {
            string[] keys;
            lock (BrowserWindow.PageShortcutKeys) keys = [.. BrowserWindow.PageShortcutKeys];
            return "(()=>{if(!window.chrome||!chrome.webview)return;" +
                   $"const post=chrome.webview.postMessage.bind(chrome.webview),n={JsonSerializer.Serialize(KeyNonce)},k=new Set({JsonSerializer.Serialize(keys)}),top=window===window.top;" +
                   "let last=0,edited=false;const act=()=>{const t=Date.now();if(t-last>500){last=t;post(n+':act');}};" +
                   "for(const type of ['input','change'])window.addEventListener(type,e=>{" +
                   "if(e.isTrusted&&!edited){edited=true;post(n+':edited');}},true);" +
                   "window.addEventListener('wheel',e=>{if(!top||!e.isTrusted||!e.ctrlKey)return;post(n+':zoom:'+(e.deltaY<0?'in':'out'));},{passive:true,capture:true});" +
                   "window.addEventListener('pointerdown',e=>{if(e.isTrusted)act();},true);" +
                   // Files dropped on the window arrive in shared-memory buffers, one per file: give them to a file input under the
                   // pointer, or dispatch drag events and see whether the page takes the drop (it calls preventDefault on dragenter/dragover).
                   "if(top)(()=>{const pend={};const finish=(files,x,y)=>{try{const dt=new DataTransfer();files.forEach(f=>dt.items.add(f));" +
                   "const el=document.elementFromPoint(x,y)||document.body;const lab=el.closest&&el.closest('label');" +
                   "const input=(el.closest&&el.closest('input[type=file]'))||(lab&&lab.control&&lab.control.type==='file'?lab.control:null);" +
                   "if(input&&!input.disabled){let d=dt;if(!input.multiple){d=new DataTransfer();d.items.add(files[0]);}input.files=d.files;" +
                   "input.dispatchEvent(new Event('input',{bubbles:true}));input.dispatchEvent(new Event('change',{bubbles:true}));post(n+':drop:yes');return;}" +
                   "const mk=t=>new DragEvent(t,{bubbles:true,cancelable:true,composed:true,clientX:x,clientY:y,dataTransfer:dt});" +
                   "const en=mk('dragenter');el.dispatchEvent(en);const ov=mk('dragover');el.dispatchEvent(ov);" +
                   "if(en.defaultPrevented||ov.defaultPrevented){el.dispatchEvent(mk('drop'));post(n+':drop:yes');}else{el.dispatchEvent(mk('dragleave'));post(n+':drop:no');}" +
                   "}catch(_){post(n+':drop:no');}};" +
                   "chrome.webview.addEventListener('sharedbufferreceived',e=>{const d=e.additionalData;if(!d||d.bp!=='drop')return;" +
                   "const raw=e.getBuffer();const copy=raw.slice(0);chrome.webview.releaseBuffer(raw);" +
                   "const p=pend[d.id]||(pend[d.id]={files:[],count:0});p.files[d.i]=new File([copy],d.name,{type:d.type});p.count++;" +
                   "if(p.count===d.n){delete pend[d.id];finish(p.files,d.x,d.y);}});})();" +
                   // When the shortcuts change, BrowsePocket sends the new list (BrowserTab.RefreshShortcutKeysAsync).
                   "chrome.webview.addEventListener('message',e=>{const d=e.data;if(top&&d&&d.bp==='keys'&&Array.isArray(d.keys)){k.clear();for(const x of d.keys)k.add(String(x));}});" +
                   "window.addEventListener('keydown',e=>{if(!e.isTrusted)return;" +
                   "const c=(e.ctrlKey?'C':'')+(e.shiftKey?'S':'')+(e.altKey?'A':'')+'+'+e.code;" +
                   "if(top&&k.has(c)){e.preventDefault();e.stopImmediatePropagation();post(n+':'+c);return;}" +
                   "if(e.key!=='Escape')act();},true);})();";
        }
    }

    private string? _inputScriptId;

    /// <summary>
    /// The keyboard shortcuts changed: pages loaded from now on get the new list with the input script, and the page
    /// showing now is sent it. (Sending only changes which keys the page hands over; BrowsePocket checks them again.)
    /// </summary>
    public async Task RefreshShortcutKeysAsync()
    {
        if (_view?.CoreWebView2 is not { } core || _inputScriptId == null) return;
        try
        {
            core.RemoveScriptToExecuteOnDocumentCreated(_inputScriptId);
            _inputScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(InputScript);
            string[] keys;
            lock (BrowserWindow.PageShortcutKeys) keys = [.. BrowserWindow.PageShortcutKeys];
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { bp = "keys", keys }));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Log($"Shortcut keys not updated: {e.Message}");
        }
    }

    /// <summary>When the user last clicked or typed in this tab's page, from Environment.TickCount64.</summary>
    private long _lastInput = long.MinValue / 2;

    /// <summary>A pop-up counts as the user's when it follows a real click or key press closely, as Chromium's own rule does.</summary>
    private bool RecentInput => System.Environment.TickCount64 - _lastInput < 2_000;

    private static string? Message(CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            return e.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Accepts only messages that carry this run's secret; anything else a page posts is ignored.</summary>
    private void OnInputMessage(string? text, bool topLevel)
    {
        if (text == null || !text.StartsWith(KeyNonce + ":", StringComparison.Ordinal)) return;
        var body = text[(KeyNonce.Length + 1)..];
        if (body == "edited" || (topLevel && body == "drop:yes")) _editedDocument = true;
        if (_waitingForRenderer && body is "act" or "edited") _waitingForRenderer = false;
        if (body == "act")
        {
            _lastInput = System.Environment.TickCount64;
            // In split view, clicking into a side makes it the one the address bar and shortcuts act on.
            _owner.OnPageActivity(this);
            return;
        }
        if (topLevel && body is "drop:yes" or "drop:no")
        {
            _dropReply?.TrySetResult(body == "drop:yes");
            return;
        }
        if (topLevel && body is "zoom:in" or "zoom:out") _owner.ZoomStep(body == "zoom:in" ? 1 : -1);
        else if (topLevel && BrowserWindow.PageShortcutKeys.Contains(body)) _owner.RunPageShortcut(body);
    }

    private void RecordVisit(string url, string title)
    {
        if (IsPrivate || !Urls.IsWeb(url)) return;
        var typed = _typed;
        _typed = false;
        _lastVisit = url;
        _ = Engine.Background(() => Engine.Data.History.Record(url, title, typed));
    }

    /// <summary>
    /// A page changed its address without loading a new document (as single-page sites do, and links within a page):
    /// that is a visit too. It is recorded once the address has stayed for a moment, so the title has had time to
    /// follow, and a page that rewrites its address continuously (a map being dragged) doesn't fill the history.
    /// </summary>
    private async Task RecordInPageVisitAsync(CoreWebView2 core)
    {
        var url = core.Source;
        await Task.Delay(TimeSpan.FromSeconds(1));
        // Gone elsewhere meanwhile, or still loading (recorded when the load finishes), or already recorded.
        if (Core != core || core.Source != url || Loading || url == _lastVisit) return;
        RecordVisit(url, core.DocumentTitle);
    }

    private void OnNavigationStarting(CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;
        var appFile = uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && uri == _appNavigation;
        if (!Urls.IsWeb(uri) && !appFile && !uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            // mailto:, tel:, ms-* and other app schemes never load in the page; the window asks first.
            // Pages can't open local files either; only a file the user opened with BrowsePocket loads.
            e.Cancel = true;
            if (e.IsUserInitiated && !uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) _owner.ConfirmExternalUri(uri);
            return;
        }
        if (OfflineOf != null && Urls.IsWeb(uri))
        {
            // A link in a saved copy opens as its own tab, so the copy stays what it was.
            e.Cancel = true;
            _owner.OpenUrl(uri, newTab: true);
            return;
        }
        if (Engine.Settings.LookalikeWarnings && Urls.IsWeb(uri) && !AllowedLookalikeHosts.Contains(Urls.Host(uri))
            && BrowsePocket.Browser.Lookalike.Check(Urls.Host(uri)) is { } imitation)
        {
            // An address made to pass for a well-known site (paypa1.com): stop before it loads and let the person decide.
            e.Cancel = true;
            Imitation = imitation;
            _lookalikeUrl = uri;
            InsecureFallbackUrl = null;
            Url = uri;
            Error = null;
            Loading = false;
            Notify();
            return;
        }
        if (Engine.Settings.StripTrackingParams && OfflineOf == null && !e.IsRedirected && Urls.IsWeb(uri))
        {
            var cleaned = TrackingParams.Strip(uri);
            if (cleaned != uri)
            {
                e.Cancel = true;
                core.Navigate(cleaned);
                return;
            }
        }
        if (Engine.Settings.HttpsOnly && uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !Domains.IsLocal(Urls.Host(uri))
            && !AllowedInsecureHosts.Contains(Urls.Host(uri)))
        {
            // HTTPS-only mode (FR-16): try the secure address; if it fails, offer the plain page as a deliberate second step.
            e.Cancel = true;
            _httpsUpgradedFrom = uri;
            InsecureFallbackUrl = null;
            core.Navigate("https://" + uri["http://".Length..]);
            return;
        }
        _site = Urls.IsWeb(uri) ? Engine.Data.Sites.For(uri) : new SiteSettings("");
        _ = ApplyCookiePolicyAsync(core);
        _ = ApplyDarkModeAsync(core);
        _ = UpdateZoomScriptAsync(core, _owner.ZoomFor(uri));
        // JavaScript per site (FR-19). The setting applies from the next navigation, so a change
        // restarts this one with the right value.
        var scripts = OfflineOf == null && (_site.Javascript ?? true);
        if (core.Settings.IsScriptEnabled != scripts)
        {
            core.Settings.IsScriptEnabled = scripts;
            if (!e.IsRedirected)
            {
                e.Cancel = true;
                core.Navigate(uri);
                return;
            }
        }
        if (!e.IsRedirected)
        {
            Blocked = 0;
            _media.Clear();
            MediaBarDismissed = false;
            _requests = 0;
            _handlerTicks = 0;
            _maxHandlerTicks = 0;
            _navigationStart = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        if (Page != InternalPage.None) Page = InternalPage.None;
        _pendingNavigation = uri;
        _pageHost = Urls.Host(uri);
        _pageRegistrable = _pageHost.Length > 0 ? Domains.Registrable(_pageHost) : "";
        Crashed = false;
        Error = null;
        _certificateError = null;
        Imitation = null;
        _lookalikeUrl = null;
        Readerable = false;
        ReaderOpen = false;
        Loading = true;
        if (Engine.Settings.Gpc) e.RequestHeaders.SetHeader("Sec-GPC", "1");
        _ = UpdateCosmeticScriptAsync(core, _pageHost);
        Notify();
    }

    /// <summary>
    /// The blocker. WebView2 raises this on the UI thread for every request, so it must stay cheap:
    /// one in-memory lookup, no awaits, no allocations beyond the lookup's own.
    /// </summary>
    private void OnRequest(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs e)
    {
        // Timed, because this runs on the UI thread for every request (design doc 10, NFR-04).
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        OnRequestCore(environment, e);
        var ticks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
        _requests++;
        _handlerTicks += ticks;
        if (ticks > _maxHandlerTicks) _maxHandlerTicks = ticks;
    }

    private string? _certificateError;

    private int _requests;
    private long _handlerTicks;
    private long _maxHandlerTicks;
    private long _navigationStart;

    /// <summary>Writes this page load's request count and handler time to the debug log.</summary>
    private void LogLoadStats(bool success, CoreWebView2WebErrorStatus status = CoreWebView2WebErrorStatus.Unknown, int httpStatus = 0)
    {
        var ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var outcome = success ? "ok" : httpStatus >= 400 ? $"with HTTP {httpStatus}" : $"failed ({status})";
        Log($"Load {outcome} {Urls.DisplayHost(Url)}:{(System.Diagnostics.Stopwatch.GetTimestamp() - _navigationStart) * ms:N0} ms, " +
            $"{_requests} requests, {Blocked} blocked, handler total {_handlerTicks * ms:N1} ms, max {_maxHandlerTicks * ms:N2} ms, blocking {(BlockingOnHere ? "on" : "off")}");
    }

    private void OnRequestCore(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var request = e.Request;
        var uri = request.Uri;
        if (OfflineOf != null && Urls.IsWeb(uri))
        {
            // A saved copy never reaches the network, so it shows what was saved and tells nobody it was opened.
            e.Response = environment.CreateWebResourceResponse(null, 403, "Offline", "");
            return;
        }
        if (Engine.Settings.Gpc && Urls.IsWeb(uri))
        {
            request.Headers.SetHeader("Sec-GPC", "1");
            request.Headers.SetHeader("DNT", "1");
        }
        if (TryBlockRequest(environment, e, request, uri)) return;
        if (!_cookieTask.IsCompleted) DeferUntilCookiePolicy(e.GetDeferral(), _cookieTask);
    }

    private bool TryBlockRequest(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs e, CoreWebView2WebResourceRequest request, string uri)
    {
        if (!BlockingOnHere || _pageHost.Length == 0) return false;
        // Main-frame navigations are never blocked, so a user can always reach a site they typed.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && uri == _pendingNavigation) return false;
        // A CORS preflight is judged as the XHR it belongs to (see BlockPolicy.EffectiveType).
        var type = BlockPolicy.EffectiveType(request.Method, TypeOf(e.ResourceContext, uri));
        if (!Engine.Blocker.ShouldBlock(uri, _pageHost, type)) return false;
        if (!BlockPolicy.ShouldAnswerWithEmptyReply(type, uri, _pageHost)) return false;
        e.Response = environment.CreateWebResourceResponse(null, 204, "No Content", "");
        Blocked++;
        // The dashboard's counts (Settings › Privacy): sites only, never full addresses, and never from a private window.
        if (!IsPrivate && Engine.Settings.KeepPrivacyStats)
            Engine.Stats.Record(DateOnly.FromDateTime(DateTime.Now), _pageRegistrable, Domains.Registrable(Urls.Host(uri)));
        var now = System.Environment.TickCount64;
        if (now - _lastBlockedNotify >= 150)
        {
            _lastBlockedNotify = now;
            BlockedChanged?.Invoke(this);
        }
        return true;
    }

    private async void DeferUntilCookiePolicy(Windows.Foundation.Deferral deferral, Task policyTask)
    {
        try
        {
            await policyTask;
        }
        catch (Exception e)
        {
            Log($"Cookie policy wait failed: {e.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static ResourceType? TypeOf(CoreWebView2WebResourceContext context, string uri) => context switch
    {
        CoreWebView2WebResourceContext.Script => ResourceType.Script,
        CoreWebView2WebResourceContext.Image => ResourceType.Image,
        CoreWebView2WebResourceContext.Stylesheet => ResourceType.Stylesheet,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.EventSource => ResourceType.Xhr,
        CoreWebView2WebResourceContext.Document => ResourceType.Subdocument,
        CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.TextTrack => ResourceType.Media,
        CoreWebView2WebResourceContext.Font => ResourceType.Font,
        CoreWebView2WebResourceContext.Websocket => ResourceType.WebSocket,
        CoreWebView2WebResourceContext.Ping or CoreWebView2WebResourceContext.CspViolationReport => ResourceType.Ping,
        // "Other" is a guess on Android too: read it from the address.
        _ => ResourceTypes.Infer(uri, null, false) ?? ResourceType.Other,
    };

    /// <summary>
    /// Page zoom (FR-25). WebView2's WinUI control has no zoom API and Chromium's own zoom can't be
    /// read back, so BrowsePocket zooms the page itself with the CSS <c>zoom</c> property on the
    /// document, which Chromium lays out like browser zoom. The level comes from the site's settings.
    /// </summary>
    private static string ZoomScript(int percent) =>
        "(()=>{if(window!==window.top)return;const z=" + (percent == Zoom.Default ? "''" : (percent / 100.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)) +
        ";const a=()=>{const d=document.documentElement;if(d)d.style.zoom=z;};a();" + (percent == Zoom.Default ? "" : "document.addEventListener('readystatechange',a);") + "})();";

    public int ZoomPercent => _zoomPercent;

    /// <summary>Applies a level to the page now.</summary>
    public void SetZoom(int percent)
    {
        _zoomPercent = percent;
        if (_view?.CoreWebView2 is { } core)
        {
            _ = Run(core, ZoomScript(percent));
            _ = UpdateZoomScriptAsync(core, percent);
        }
    }

    private async Task UpdateZoomScriptAsync(CoreWebView2 core, int percent)
    {
        _zoomPercent = percent;
        if (_zoomScriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_zoomScriptId);
        _zoomScriptId = null;
        if (percent != Zoom.Default) _zoomScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(ZoomScript(percent));
    }

    /// <summary>
    /// Cosmetic rules depend on the site, so the document-start script is replaced for each
    /// navigation. The script may land a moment after a fast page starts, so ContentLoading applies
    /// the same CSS again; the style element's id keeps it from being added twice.
    /// </summary>
    private async Task UpdateCosmeticScriptAsync(CoreWebView2 core, string host)
    {
        if (_cosmeticScriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_cosmeticScriptId);
        _cosmeticScriptId = null;
        var script = CosmeticScript(host);
        if (script != null) _cosmeticScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
    }

    private async Task ApplyCosmeticCssAsync(CoreWebView2 core)
    {
        var script = CosmeticScript(_pageHost);
        if (script == null) return;
        await Run(core, script);
    }

    private string? CosmeticScript(string host)
    {
        if (!BlockingOnHere || host.Length == 0) return null;
        var siteCss = Engine.Blocker.Index.CosmeticCss(host) ?? "";
        var bannerCss = Engine.Settings.HideCookieBanners ? CookieBanners.Css : "";
        if (siteCss.Length == 0 && bannerCss.Length == 0) return null;
        // Site rules only in documents of that site; cookie banners in every frame.
        return "(()=>{const add=(id,css)=>{if(!css||document.getElementById(id))return;const s=document.createElement('style');" +
               "s.id=id;s.textContent=css;(document.head||document.documentElement).appendChild(s);};" +
               $"if(location.hostname==={JsonSerializer.Serialize(host)})add('__bp_cosmetic',{JsonSerializer.Serialize(siteCss)});" +
               $"add('__bp_banners',{JsonSerializer.Serialize(bannerCss)});}})();";
    }

    private static async Task<string?> Run(CoreWebView2 core, string script)
    {
        try
        {
            return await core.ExecuteScriptAsync(script);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // The page went away while the script was on its way.
            return null;
        }
    }

    private async Task CheckReaderableAsync(CoreWebView2 core)
    {
        var result = await Run(core, Reader.IsReaderableScript);
        Readerable = result == "true";
        Notify();
    }

    /// <summary>What to read aloud from this page: the selected text, else the article, else the page's own text.</summary>
    public sealed record SpokenPage(IReadOnlyList<string> Pieces, string Source, string? Language, bool Truncated);

    public async Task<SpokenPage?> GetSpokenPageAsync()
    {
        var core = Core;
        if (core == null || Page != InternalPage.None) return null;
        var language = DecodeJsonString(await Run(core, "document.documentElement.lang||''"));
        var selected = DecodeJsonString(await Run(core, "String(window.getSelection())"));
        if (selected.Trim().Length >= 3)
        {
            var text = ReadAloudText.FromText(selected);
            return new SpokenPage(text.Pieces, "selection", language, text.Truncated);
        }
        if (await ExtractArticleAsync() is { Paragraphs.Count: > 0 } article)
        {
            var text = ReadAloudText.FromParagraphs([article.Title, .. article.Paragraphs]);
            return new SpokenPage(text.Pieces, "article", string.IsNullOrWhiteSpace(article.Lang) ? language : article.Lang, text.Truncated);
        }
        var page = ReadAloudText.FromPageText(DecodeJsonString(await Run(core, "document.body?document.body.innerText:''")));
        return new SpokenPage(page.Pieces, "page", language, page.Truncated);
    }

    private static string DecodeJsonString(string? json)
    {
        if (string.IsNullOrEmpty(json)) return "";
        try
        {
            return JsonSerializer.Deserialize<string>(json) ?? "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>Runs Readability.js on the page. Null when it finds no article.</summary>
    public async Task<Article?> ExtractArticleAsync()
    {
        var core = Core;
        if (core == null) return null;
        var result = await Run(core, Reader.ExtractScript);
        return result == null ? null : Reader.Parse(result, Title);
    }

    private async void OnNewWindowRequested(CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Pop-ups only right after a click or key press, unless the user allowed them for the site
        // (Android design doc 10.1). WebView2's IsUserInitiated is true for timer-driven pop-ups too,
        // so the page script's report of real input decides instead.
        var userAsked = RecentInput && e.IsUserInitiated;
        if (_site.Popups == false || (!userAsked && _site.Popups != true))
        {
            e.Handled = true;
            if (!userAsked) _owner.ShowNote($"Pop-up blocked on {Urls.DisplayHost(Url)}");
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            var tab = _owner.OpenTab(null, select: true, opener: this);
            tab.Opener = new WeakReference<BrowserTab>(this);
            await tab.EnsureViewAsync(_owner.ContentHost);
            e.NewWindow = tab._view!.CoreWebView2;
            e.Handled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// Camera, microphone, location and notifications (FR-19): a saved answer is applied at once;
    /// otherwise the window asks, naming the site. Private windows never save an answer.
    /// </summary>
    private async void OnPermissionRequested(CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs e)
    {
        var kind = e.PermissionKind;
        var capture = kind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone;
        var origin = Urls.Origin(e.Uri);
        if (kind == CoreWebView2PermissionKind.Notifications && (IsPrivate || !WebToasts.Available || !Engine.Settings.WebNotifications))
        {
            // Not offered at all: the site is told no, without a prompt. A toast outlives a private window in Windows' notification list.
            e.State = CoreWebView2PermissionState.Deny;
            return;
        }
        var saved = SitePermissions.Get(Engine.Data.Sites.For(e.Uri), kind);
        if (saved != null)
        {
            if (saved.Value && capture) _captureRequested = true;
            e.SavesInProfile = false;
            e.State = saved.Value ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            return;
        }
        var label = SitePermissions.Label(kind);
        if (label == null) return; // Clipboard, autoplay and the like: WebView2's own defaults.
        var deferral = e.GetDeferral();
        try
        {
            var (allow, remember) = await _owner.AskPermissionAsync(Urls.DisplayHost(e.Uri), label, canRemember: !IsPrivate);
            if (allow && capture && Core == core) _captureRequested = true;
            e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            if (remember && origin.Length > 0)
                _ = Engine.Background(() => Engine.Data.Sites.Put(SitePermissions.Set(Engine.Data.Sites.For(e.Uri), kind, allow)));
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>A site's notification. The engine's own toast is always taken over (it would carry Edge's name); ours is shown only when allowed.</summary>
    private void OnNotificationReceived(CoreWebView2 core, CoreWebView2NotificationReceivedEventArgs e)
    {
        e.Handled = true;
        if (IsPrivate || !Engine.Settings.WebNotifications || SitePermissions.Get(Engine.Data.Sites.For(e.SenderOrigin), CoreWebView2PermissionKind.Notifications) == false) return;
        WebToasts.Show(this, e.SenderOrigin, e.Notification);
    }

    private async Task LoadFaviconAsync(CoreWebView2 core)
    {
        if (Page != InternalPage.None) return;
        try
        {
            // Read through WebView2 rather than fetched again, so private tabs make no extra request.
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Size == 0) return;
            var bytes = new byte[stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }
            stream.Seek(0);
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            Item.IconSource = new ImageIconSource { ImageSource = image };
            // Kept for the new-tab page's top sites, from normal windows only: what the engine already has, never fetched.
            if (!IsPrivate && Urls.IsWeb(core.Source) && stream.Size <= BrowsePocket.Ui.SiteIcons.MaxBytes)
            {
                var host = Urls.Host(core.Source);
                _ = Engine.Background(() => Engine.Icons.Save(host, bytes));
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Item.IconSource = new SymbolIconSource { Symbol = Symbol.World };
        }
    }

    private void SetTitle(string title)
    {
        if (Page != InternalPage.None) return;
        Title = string.IsNullOrWhiteSpace(title) ? Urls.DisplayHost(Url) : title;
        SetHeader(Title);
        if (!IsPrivate && !Loading && Urls.IsWeb(Url))
        {
            var (url, t) = (Url, Title);
            _ = Engine.Background(() => Engine.Data.History.SetTitle(url, t));
        }
        Notify();
    }

    // ---- Hover preview (W-01): the tab's title, address and a picture of the page -----------------

    private readonly TextBlock _tipTitle = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _tipUrl = new() { FontSize = 12, Opacity = 0.7, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Image _tipImage = new() { Width = 260, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, Visibility = Visibility.Collapsed };
    private ToolTip? _tip;
    private BitmapImage? _thumbnail;

    private ToolTip Tip => _tip ??= BuildTip();

    private ToolTip BuildTip()
    {
        var tip = new ToolTip { Content = new StackPanel { Spacing = 4, Children = { _tipImage, _tipTitle, _tipUrl } }, Padding = new Thickness(8) };
        tip.Opened += async (_, _) =>
        {
            // A visible tab is captured fresh; a hidden one shows the picture taken when it was left.
            if (_view?.Visibility == Visibility.Visible) await CaptureThumbnailAsync();
        };
        return tip;
    }

    /// <summary>Takes a small picture of the page for the hover preview. Kept in memory only, never on disk.</summary>
    public async Task CaptureThumbnailAsync()
    {
        var core = Core;
        if (core == null || _suspended || Page != InternalPage.None) return;
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = 260 };
            await image.SetSourceAsync(stream);
            _thumbnail = image;
            _tipImage.Source = image;
            _tipImage.Visibility = Visibility.Visible;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            // The page was busy or went away: the old picture, if any, stays.
        }
    }

    // ---- Screenshots -----------------------------------------------------------------------

    /// <summary>True while the tab shows a web page itself: not an error page, a warning, or Reader view.</summary>
    public bool CanScreenshot => Core != null && Page == InternalPage.None && !IsBlank && !ReaderOpen && !Crashed && !Unresponsive
        && Error == null && InsecureFallbackUrl == null && Imitation == null;

    /// <summary>The part of the page on screen, as a PNG.</summary>
    public async Task<byte[]> CaptureVisibleAsync()
    {
        var core = Core ?? throw new InvalidOperationException("No page to capture.");
        using var stream = new MemoryStream();
        using var target = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, target);
        target.Seek(0);
        await target.AsStreamForRead().CopyToAsync(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// The whole page, also what is scrolled out of sight, as a PNG (the engine's developer protocol draws it).
    /// <c>Cut</c> says the page was longer than one picture can be. <paramref name="scale"/> is the display's.
    /// </summary>
    public async Task<(byte[] Png, bool Cut)> CaptureFullPageAsync(double scale)
    {
        var core = Core ?? throw new InvalidOperationException("No page to capture.");
        using var metrics = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
        var content = metrics.RootElement.GetProperty("cssContentSize");
        var (width, height, cut) = Screenshot.FullPageSize(content.GetProperty("width").GetDouble(), content.GetProperty("height").GetDouble(), scale);
        var request = JsonSerializer.Serialize(new { format = "png", captureBeyondViewport = true, clip = new { x = 0, y = 0, width, height, scale = 1 } });
        using var answer = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", request));
        return (Convert.FromBase64String(answer.RootElement.GetProperty("data").GetString() ?? ""), cut);
    }

    /// <summary>The tab's group id in its window (null for none); BrowserWindow owns the groups themselves.</summary>
    public string? GroupId { get; set; }

    /// <summary>Pinned tabs stay on the left, cannot be accidentally closed with Ctrl+W, and persist in the session.</summary>
    public bool Pinned { get; private set; }

    public bool PlayingAudio => Core?.IsDocumentPlayingAudio ?? false;
    public bool Muted => Core?.IsMuted ?? false;

    public void SetPinned(bool pinned)
    {
        if (Pinned == pinned) return;
        Pinned = pinned;
        Item.IsClosable = !pinned;
        RefreshHeader();
    }

    public void ToggleMute()
    {
        if (Core is not { } core) return;
        core.IsMuted = !core.IsMuted;
        RefreshHeader();
    }

    /// <summary>Raised when the person taps a group's chip to collapse or expand it.</summary>
    public event Action<string>? GroupChipTapped;

    private TabGroup? _group;
    private bool _showsGroupName;
    private int _groupTabCount;
    private string _headerTitle = "";

    /// <summary>Tints the tab with its group's colour and, on the group's first tab, shows the group's name; null clears both.</summary>
    public void ApplyGroupLook(TabGroup? group, bool showName, int groupCount = 0)
    {
        _group = group;
        _showsGroupName = showName;
        _groupTabCount = groupCount;
        RefreshHeader();
    }

    private void RefreshHeader() => SetHeader(_headerTitle.Length > 0 ? _headerTitle : Title);

    private object HeaderContent(string title)
    {
        var playing = PlayingAudio;
        var muted = Muted;
        if (_group == null && !Pinned && !playing && !muted) return title;

        var grid = new Grid { ColumnSpacing = 6 };
        var col = 0;

        if (_group != null)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var rgb = BrowsePocket.Browser.TabGroupColours.Colour(_group.Colour);
            var colour = Windows.UI.Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
            FrameworkElement mark;
            if (_showsGroupName)
            {
                var label = _group.Collapsed && _groupTabCount > 1 ? $"{_group.Name} ({_groupTabCount})" : _group.Name;
                var chip = new Border
                {
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(colour), CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = label, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, MaxWidth = 96, TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
                    },
                };
                var groupId = _group.Id;
                chip.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    GroupChipTapped?.Invoke(groupId);
                };
                ToolTipService.SetToolTip(chip, _group.Collapsed ? "Click to expand group" : "Click to collapse group");
                mark = chip;
            }
            else
            {
                mark = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(colour) };
            }
            Grid.SetColumn(mark, col++);
            grid.Children.Add(mark);
        }

        if (Pinned)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var pin = new FontIcon { Glyph = "\uE718", FontSize = 11, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pin, col++);
            grid.Children.Add(pin);
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, col++);
        grid.Children.Add(text);

        if (muted || playing)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var audio = new FontIcon
            {
                Glyph = muted ? "\uE74F" : "\uE767",
                FontSize = 12,
                Opacity = muted ? 0.65 : 0.9,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTipService.SetToolTip(audio, muted ? "Muted" : "Playing audio");
            Grid.SetColumn(audio, col);
            grid.Children.Add(audio);
        }

        return grid;
    }

    private void SetHeader(string title)
    {
        _headerTitle = title;
        Item.Header = HeaderContent(title);
        // A faint tint of the group's colour over the whole tab, so a group reads as one even when the name is on another tab.
        if (_group != null)
        {
            var rgb = BrowsePocket.Browser.TabGroupColours.Colour(_group.Colour);
            Item.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(64, rgb.R, rgb.G, rgb.B));
        }
        else
        {
            Item.ClearValue(Control.BackgroundProperty);
        }
        _tipTitle.Text = _group != null ? $"{title}  ·  {_group.Name}" : title;
        _tipUrl.Text = Urls.IsWeb(Url) ? Urls.Short(Url) : "";
        _tipUrl.Visibility = _tipUrl.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(Item, Tip);
        var audioSuffix = Muted ? ", muted" : PlayingAudio ? ", playing audio" : "";
        var pinPrefix = Pinned ? "Pinned, " : "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Item,
            pinPrefix + (IsPrivate ? $"{title}, private" : title) + (_group != null ? $", in group {_group.Name}" : "") + audioSuffix);
    }

    private static string Describe(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "This site can't be found. Check the address, or your connection. (HostNameNotResolved)",
        // The engine's own name for the error is kept in the words, so a report says exactly what happened.
        CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.ConnectionAborted => $"You're offline, or the connection dropped. ({status})",
        CoreWebView2WebErrorStatus.Timeout => "The site took too long to answer. (Timeout)",
        _ => $"The page didn't load ({status}).",
    };

    /// <summary>Loads an address. <paramref name="typed"/> marks it as typed in the omnibox, which ranks it higher in suggestions.</summary>
    /// <summary>Marks the tab as showing the saved copy of <paramref name="originalUrl"/>: no scripts, no network. Call before it navigates.</summary>
    public void MarkOffline(string originalUrl) => OfflineOf = originalUrl;

    /// <summary>The page as an MHTML snapshot, for the reading list's offline copy; null when it can't be taken.</summary>
    public async Task<string?> CaptureArchiveAsync()
    {
        if (_view?.CoreWebView2 is not { } core || Page != InternalPage.None || !Urls.IsWeb(Url) || OfflineOf != null) return null;
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.captureSnapshot", "{\"format\":\"mhtml\"}");
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("data").GetString();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or JsonException or KeyNotFoundException or ArgumentException)
        {
            Log($"Snapshot failed: {e.Message}");
            return null;
        }
    }

    /// <summary>True while Home shows the new-tab page over the tab's page; Back returns to that page.</summary>
    private bool _atHome;

    /// <summary>Home without a home page: the tab shows the new-tab page, and the page it showed stays one Back away.</summary>
    public void ShowHome()
    {
        OfflineOf = null;
        Page = InternalPage.None;
        _atHome = _view?.CoreWebView2 is { } core && Urls.IsWeb(core.Source);
        _view?.CoreWebView2?.Stop();
        Url = "";
        Title = "New tab";
        Item.IconSource = new SymbolIconSource { Symbol = Symbol.World };
        Loading = false;
        Error = null;
        Crashed = false;
        Readerable = false;
        Imitation = null;
        SetHeader(Title);
        Notify();
    }

    /// <summary>True when Back leaves Library, Settings or Home for the page the tab showed before.</summary>
    public bool CanReturnToPage => (Page != InternalPage.None || _atHome) && _view?.CoreWebView2?.Source is { Length: > 0 } source && Urls.IsWeb(source);

    public async void Navigate(string url, Grid host, bool typed = false)
    {
        _atHome = false;
        OfflineOf = null;
        var page = PageFor(url);
        if (page != InternalPage.None)
        {
            ShowInternal(page);
            return;
        }
        Page = InternalPage.None;
        Url = url;
        Notify();
        await EnsureViewAsync(host);
        StartNavigation(url, typed);
    }

    private async void StartNavigation(string url, bool typed)
    {
        if (Core is not { } core) return;
        _typed = typed;
        _appNavigation = url;
        // The cookie policy for the site is in place before its first request, not racing it.
        if (Urls.IsWeb(url))
        {
            _site = Engine.Data.Sites.For(url);
            await ApplyCookiePolicyAsync(core);
            await ApplyDarkModeAsync(core);
        }
        if (_view?.CoreWebView2 == core) core.Navigate(url);
    }

    public void GoBack()
    {
        if (CanReturnToPage && _view?.CoreWebView2 is { } core && core.Source is { } source)
        {
            // Back from Library, Settings or Home returns to the page the tab showed before.
            Page = InternalPage.None;
            _atHome = false;
            Url = source;
            Title = core.DocumentTitle;
            SetHeader(Title);
            Notify();
            return;
        }
        _view?.CoreWebView2?.GoBack();
    }

    public void GoForward() => _view?.CoreWebView2?.GoForward();

    public async void ReloadOrStop()
    {
        if (Page != InternalPage.None) return;
        if ((Unresponsive || _waitingForRenderer) && Url.Length > 0)
            ResetView(_owner.ContentHost, Url);
        if (Core is not { } core)
        {
            if (_initialUrl != null)
            {
                await EnsureViewAsync(_owner.ContentHost);
                if (_owner.IsTabVisible(this)) Show(true);
            }
            return;
        }
        if (Crashed)
        {
            Crashed = false;
            core.Reload();
        }
        else if (Loading) core.Stop();
        else core.Reload();
    }

    public void WaitForRenderer()
    {
        Unresponsive = false;
        _waitingForRenderer = true;
        Notify();
    }

    public void Print() => _view?.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);

    public async Task<bool> SavePdfAsync(string path) => _view?.CoreWebView2 != null && await _view.CoreWebView2.PrintToPdfAsync(path, null);

    public void Show(bool visible)
    {
        var shown = visible && Page == InternalPage.None && !IsBlank;
        if (shown)
        {
            _hiddenSince = null;
            Wake();
        }
        else
        {
            _hiddenSince ??= System.Environment.TickCount64;
        }
        if (_view != null) _view.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Focus() => _view?.Focus(FocusState.Programmatic);

    /// <summary>The window's grid column this tab's page sits in: 0 normally; 0 or 2 (left or right) in split view.</summary>
    public int PaneColumn { get; private set; }

    public void SetPane(int column)
    {
        PaneColumn = column;
        if (_view != null) Grid.SetColumn(_view, column);
    }

    public void Close(Grid host)
    {
        if (_view == null) return;
        var view = _view;
        _view = null;
        _browserProcessId = 0;
        host.Children.Remove(view);
        view.Close();
    }

    // ---- Memory: live, suspended, discarded (NFR-06, design doc 7.2) ----------------------------

    private long? _hiddenSince = System.Environment.TickCount64;
    private bool _suspended;
    private int _downloads;

    public TabState State => _view?.CoreWebView2 == null ? TabState.None : _suspended ? TabState.Suspended : TabState.Live;

    /// <summary>True when the tab's page was thrown away to save memory and will reload when shown.</summary>
    public bool Discarded { get; private set; }

    public TabSnapshot Snapshot(bool visible) => new(
        State,
        visible,
        _hiddenSince is { } since ? TimeSpan.FromMilliseconds(System.Environment.TickCount64 - since) : TimeSpan.Zero,
        Core?.IsDocumentPlayingAudio ?? false,
        Loading,
        _downloads > 0,
        IsPrivate,
        _editedDocument || _captureRequested || Engine.Settings.KeepActiveSites.Contains(Urls.Origin(Url), StringComparer.OrdinalIgnoreCase));

    /// <summary>Freezes the hidden page's renderer and asks WebView2 to use less memory. It wakes when shown.</summary>
    public async Task<bool> SuspendAsync()
    {
        var core = Core;
        if (core == null || !TabLifecycle.CanSuspend(Snapshot(_view?.Visibility == Visibility.Visible))) return false;
        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            var suspended = await core.TrySuspendAsync();
            if (Core != core) return false;
            _suspended = suspended;
            if (_view?.Visibility == Visibility.Visible || Snapshot(false).KeepActive) Wake();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log($"Suspend failed: {e.Message}");
            _suspended = false;
        }
        return _suspended;
    }

    private void Wake()
    {
        var core = Core;
        if (core == null) return;
        if (_suspended)
        {
            try
            {
                core.Resume();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                Log($"Resume failed: {e.Message}");
            }
            _suspended = false;
        }
        core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    /// <summary>
    /// Throws the page away and keeps only its address and title, like a tab restored at start-up.
    /// Showing the tab loads the address again; its back and forward list is lost (design doc 7.2).
    /// </summary>
    public bool Discard(Grid host)
    {
        if (Page != InternalPage.None || !Urls.IsWeb(Url) || !TabLifecycle.CanDiscard(Snapshot(_view?.Visibility == Visibility.Visible)))
            return false;
        ResetView(host, Url);
        Discarded = true;
        Notify();
        return true;
    }

    public void ResetAfterBrowserExit(Grid host, uint processId)
    {
        if (_view == null || _browserProcessId != processId) return;
        ResetView(host, Page == InternalPage.None && !IsBlank ? Url : null);
        Crashed = _initialUrl != null;
    }

    private void ResetView(Grid host, string? url)
    {
        _tipImage.Visibility = Visibility.Collapsed;
        Close(host);
        _ready = null;
        _initialUrl = url;
        _suspended = false;
        _cosmeticScriptId = null;
        _zoomScriptId = null;
        _cookieControlsOn = false;
        _cookieTask = Task.CompletedTask;
        _downloadStarted = false;
        _appliedCookieRestriction = null;
        _appliedDark = false;
        Readerable = false;
        ReaderOpen = false;
        Blocked = 0;
        _editedDocument = _captureRequested = _waitingForRenderer = Unresponsive = Crashed = Loading = false;
    }
}

/// <summary>Maps WebView2 permission kinds onto the per-site settings row.</summary>
public static class SitePermissions
{
    public static string? Label(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => "use your camera",
        CoreWebView2PermissionKind.Microphone => "use your microphone",
        CoreWebView2PermissionKind.Geolocation => "know your location",
        CoreWebView2PermissionKind.Notifications => "show notifications",
        CoreWebView2PermissionKind.ClipboardRead => "read your clipboard",
        _ => null,
    };

    public static bool? Get(SiteSettings s, CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => s.Camera,
        CoreWebView2PermissionKind.Microphone => s.Microphone,
        CoreWebView2PermissionKind.Geolocation => s.Location,
        CoreWebView2PermissionKind.Notifications => s.Notifications,
        CoreWebView2PermissionKind.ClipboardRead => s.Clipboard,
        CoreWebView2PermissionKind.Autoplay => s.Autoplay,
        _ => null,
    };

    public static SiteSettings Set(SiteSettings s, CoreWebView2PermissionKind kind, bool? allow) => kind switch
    {
        CoreWebView2PermissionKind.Camera => s with { Camera = allow },
        CoreWebView2PermissionKind.Microphone => s with { Microphone = allow },
        CoreWebView2PermissionKind.Geolocation => s with { Location = allow },
        CoreWebView2PermissionKind.Notifications => s with { Notifications = allow },
        CoreWebView2PermissionKind.ClipboardRead => s with { Clipboard = allow },
        CoreWebView2PermissionKind.Autoplay => s with { Autoplay = allow },
        _ => s,
    };
}
