# BrowsePocket release smoke checks

## Automated Debug checks

Build x64 Debug, then run `node tests/BrowserSmoke/run.mjs` with Node.js 22 or newer on the Windows desktop. It starts a separate browser instance with a disposable profile and a loopback fixture. It checks the sign-in popup round-trip, extension persistence across restart, recovery of two windows after the test browser process exits, and draft retention. The runner prints the location of the test profile for inspection.

## Signed MSIX checks

Build and install the signed x64 MSIX in a test Windows account or VM. Start the fixture from the repo root with `node tests/BrowserSmoke/fixture.mjs`. Use the running BrowsePocket app for each check.

1. **Permissions.** Open `http://localhost:8123/first` and select **Request location**. Choose **Block** without remembering it. The page should report **Location denied (1)**. Reload and select it again. BrowsePocket should prompt again.
2. **Sign-in popup.** Select **Sign in**. The popup should post its result, close, and leave the original page showing **Signed in**.
3. **Private cleanup.** Enable DevTools in Settings. Visit `http://127.0.0.1:8123/private` in a private window and use the console to set `localStorage.setItem("privateCheck", "present")`. Close the last private window. Verify that the visit is absent from history, session restore, and any enabled app diagnostics. Open the same origin in a new private window. The console should return `null` for `localStorage.getItem("privateCheck")`.
4. **Draft protection.** Type into **Draft**, switch tabs, and open the tab manager. The draft tab should be ineligible for manual suspension or discard. Let it pass the automatic discard threshold and confirm the draft is intact. Move to a new document and confirm the tab becomes eligible again. On an ordinary page, repeat with the shield’s **Keep this site active in the background** switch enabled.
5. **Browser-process recovery.** Open `/first` and `/second` in two BrowsePocket windows. End the main WebView2 browser process for the disposable profile in Task Manager. The two windows should stay open and both pages should return. The app fixture and Windows must keep running.
6. **Extension persistence.** Enable extensions and restart. Install the unpacked extension in this test directory via Settings and open `http://localhost:8123/first`. Confirm the page shows **Smoke extension active**. Restart the app and confirm the label returns when you open the fixture. Remove the extension in Settings and reload. The label should disappear.
