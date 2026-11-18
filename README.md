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

The package lands in `artifacts/msix/`. It is unsigned: the Microsoft Store signs what you upload. To
sideload it, sign it with a certificate the PC trusts (set `AppxPackageSigningEnabled` and
`PackageCertificateThumbprint`). Before submitting, replace the placeholder `Identity Name` and
`Publisher` in `Package.appxmanifest` with the ones Partner Center gives.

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

- Tabs in the title bar, multiple and private windows, session restore, single instance (a second launch hands its link over).
- Omnibox with suggestions from open tabs, bookmarks and history (search-engine suggestions opt-in), search words on results pages.
- History (recorded on each visit, grouped by day, search, delete, clear by time range), bookmarks (star, Ctrl+D, folders, edit, move, delete, HTML import and export), reading list.
- Blocking with per-site switch, JavaScript and pop-ups per site, permission prompts (camera, microphone, location, notifications) with remembered answers, clearing one site's data.
- Pop-ups only right after a real click or key press. WebView2 reports timer-driven pop-ups as user-initiated, so a page script reports trusted input instead.
- Shortcuts work while a page has focus: a script forwards BrowsePocket's own keys, with a per-run secret, because WebView2 keeps keys from XAML accelerators.
- Downloads panel (progress, pause, cancel, show in folder), Downloads folder or ask each time, a confirmation for program files, SmartScreen blocks shown as blocked.
- Reader view with Day, Sepia and Night, text size and serif, scripts off.
- Settings: theme, search engine and custom engines, privacy switches, SmartScreen, clear on exit, site settings, downloads, reader, default browser, backup and restore, About.

Not verified yet:

- The MSIX package hasn't been installed or run; it needs signing first.
- The default-browser registration (registry writes and the Default apps page) hasn't been exercised on this PC.
- Permission prompts and the SmartScreen download block haven't been triggered by a real site.
- Pop-ups opened by a real mouse click haven't been tried.

Known gaps:

- The MSIX is about 96 MB, because it bundles .NET and the Windows App SDK untrimmed. Trimming and a framework-dependent Windows App SDK build are needed to approach the design's 40 MB.
- Reading-list offline copies from Android backups are kept and re-exported, but Windows doesn't make or open them yet.
- No app lock, AI, tab groups or extensions yet.
- Zoom uses WebView2's built-in keys (Ctrl+plus, Ctrl+minus, Ctrl+0, Ctrl+wheel), because the WinUI control has no zoom API.
