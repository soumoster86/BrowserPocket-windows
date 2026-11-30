# BrowsePocket for Windows

The desktop sibling of the Android BrowsePocket app: a private browser on Microsoft Edge WebView2,
with built-in ad and tracker blocking, no account and no analytics. The design is in the Android
repository at `docs/BrowsePocket-Windows-Design.md`.

## Layout

| Path | What |
|---|---|
| `src/BrowsePocket.Core` | Engine-independent logic, ported from the Android app: EasyList parser and rule index, cookie-banner CSS, omnibox parsing and suggestions, reader HTML, bookmarks HTML, the `.browsepocket` backup format, the SQLite database (history, bookmarks, reading list, site settings, search engines, downloads) with backup restore, filter-list updates, default-browser registration entries. No Windows UI or WebView2 types. |
| `src/BrowsePocket.App` | The WinUI 3 app: windows with a tab strip in the title bar, omnibox with suggestions, new-tab page, library, settings, site panel, downloads panel, reader view, private windows, single-instance link hand-over, MSIX manifest. |
| `tests/BrowsePocket.Core.Tests` | xUnit tests: the Android `BlockingTest` and `OmniboxTest` cases, backup and bookmarks formats, the database stores, restore merge and replace, suggestions, download names, command-line parsing, reader HTML. |
| `tools/interop/BackupInterop.java` | Writes and reads backups with exactly the JCE calls of Android's `Backups.kt`, to prove files cross between the two apps. |
| `tools/make-icons.ps1` | Draws the app icon and Store tile images in Dawn rose. |

## Build and run

Requirements: .NET 10 SDK, Windows 10 22H2 or Windows 11, and the WebView2 Evergreen Runtime (part of Windows 11).

```bash
dotnet test tests/BrowsePocket.Core.Tests
```

```bash
dotnet build src/BrowsePocket.App -p:Platform=x64
```

```bash
src/BrowsePocket.App/bin/x64/Debug/net10.0-windows10.0.19041.0/win-x64/BrowsePocket.exe
```

The development build runs unpackaged and keeps its data in `%LOCALAPPDATA%\BrowsePocket`:
`browsepocket.db` (SQLite), `settings.json`, `session.json`, `filters/`, `archives/` and the WebView2 profile in `EBWebView/`.

## MSIX package

```bash
dotnet publish src/BrowsePocket.App -c Release -p:Platform=x64 -p:Packaged=true -r win-x64
```

The package lands in `artifacts/msix/`. Without a certificate it is unsigned, which is what the
Microsoft Store wants: it signs uploads itself. Before submitting, replace the placeholder
`Identity Name` and `Publisher` in `Package.appxmanifest` with the ones Partner Center gives.

To install it on your own PC (sideloading), sign it with a certificate whose subject matches the
manifest's `Publisher` (`CN=SouMoster`), and trust that certificate on the PC:

1. Create a test certificate in your personal store, once (PowerShell):
   `New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=SouMoster" -CertStoreLocation Cert:\CurrentUser\My -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3","2.5.29.19={text}")`
2. Build signed: add `-p:PackageCertificateThumbprint=<thumbprint>` to the publish command.
3. Trust it, once, in an administrator PowerShell, with the exported `.cer`:
   `Import-Certificate -FilePath BrowsePocket-test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople`
4. Install: `Add-AppxPackage <path to .msix>`.

A test certificate is only for your own PCs. For direct downloads others install, use a real
code-signing certificate (for example Azure Trusted Signing), whose subject then becomes the Publisher.

The manifest declares `http`, `https`, the web-page file types and a `browsepocket` command alias,
which is how a packaged browser appears in Settings › Apps › Default apps.

## Default browser

- Packaged: registered by the manifest.
- Unpackaged: Settings › Default browser › "Make BrowsePocket my default browser" writes per-user
  entries under `HKCU\Software\Clients\StartMenuInternet\BrowsePocket`, `HKCU\Software\Classes\BrowsePocketHTML`
  and `BrowsePocketURL`, and `HKCU\Software\RegisteredApplications`, only after the user confirms.

Either way Windows opens Default apps for the user to choose; the app never writes `UserChoice`.

## Backup interop check

