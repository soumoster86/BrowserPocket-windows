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
public enum InternalPage { None, Library, Settings }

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

    private readonly BrowserWindow _owner;
    private WebView2? _view;
    private Task? _ready;
    private string? _pendingNavigation;
    private string _pageHost = "";
    private SiteSettings _site = new("");
    private string? _cosmeticScriptId;
    private string? _initialUrl;
    private string? _appNavigation;
    private bool _typed;
    private bool _downloadStarted;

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
    public string? Error { get; private set; }
    public bool Readerable { get; private set; }
    public bool ReaderOpen { get; set; }

    /// <summary>The per-site overrides for the page on show, read when its navigation started.</summary>
    public SiteSettings Site => _site;

    public bool BlockingOnHere => Engine.Settings.Blocking && _site.Blocking != false;

    /// <summary>A tab with no address shows the new-tab page and holds no WebView2.</summary>
    public bool IsBlank => Page == InternalPage.None && Url.Length == 0;

    public WebView2? View => _view;

    public CoreWebView2? Core => _view?.CoreWebView2;

    /// <summary>Raised on the UI thread whenever anything the toolbar shows has changed.</summary>
    public event Action<BrowserTab>? Changed;

    private void Notify() => Changed?.Invoke(this);

    public static InternalPage PageFor(string url) => url.ToLowerInvariant() switch
    {
        LibraryUrl or LibraryUrl + "/" => InternalPage.Library,
        SettingsUrl or SettingsUrl + "/" => InternalPage.Settings,
        _ => InternalPage.None,
    };

    public void ShowInternal(InternalPage page)
    {
        Page = page;
        Url = page == InternalPage.Library ? LibraryUrl : SettingsUrl;
        Title = page == InternalPage.Library ? "Library" : "Settings";
        Item.IconSource = new SymbolIconSource { Symbol = page == InternalPage.Library ? Symbol.Library : Symbol.Setting };
        Loading = false;
        Error = null;
        Crashed = false;
        Readerable = false;
        _view?.CoreWebView2?.Stop();
        SetHeader(Title);
        Notify();
    }

    /// <summary>Creates the WebView2 the first time the tab needs it; restored tabs wait until they are selected.</summary>
    public Task EnsureViewAsync(Grid host) => _ready ??= CreateViewAsync(host);

    private async Task CreateViewAsync(Grid host)
    {
        var view = new WebView2 { Visibility = Visibility.Collapsed };
        // Behind the window's own overlays (new-tab page, reader, error panel).
        host.Children.Insert(0, view);
        _view = view;
        var environment = await Engine.Environment;
        var options = environment.CreateCoreWebView2ControllerOptions();
        // Private tabs run InPrivate: nothing they store reaches the normal profile, and WebView2
        // discards it once the last InPrivate view closes (design doc 7.2).
        options.IsInPrivateModeEnabled = IsPrivate;
        options.ProfileName = IsPrivate ? "Private" : "Default";
        await view.EnsureCoreWebView2Async(environment, options);
        Configure(view.CoreWebView2, environment);
        if (_initialUrl != null)
        {
            var url = _initialUrl;
            _initialUrl = null;
            StartNavigation(url, typed: false);
        }
    }

    private void Configure(CoreWebView2 core, CoreWebView2Environment environment)
    {
        var settings = Engine.Settings;
        if (!IsPrivate) Engine.NormalProfile ??= core.Profile;
        core.Settings.IsReputationCheckingRequired = settings.SafeBrowsing;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = !IsPrivate;
        core.Settings.AreHostObjectsAllowed = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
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
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(InputScript);
        core.WebMessageReceived += (_, e) => OnInputMessage(Message(e), topLevel: true);
        // Frames report clicks too (a share button in an embed), but never shortcuts.
        core.FrameCreated += (_, f) => f.Frame.WebMessageReceived += (_, e) => OnInputMessage(Message(e), topLevel: false);

        core.NavigationStarting += OnNavigationStarting;
        core.SourceChanged += (_, _) =>
        {
            if (Page != InternalPage.None) return;
            Url = core.Source;
            Notify();
        };
        core.DocumentTitleChanged += (_, _) => SetTitle(core.DocumentTitle);
        core.HistoryChanged += (_, _) => Notify();
        core.ContentLoading += (_, _) => _ = ApplyCosmeticCssAsync(core);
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
            Error = e.IsSuccess || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled ? Error : Describe(e.WebErrorStatus);
            if (e.IsSuccess) RecordVisit(core.Source, core.DocumentTitle);
            Notify();
            if (e.IsSuccess) await CheckReaderableAsync(core);
        };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync(core);
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += OnPermissionRequested;
        core.DownloadStarting += (_, e) =>
        {
            // A link that turned out to be a download leaves the tab on the page it was on. WebView2
            // may report the navigation as failed before or after this event, so both places clean up.
            _downloadStarted = Loading;
            Loading = false;
            Error = null;
            // A download typed into a new tab leaves the new-tab page showing.
            Url = Urls.IsWeb(core.Source) ? core.Source : "";
            Notify();
            Engine.Downloads.OnDownloadStarting(e, _owner, IsPrivate);
        };
        core.ServerCertificateErrorDetected += (_, e) =>
        {
            // There is no "proceed anyway" (Android design doc 10.1).
            e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
            Error = $"The certificate for {Urls.DisplayHost(e.RequestUri)} isn't trusted ({e.ErrorStatus}). BrowsePocket won't open it.";
            Notify();
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                Crashed = true;
                Loading = false;
                Notify();
            }
        };
        core.ContainsFullScreenElementChanged += (_, _) => _owner.SetFullScreen(core.ContainsFullScreenElement);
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
                   "let last=0;const act=()=>{const t=Date.now();if(t-last>500){last=t;post(n+':act');}};" +
                   "window.addEventListener('pointerdown',e=>{if(e.isTrusted)act();},true);" +
                   "window.addEventListener('keydown',e=>{if(!e.isTrusted)return;" +
                   "const c=(e.ctrlKey?'C':'')+(e.shiftKey?'S':'')+(e.altKey?'A':'')+'+'+e.code;" +
                   "if(top&&k.has(c)){e.preventDefault();e.stopImmediatePropagation();post(n+':'+c);return;}" +
                   "if(e.key!=='Escape')act();},true);})();";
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
        if (body == "act")
        {
            _lastInput = System.Environment.TickCount64;
            return;
        }
        if (topLevel && BrowserWindow.PageShortcutKeys.Contains(body)) _owner.RunPageShortcut(body);
    }

    private void RecordVisit(string url, string title)
    {
        if (IsPrivate || !Urls.IsWeb(url)) return;
        var typed = _typed;
        _typed = false;
        _ = Engine.Background(() => Engine.Data.History.Record(url, title, typed));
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
        if (Engine.Settings.HttpsOnly && uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !Domains.IsLocal(Urls.Host(uri)))
        {
            e.Cancel = true;
            core.Navigate("https://" + uri["http://".Length..]);
            return;
        }
        _site = Urls.IsWeb(uri) ? Engine.Data.Sites.For(uri) : new SiteSettings("");
        // JavaScript per site (FR-19). The setting applies from the next navigation, so a change
        // restarts this one with the right value.
        var scripts = _site.Javascript ?? true;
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
        if (!e.IsRedirected) Blocked = 0;
        if (Page != InternalPage.None) Page = InternalPage.None;
        _pendingNavigation = uri;
        _pageHost = Urls.Host(uri);
        Crashed = false;
        Error = null;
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
        var request = e.Request;
        var uri = request.Uri;
        if (Engine.Settings.Gpc && Urls.IsWeb(uri))
        {
            request.Headers.SetHeader("Sec-GPC", "1");
            request.Headers.SetHeader("DNT", "1");
        }
        if (!BlockingOnHere || _pageHost.Length == 0) return;
        // Main-frame navigations are never blocked, so a user can always reach a site they typed.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && uri == _pendingNavigation) return;
        if (!Engine.Blocker.ShouldBlock(uri, _pageHost, TypeOf(e.ResourceContext, uri))) return;
        e.Response = environment.CreateWebResourceResponse(null, 204, "No Content", "");
        Blocked++;
        Notify();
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
        var origin = Urls.Origin(e.Uri);
        var saved = SitePermissions.Get(Engine.Data.Sites.For(e.Uri), kind);
        if (saved != null)
        {
            e.State = saved.Value ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            return;
        }
        var label = SitePermissions.Label(kind);
        if (label == null) return; // Clipboard, autoplay and the like: WebView2's own defaults.
        var deferral = e.GetDeferral();
        try
        {
            var (allow, remember) = await _owner.AskPermissionAsync(Urls.DisplayHost(e.Uri), label, canRemember: !IsPrivate);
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

    private async Task LoadFaviconAsync(CoreWebView2 core)
    {
        if (Page != InternalPage.None) return;
        try
        {
            // Read through WebView2 rather than fetched again, so private tabs make no extra request.
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Size == 0) return;
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            Item.IconSource = new ImageIconSource { ImageSource = image };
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

    private void SetHeader(string title)
    {
        Item.Header = title;
        ToolTipService.SetToolTip(Item, title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Item, IsPrivate ? $"{title}, private" : title);
    }

    private static string Describe(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "This site can't be found. Check the address, or your connection.",
        CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.ConnectionAborted => "You're offline, or the connection dropped.",
        CoreWebView2WebErrorStatus.Timeout => "The site took too long to answer.",
        _ => $"The page didn't load ({status}).",
    };

    /// <summary>Loads an address. <paramref name="typed"/> marks it as typed in the omnibox, which ranks it higher in suggestions.</summary>
    public async void Navigate(string url, Grid host, bool typed = false)
    {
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

    private void StartNavigation(string url, bool typed)
    {
        _typed = typed;
        _appNavigation = url;
        _view!.CoreWebView2.Navigate(url);
    }

    public void GoBack()
    {
        if (Page != InternalPage.None && _view?.CoreWebView2 is { } core && core.Source is { Length: > 0 } source && Urls.IsWeb(source))
        {
            // Back from Library or Settings returns to the page the tab showed before.
            Page = InternalPage.None;
            Url = source;
            Title = core.DocumentTitle;
            SetHeader(Title);
            Notify();
            return;
        }
        _view?.CoreWebView2?.GoBack();
    }

    public void GoForward() => _view?.CoreWebView2?.GoForward();

    public void ReloadOrStop()
    {
        var core = _view?.CoreWebView2;
        if (core == null || Page != InternalPage.None) return;
        if (Loading) core.Stop();
        else if (Crashed && Url.Length > 0) { Crashed = false; core.Navigate(Url); }
        else core.Reload();
    }

    public void Print() => _view?.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);

    public async Task<bool> SavePdfAsync(string path) => _view?.CoreWebView2 != null && await _view.CoreWebView2.PrintToPdfAsync(path, null);

    public void Show(bool visible)
    {
        if (_view != null) _view.Visibility = visible && Page == InternalPage.None && !IsBlank ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Focus() => _view?.Focus(FocusState.Programmatic);

    public void Close(Grid host)
    {
        if (_view == null) return;
        host.Children.Remove(_view);
        _view.Close();
        _view = null;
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
        _ => null,
    };

    public static bool? Get(SiteSettings s, CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => s.Camera,
        CoreWebView2PermissionKind.Microphone => s.Microphone,
        CoreWebView2PermissionKind.Geolocation => s.Location,
        CoreWebView2PermissionKind.Notifications => s.Notifications,
        _ => null,
    };

    public static SiteSettings Set(SiteSettings s, CoreWebView2PermissionKind kind, bool? allow) => kind switch
    {
        CoreWebView2PermissionKind.Camera => s with { Camera = allow },
        CoreWebView2PermissionKind.Microphone => s with { Microphone = allow },
        CoreWebView2PermissionKind.Geolocation => s with { Location = allow },
        CoreWebView2PermissionKind.Notifications => s with { Notifications = allow },
        _ => s,
    };
}