The fixture `tests/BrowsePocket.Core.Tests/Fixtures/android-encrypted.browsepocket` was written by the Java tool
and is read by the C# tests (both the format and a full restore into the database). To check the other
direction, write a Windows backup and read it with Java (Android Studio's JBR works):

```bash
BP_INTEROP_OUT=windows.browsepocket dotnet test tests/BrowsePocket.Core.Tests --filter WritesABackupForTheJavaInteropCheck
```

```bash
java tools/interop/BackupInterop.java read tests/BrowsePocket.Core.Tests/bin/Debug/net10.0/windows.browsepocket pocket-test-pw
```

## Status

Built and checked in the running app:

- Tabs in the title bar, multiple and private windows, single instance (a second launch hands its link over).
- Closing a window closes its tabs, and the next start shows the home page. Settings › Home and new tab page › "When
  BrowsePocket starts" can be set to "Continue where I left off", which reopens the last window's tabs. Without it,
  after a crash or a Windows shutdown a bar asks "Restore your tabs?" (Restore or Don't restore); until one is chosen the
  tabs are kept, also across another crash or a normal close (not when history is cleared on exit). When BrowsePocket
  restarts itself (a new engine, a proxy change), the tabs come back without asking. The self-restart wasn't tried.
- Windows open maximised ("restore down" goes back to 1280 x 820). A window made by dragging a tab out keeps the normal size
  so it can sit where the tab was dropped (not tried with a real drag).
- A new tab's address bar is empty, also when the cursor was already in the address bar of the tab before (it used to keep
  that tab's address, because the bar's text isn't refreshed while it has the cursor).
- Closing the selected tab selects the tab to its left (the new first tab when the first one closes, and the left
  neighbour when the last one does). It used to select the one on the right.
- Omnibox with suggestions from open tabs, bookmarks and history (search-engine suggestions opt-in), search words on results pages.
- History (recorded on each visit, including an address a page changes without loading again once it has stayed for a
  second, grouped by day, search, delete, clear by time range), bookmarks (star, Ctrl+D, folders, edit, move, delete, HTML import and export), reading list.
- Clear browsing data (Ctrl+Shift+Delete): history, cookies and site data, cache, saved passwords, the form entries
  the engine remembered (names, addresses and other typed text) and the downloads list, by time range. The engine's
  data is cleared through a hidden view made for the job, so it works with no web page open (before, it was skipped
  then, while the note said it was cleared). From a private window only history and the downloads list are cleared,
  and the note says so. Checked with a local form on a test profile.
- Blocking with per-site switch, JavaScript and pop-ups per site, permission prompts (camera, microphone, location, notifications) with remembered answers, clearing one site's data.
- Pop-ups only right after a real click or key press. WebView2 reports timer-driven pop-ups as user-initiated, so a page script reports trusted input instead.
- Shortcuts work while a page has focus: a script forwards BrowsePocket's own keys, with a per-run secret, because WebView2 keeps keys from XAML accelerators.
- Downloads panel (progress, pause, cancel, show in folder), Downloads folder or ask each time, a confirmation for program files, SmartScreen blocks shown as blocked.
- Blocking and a site's own data calls: WebView2 can only answer a blocked request, not cancel it, so BrowsePocket
  answers with an empty reply. That works like a network error for a third-party tracker, but is a fake success for the
  site's own XHR/fetch call, which broke Netflix playback ("sign-in problem", error D7121-1957-205064) because
  EasyPrivacy lists Netflix's own player-log endpoint. `BlockPolicy` lets that specific HTTPS endpoint and its
  preflight through on Netflix. Other requests still follow the filter lists, including first-party analytics.
- Pages a server sends with an error status are shown, as in other browsers: a site's own "not found" page, and security
  checks such as Cloudflare's "Just a moment…" (sent as 403 or 503, sometimes waiting for a click). The engine reports
  them as failed loads, and BrowsePocket used to cover them with "This page can't be shown (Unknown)". They aren't
  added to history; the page a check lets you through to is. Checked with a local imitation (403, 503, 404) and a public
  Cloudflare test page, which passed on its own.
- Certificate errors: a bad certificate is always refused, but only the page being loaded earns the full-page error
  (now with the certificate wording instead of "you're offline"). A hidden background request to another server just
  fails, as in other browsers: Netflix calls privatecrosspartner.tls.prod.netflix.net, whose private certificate fails
  everywhere, and BrowsePocket used to replace the whole Netflix page with an error for it (`CertificatePolicy`).
- Sign-in pop-ups ("Sign in with Google" and the like): a site opens another site's pop-up, you sign in there, and the
  pop-up hands the result back to the page and closes itself. Two things broke that. A page's `window.close()` wasn't
  handled, so the pop-up tab stayed on Google's "One moment please…" page for good; it now closes, and the tab that
  opened it is selected again. And third-party cookie blocking had Chromium's two compatibility rules switched off
  (its list of sites known to break, and the exception for a sign-in pop-up you interacted with); they are on now.
  Checked with local pages: a tracker's cookie is still not sent back, and a pop-up that posts to its opener and closes
  does both. Not checked against real Google sign-in (it needs a Google account); a site that still fails can be
  allowed third-party cookies from its shield panel.
- Privacy dashboard on the new-tab page (a widget, Settings › Home page widgets, on by default): ads and trackers blocked
  over 7, 30 or 90 days, an estimate of data not downloaded (20 KB per blocked request), the last seven days as a small
  bar chart, the top trackers (and, when there's room, the top sites), and the protections in one line that opens
  Privacy settings. Narrower (one list) when it shares a row with another widget. Counts
  are kept on this PC only (`PrivacyStats`, privacy-stats.json, 90 days plus an all-time total), name sites like
  history does, so clearing history (the button, or "Clear history when the last window closes") removes those names; the
  totals (how many were blocked each day, and in all) name no site and stay, and only "Reset the counts" removes them.
  Private windows never count. Counting can be turned off or reset. Checked by closing a window with clear-on-exit on:
  the daily and all-time totals were unchanged and the 132 site and tracker names were gone.
- Top sites come first on the new-tab page, under the search box, and show each site's own icon. The icon is the one
  the web engine already loaded when you visited the site in a normal window, kept on this PC (icons folder,
  `SiteIcons`); nothing is fetched for it, so no icon service learns your sites. A site not visited since keeps its
  letter avatar. Icons are cleared with history.
- The cursor starts in the address bar: a new tab, a new window, Home and the end of the welcome screens all put it
  there (it used to go to the new-tab page's own search box).
- Dark mode for one site (FR-26): the site panel has "Dark mode for this site". WebView2 has no per-site setting, but
  Chromium's forced dark can be switched on for one tab through the DevTools Protocol (`Emulation.setAutoDarkModeOverride`),
  so it is applied when a navigation starts, from the site's saved choice, with no reload. A page that already has a
  dark design keeps it. Remembered per site, and restored after a restart.
- Tabs on the side (Settings › Appearance › Tabs, Ctrl+Shift+comma, the main menu, a tab's menu or the command
  palette): the tabs in a column down the left, with their icons and titles (248 pixels) or only their icons (56). The
  top row becomes a plain title bar. The hidden `TabView` stays the record of the tabs and the selection, and the column
  mirrors it, so selecting, closing (the row's ×, or the middle button), dragging to reorder, groups (a colour bar, and
  the name as a chip on the first tab that collapses or expands the group) and the tab menu work as in the strip. A
  window that starts with tabs on the side lets the strip load unseen first: a `TabView` that was never loaded doesn't
  select, so the first page wouldn't open. Tabs can't be dragged between windows from the column.
- Keyboard shortcuts (Settings › Keyboard shortcuts): every command (`Shortcuts.Commands`, 47 of them) with its keys and
  a Change button that asks for the new keys, says which command already has them, and moves them; Remove shortcut,
  Reset to the default, and Reset all. Keys that would get in the way are refused: a key without Ctrl or Alt (except
  F1–F12), Ctrl+Alt (AltGr on some keyboards), Ctrl+C/V/X/A/Z/Y, Alt+F4, Alt+Tab and Ctrl+1–9 (tab numbers). Changes
  are kept as `Shortcuts` in settings.json (not in a backup) and take effect at once in every window, including pages
  already open: the page script that hands shortcuts over is re-added for new documents, and the page showing gets
  the new list by message. The main menu, toolbar tooltips and About show the keys as they are.
- Command palette (F2 or Ctrl+Shift+P, or the main menu): a box under the address bar that finds commands (by name,
  other words, or initials: "nt" for New tab), open tabs, bookmarks and recent history (not in private windows), with
  each command's keys, and always offers to go to or search for what was typed. Up, Down and Enter choose. Commands
  that don't apply to the page shown are left out. Checked in a test copy: a changed New tab key (Ctrl+Shift+Y) works
  from a page and Ctrl+T no longer does; Reset all brings Ctrl+T back in a page that was already open; the palette
  lists commands with their keys and finds open tabs and commands; tabs moved to the side, selected, closed and opened
  there, and shown as icons only; and a window started with tabs on the side opens its page. Choosing a palette row
  with Enter or a click wasn't automated (UI Automation can only select a row).
- Tab groups (FR-07): right-click a tab › Add to new group (a name and one of eight colours), Add to group, Remove from
  group, Rename or recolour, Ungroup, Close this group. `TabView` has no groups, so each member tab is tinted with the
  colour, the first one in the strip carries the name as a chip and the others a dot, and members are kept side by side.
  A tab opened from a grouped tab joins its group. Groups belong to a window and are saved with the session. No
  collapsing of a group, and a private window's groups aren't saved (nothing of one is).
- Read aloud (FR-23): Menu › Read aloud, or Ctrl+Shift+U. Reads the selected text, else the article (Reader view's
  extraction, with its title), else the page's own text without its short lines, with a voice installed in Windows
  (`Windows.Media.SpeechSynthesis`, on this PC; nothing is sent anywhere). The next paragraph is prepared while one plays.
  A bar over the page shows "n of N" with previous, pause, next, speed and stop. Settings has the voice (automatic picks
  one that speaks the page's language), the speed and a sample. It stops when the page is left or closed or the app locks.
- Web notifications as Windows toasts (W-09): a site asks permission like for the camera (per site, remembered, changed
  from the shield), and the engine's own Edge-branded toast is replaced by BrowsePocket's: the site's title and body
  (cleaned, length-limited, text only), "from <site>", the site's saved icon when there is one, and a tag so a repeat
  replaces the toast. Clicking one goes back to the tab, or opens the site when the tab is gone. Never in private windows
  (the request is refused without a prompt); one switch in Settings › Privacy turns them all off; a site that sends more
  than five in a minute is held back, with a note.
- Extensions (W-05), off until Settings › Extensions › "Allow extensions" is turned on and BrowsePocket restarted.
  WebView2 installs only unpacked folders (not from the Chrome or Edge stores) and draws no toolbar buttons or pop-ups
  for them, so BrowsePocket adds one from a folder you pick, after showing in plain words what its manifest asks for
  (every website, native messaging, history…, with a warning for the powerful ones), copies it into its own folder, and
  lists, switches off and removes extensions in Settings. Background code and the scripts an extension puts in pages
  work. The installer warns when an extension declares a toolbar button or popup, which WebView2 can't show.
  Extensions are off in private windows. The same name can't be added twice.
- First-run welcome (FR-40): three screens (what BrowsePocket does, theme, accent and address bar position, and Make
  default) over the window on a fresh install only (no settings file yet), once; Skip is on the first two screens, and
  About › "Show the welcome tour" plays it again. Updating an existing install doesn't show it.
- Home button beside Reload (on by default, Alt+Home): the new-tab page in the same tab (Back returns to the page), or
  a web page of your choice. Address bar at the top or the bottom of the window (Settings › Appearance).
- Settings: a search box that keeps only the cards with matching words (labels, switches, choices, buttons), and every
  card folds from its title; folded cards are remembered. Expand all / Collapse all.
- Screenshots (Menu › Take screenshot…, Ctrl+Shift+S): the page as it is on screen is held still over the page; drag
  over it to keep a part, or take the whole page (cut at 16,384 pixels, the engine's limit); copy it or save a PNG. Not
  on BrowsePocket's own pages, error pages or Reader view. The picture is kept in memory only unless saved.
- Saved sessions (Menu › Saved sessions…): this window's web pages, or every window's, kept under a name
  (`saved-sessions.json`, up to 50) with tab groups and pins, and opened later in new windows. They stay when history is
  cleared, aren't in backups, and aren't offered in private windows.
- Save power on battery (Settings › Performance, on by default): while the PC runs on battery or Windows' energy saver
  is on, a hidden tab is paused after 1 minute instead of 5. Nothing is discarded sooner. Checked with
  `BP_FAKE_BATTERY=1` on a plugged-in PC, not on real battery power.
- Secure DNS (Settings › Secure DNS, off by default): the engine looks up addresses over HTTPS with Cloudflare, Google,
  Quad9 or your own service, with no fallback, from the next start. WebView2 has no API for this and ignores the
  command-line switches for it, so BrowsePocket sets `dns_over_https` in the engine's `Local State` file before the
  engine starts (`EngineLocalState`, which keeps everything else in the file). That entry is not a documented
  interface: check it again after a major engine update. BrowsePocket's own requests don't use it.
- Proxy (Settings › Proxy): Windows' proxy settings (default), no proxy, a proxy server (http, https or socks5, with
  addresses to skip) or a PAC script. The engine takes it as start-up switches, so it needs a restart (offered); a
  setting with a problem falls back to Windows' proxy rather than cutting the browser off, and the fields can't carry
  other switches (`ProxySettings`). BrowsePocket's own requests follow it too (with PAC, Windows' settings).
- Themes (Settings › Themes): eight themes that set the accent and paint the new-tab page with a soft gradient (checked
  for text contrast in light and dark), or a picture of your own under a veil. An option colours the tab strip and
  toolbar with the accent. Home, address bar, theme and tint go into a backup; the picture and the proxy don't.
- About BrowsePocket (menu, or Settings › About): versions of the app and the web engine with a "Copy these details"
  button, the protections in force, where the data lives (with the real folder for a packaged install), every
  connection the app makes on its own, keyboard shortcuts and the open-source notices. "How updates work" says what
  updates itself and what doesn't, for the way the copy was installed: the web engine updates through Microsoft; the
  app updates through the Microsoft Store, or by installing a newer package over it when it came from a package file
  (it has no updater of its own and never checks for one).
- Protected video (DRM): Netflix, Prime Video and JioHotstar play in BrowsePocket now. Earlier tests failed (Prime Video's
  `GetWidevineLicense` answered 403; Netflix showed E100/1044, "session expired" D7111-1957-205064 or a spinner;
  PlayReady failed with "Failed to initialize CDM"), so a bar offering "Open in Microsoft Edge" still shows on the
  other streaming sites in `ProtectedVideo`, such as Disney+ and Sony LIV, which haven't been confirmed to play. The
  menu offers Edge for any page. The bar isn't shown in private windows; the menu item there asks first, since Edge
  saves the page in its history.
- Look-alike address warning (Settings › Privacy, on by default): before a page loads, an address made to pass for
  one of about 50 well-known sites (paypa1.com, rnicrosoft.com, a Cyrillic "а" in paypal, paypal.com.sign-in.net,
  paypal.github.io) stops on a page offering the real site or "Continue anyway". Checked on the PC, nothing sent.
- Engine health: if the WebView2 Runtime isn't installed, a page says so with a link to Microsoft and a "Check again"
  button. When Windows installs a newer engine while the app runs, a banner offers "Restart BrowsePocket" (tabs come back).
- Internet Download Manager (only when IDM is installed; private windows too, with a note that IDM keeps its own list): right-click a link, image,
  video or audio for "Download with IDM"; a "Download this video" bar appears when a page loads a whole video or audio
  file or a stream playlist; and Settings can send every download to IDM. IDM is called through its own COM interface
  (`ICIDMLinkTransmitter`) with the page's cookies and address, and shows its usual "Download File Info" window.
  Pieces of adaptive streams (YouTube chunks, `.ts`/`.m4s` segments) are deliberately not offered.
- Accent colour (Settings › Appearance): 11 presets, "Windows accent" (follows Windows) and a custom colour picker.
  Every surface, container and text colour is derived from the accent for light and dark, and checked for readable
  contrast; the original Rose is kept exactly. It changes live in every open window and is part of a backup.
- Split view (menu, Ctrl+Shift+E, right-click a link or a tab): two tabs side by side in one window. The side you
  last clicked is the one the address bar acts on (marked with a ring); a draggable divider resizes the sides
  (double-click for equal). Choosing a tab outside the pair, or closing one, ends the split. Not saved between runs.
- AI (FR-36), with your own OpenAI key: "Summarise this page", "Ask about this page…" (menu) and "Explain with AI"
  for selected text (right-click). A port of the Android client and prompts. The key is encrypted with DPAPI in its
  own file (`ai.json`, never in a backup); a notice says what is sent, once; page text is marked as untrusted data;
  redirects are never followed; nothing is offered in private windows. An answer appears in a side panel with
  "Written by AI. Check it before relying on it."
- Files dragged from Explorer onto the window: a page with an upload box or file input receives them as if dropped
  there (they travel to the page in shared memory, so a site's security policy can't block them; up to 256 MB);
  otherwise each file of a type a browser displays (web page, image, PDF, text, audio, video) opens in its own tab.
  Programs and scripts are never opened. WebView2 inside WinUI doesn't pass file drops to pages by itself.
- New-tab page layout: the date, name and a greeting; a large search box; the weather in a card tinted with the accent;
  "Top sites" as even tiles with a letter avatar in a colour taken from the address and a short name ("Google Drive",
  not "Home - Google Drive"), with nothing fetched for them; then the widgets. It follows the window's width, including
  one side of a split view.
- Home page widgets, in the manner of Vivaldi's dashboard: each is a card with its name and a More options menu (Move
  up, Move down, Widget settings, Remove from home page); Add widget lists them all and adds one at the end. Narrow
  cards sit two to a row from a 720-pixel-wide page, each in the shorter column; News always takes the full width.
  Widgets: Privacy, Weather, News (headlines as cards of one size, three or two across, a page at a time with
  previous/next), Calendar (this month, today marked, weeks starting as in Windows or on Monday or Sunday), Tasks (add,
  tick off, delete; ticked-off ones kept or hidden), Sticky note (yellow, green, blue or pink; saved as you type),
  Currency converter (the ECB's daily rates for 30 currencies from Frankfurter, no key, at most every 6 hours; the
  request names no currency or amount, the sums are done on the PC) and Tip of the day. Each has its switch and
  options in Settings › Home page widgets; the order is `WidgetOrder` in settings.json, and the note and tasks are in
  widgets.json (this PC only, not in a backup; a file that can't be read is never written over). Private windows show
  no widgets. Checked in a test copy with mocked feeds: adding all eight from Add widget, the picker's "on the home
  page" state, converting with the rates, the calendar's today, news pages, adding, ticking and removing tasks, the
  note being saved, Move up, Remove, Widget settings, and the note and tasks coming back after a restart.
- New-tab page weather and headlines (Settings › Home page widgets; both off until chosen): a forecast for a city you
  search for (Open-Meteo, no key; only the place's coordinates are sent, never your location), and text headlines from
  the RSS/Atom feeds you tick (10 presets, or add your own https address). Requests go from this PC with no cookies
  or referrer, at most every 30 minutes, and the last result is cached so the page draws at once. Never in private windows.
- Reader view with Day, Sepia and Night, text size and serif, scripts off.
- Settings: theme, search engine and custom engines, privacy switches, SmartScreen, clear on exit, site settings, downloads, reader, default browser, backup and restore, About.
- Memory (NFR-06), like Chrome's memory saver: a hidden tab is first suspended (frozen in place; it wakes when shown, with
  no reload) after 5 minutes, and only discarded (put away to an address-only row; it reloads when shown) after 30. When
  Windows reports 90% memory in use these become 1 and 15 minutes, and at most one tab is discarded per 30-second check,
  the longest unused first. Private tabs and tabs playing audio, loading or downloading are never discarded.
  A page stays active after an edit or capture request until it loads a new document. Use the site's shield to keep
  that origin active in the background. Settings › Performance › "Free memory from tabs I haven't used for a long time" turns discarding
  off (suspending stays). Checked with the debug clock (`BP_FAST_TABS`) on a PC at 93% memory: a tab revisited after a
  few scaled minutes did not reload, one idle for ~22 scaled minutes did, and discards came one at a time. With three
  heavy tabs, WebView2's private memory went from 381 MB to 352 MB (two suspended) to 218 MB (two discarded).
- Third-party cookies (FR-15): on by default, with a switch in Settings and a per-site exception in
  the shield panel. WebView2 has no setting for it, so the DevTools Protocol command
  `Network.setCookieControls` turns Chromium's own restriction on per tab, before the page's first
  request. Checked against a test server: a cookie set by another site was not sent back when blocked,
  and was sent when the site was excepted (three runs each, same result every time).
- Find on page (FR-21): a Pocket bar (Ctrl+F, F3, Shift+F3, Esc) with a match count and match case.
- Right-click menus (FR-30): Pocket items above WebView2's own: open a link in a new tab or a
  private window, search for the selected text, open or copy an image's address.
- Tabs (W-01, W-02): a right-click menu on each tab (reload, duplicate, move to a new window, close
  others, close); dragging a tab out of the strip makes a window, and dropping it on another
  BrowsePocket window moves it there. A moved tab is re-created from its address; private tabs only
  move between private windows. Tabs show a hover preview (title, address, a picture of the page).
- HTTPS-only (FR-16): when the secure page fails to load, a Pocket page offers the plain http address
  for that host as a deliberate second step.
- New-tab page (FR-08): pinned sites (right-click a tile to pin or unpin), then most-visited sites, and
  a "Continue" card with tabs closed in this window.
- Passwords (FR-42): a switch in Settings, off by default; never in private windows or backups.
- Permissions (FR-19): autoplay joins camera, microphone, location and notifications in the shield panel.
- Zoom (FR-25): Ctrl+plus, Ctrl+minus, Ctrl+0 and Ctrl+wheel, remembered per site (`SiteSettings.TextZoom`),
  with the level and buttons in the shield panel. Private windows keep it only while the window lives.
  The WinUI WebView2 control has no zoom API and Chromium's own zoom can't be read back, so BrowsePocket
  zooms the page with the CSS `zoom` property on the document, which Chromium lays out like browser zoom.
  Viewport units and media queries therefore don't see the zoom, as they would with real browser zoom.
- Share and copy link (FR-27): the Windows share sheet (`DataTransferManager`), and Copy link, in the menu.
- QR code (FR-35): "Send to your phone" shows the page's address as a QR code, made on this PC and not in
  private windows. Checked by decoding the rendered code with an independent reader (ZXing).
- Bookmarks bar (W-06, FR-09): the "Bookmarks bar" folder under the toolbar, shown never, on the new-tab
  page (default) or always (Settings, or Ctrl+Shift+B). Folders open as menus, what doesn't fit goes under
  the » button, and a right-click edits, deletes or opens a bookmark in a new tab or private window.
  "win.bookmarksBar" carries the choice in a backup; Android ignores the key.
- Offline copies (FR-11): adding a page to the reading list also saves an MHTML snapshot
  (`Page.captureSnapshot`) as `archives/<uuid>.mht`, the same name Android uses. The list opens the copy
  with scripts off and every http(s) request refused (the server saw no request when one was opened);
  a button opens the live page. Deleting an item deletes its copy.
- App lock (FR-37): a PIN (salted PBKDF2-SHA256, 210,000 rounds, in `lock.json`, never in a backup) with
  optional Windows Hello. Locks on start, when Windows locks and from the menu; the lock screen covers
  every window, private ones too, and shortcuts do nothing while it shows. Five wrong PINs in a row wait
  30 seconds, then twice as long each time, up to 15 minutes, and the wait survives a restart.
  A forgotten PIN can't be recovered: clear BrowsePocket's data folder.
- Jump list (W-08, FR-35): New tab, New window and New private window on the taskbar icon and the Start
  tile's right-click menu (packaged builds). They are the command-line actions `--new-tab`, `--new-window`
  and `--private-window`, which also work from a terminal.
- Mica (W-10): the title bar and tab strip take the system's Mica backdrop; snap layouts come with the
  system caption buttons.

For tests, a debug build started with `BP_DATA_DIR=<folder>` uses that folder instead of
`%LOCALAPPDATA%\BrowsePocket`, so tests never touch real data; `BP_TRACE=1` logs every exception as
it is thrown.

## Performance

`tools/BlockerBench` measures the blocker with the EasyList and EasyPrivacy files the app downloaded
(about 106,000 network rules):

```bash
dotnet run -c Release --project tools/BlockerBench
```

| Measure | Result | Target (NFR-04) |
|---|---|---|
| Index load (parse and build, off the UI thread) | 180–190 ms | ≤ 300 ms |
| Lookup, 20,000 mixed requests | median 5.8 µs, p99 147 µs | median ≤ 100 µs |
| Index memory | about 14 MB | — |

In the running app (release build, `BP_LOG=1` writes the timings to `debug.log`), a local page with
400 first-party images, the worst case because nothing is blocked early, loaded in a median 523 ms
with blocking on and 525 ms with it off. The request handler took about 36 µs per request on the UI
thread (15 µs with blocking off), so the design's 5% page-load limit holds and the risk in design
section 10 is retired for now. Real sites with more varied addresses still need a check.

For testing the memory policy, a debug build started with `BP_FAST_TABS=30` runs its clock 30 times
faster (5 minutes becomes 10 seconds).

See the [browser smoke checks](tests/BrowserSmoke/README.md) for the packaged app and the automated Debug checks.

Not verified yet:

- The jump list is created only for the packaged app; this was set up in code but its entries haven't been looked at on the taskbar.
- Windows Hello: the prompt opens over the lock screen with the app's message; a successful verification and
  "Windows lock" locking haven't been exercised (the first needs the user, the second would lock this PC).
- Share: the share sheet opens with the page's title and link; no target was used.
- The default-browser registration (registry writes and the Default apps page) hasn't been exercised on this PC.
- Permission prompts and the SmartScreen download block haven't been triggered by a real site.
- The missing-runtime page was shown with a debug switch (`BP_FAKE_NO_RUNTIME=1`) and the update banner with
  `BP_FAKE_ENGINE_UPDATE=1`; neither was seen with a real uninstalled runtime or a real engine update, and the
  banner's "Restart BrowsePocket" button hasn't been pressed. "Continue anyway" and "Go to" on the look-alike
  page weren't pressed either, to avoid loading a real look-alike site.
- IDM: the bar and the "send all downloads" switch were tried against a local test server (IDM took the file, with the
  page's cookie); the right-click "Download with IDM" entries, the multi-file chooser and real video sites weren't.
  Sites that stream in pieces or through `blob:` addresses (YouTube and most TV sites) can't be caught this way.
- AI was tried only against a local stand-in for the OpenAI API (summarise, the consent notice, the Settings card and
  "Test key"); no real key or real OpenAI reply, "Ask" and "Explain" haven't been run, and the Android and Windows
  default model (`gpt-6-luna`) comes from the Android app and wasn't checked.
- Split view: opening a link into it from the right-click menu, dragging the divider, and a tab with an error page
  on the inactive side weren't exercised; the divider has no resize cursor.
- Accent colour: "Windows accent" following a change in Windows' own settings while the app runs wasn't tried.
- File drops were tried with a synthetic Explorer-style drag (an upload zone, a file input, a page without a drop
  zone); a real Explorer drag, folders, a file over 256 MB and dropping onto a split-view side weren't.
- Weather and news were checked against saved real responses (BBC, The Hindu, Open-Meteo) served from a local test
  server: in the environment used for testing, the app process couldn't reach the internet itself (the same code ran
  fine in a plain .NET program), so live requests from the app haven't been seen. Check it on your PC.
- Cursor in the address bar, per-site dark mode, tab groups, read aloud, web notifications, extensions and the
  welcome screens were each checked in the Debug build on a test data folder, with local test pages (a plain light page,
  one with its own dark design, an article, a notification page, a small test extension) and Windows UI Automation.
  Not checked: that a toast click brings the tab forward (the toast can't be reached from outside; only that Windows
  accepted it and stored its text), the toast in the installed (packaged) app, a real notification-sending site, an
  extension from a real source (a password manager, an ad blocker), audio quality and non-English voices in read aloud
  (progress, pause, next and stop were checked, by reading the bar, not by ear), a screen reader on the new bars
  (the bars over the page, like the older Find bar, don't appear in Windows UI Automation from outside), and dragging a
  tab out of a group.
- Dashboard, themes, Home, settings search and About were checked in the Debug build on a test data folder (with
  seeded counts and the saved weather and news responses); the jump from the dashboard to Privacy settings and the
  narrow-window stacking were checked too. A proxy was not tried against a real proxy server: the switches and the
  proxy for BrowsePocket's own requests are covered by tests only. The address bar at the bottom was looked at on the About page; its menus opening upward were not tried.
- Netflix and Prime Video: the cause was seen on the real sites (signed in by the user) by watching the players
  through the engine's local debugging port, and with a local page that asks which DRM systems start. One Debug run
  did play Netflix, most likely luck on the licence server's side; it couldn't be repeated in the signed build.
- The look-alike list is short and fixed (it can miss a brand, and may flag a real site close to a brand's name).
- Pop-ups opened by a real mouse click haven't been tried.
- Tab drag-and-drop (tear-off and moving between windows) and the hover preview weren't confirmed
  with real mouse input: synthetic mouse events don't start a real drag or show tooltips. Moving a
  tab to a new window from its menu, which uses the same code, was confirmed.
- Autoplay depends on WebView2 raising an autoplay permission request; no real site has been tried.
- Saving passwords has not been tried with a real sign-in form.

Known gaps:

- The MSIX is about 96 MB, because it bundles .NET and the Windows App SDK untrimmed. Trimming and a framework-dependent Windows App SDK build are needed to approach the design's 40 MB.
- No drag-and-drop of a link or tab onto the bookmarks bar, no collapsing of tab groups, and no extension toolbar buttons or pop-ups (WebView2 doesn't draw them).
- Zoom is the CSS `zoom` property, not Chromium's browser zoom (see Status), and a zoom change applies to the
  tab where it was made; other tabs on the same site pick it up when they next load.
- An offline copy keeps whatever the page looked like when it was saved, including its zoom.
