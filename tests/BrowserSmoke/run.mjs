import assert from "node:assert/strict";
import { execFileSync, spawn } from "node:child_process";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { serve } from "./fixture.mjs";

const profile = mkdtempSync(join(tmpdir(), "BrowsePocket-smoke-"));
const app = fileURLToPath(new URL("../../src/BrowsePocket.App/bin/x64/Debug/net10.0-windows10.0.19041.0/win-x64/BrowsePocket.exe", import.meta.url));
const extension = fileURLToPath(new URL("./extension", import.meta.url));
const fixture = await serve();
const portProbe = createServer();
await new Promise(resolve => portProbe.listen(0, "127.0.0.1", resolve));
const debugPort = portProbe.address().port;
await new Promise((resolve, reject) => portProbe.close(error => error ? reject(error) : resolve()));
const origin = `http://localhost:${fixture.address().port}`;
const urls = [`${origin}/first`, `${origin}/second`];
let child;

function start(installExtension) {
    const env = {
        ...process.env,
        BP_DATA_DIR: profile,
        BP_EXT_ADD: installExtension ? extension : "",
        BP_FAST_TABS: "600",
        WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${debugPort}`,
    };
    child = spawn(app, [], { env, windowsHide: true });
    child.on("error", error => console.error(error));
}

async function stop() {
    if (!child?.pid || child.exitCode !== null || child.signalCode !== null) return;
    const exited = new Promise(resolve => child.once("exit", resolve));
    child.kill();
    await exited;
}

async function waitFor(label, check) {
    const until = Date.now() + 20_000;
    while (Date.now() < until) {
        const result = await check();
        if (result) return result;
        await delay(250);
    }
    throw new Error(`Timed out waiting for ${label}`);
}

async function pages() {
    try {
        const response = await fetch(`http://127.0.0.1:${debugPort}/json/list`, { signal: AbortSignal.timeout(1000) });
        return (await response.json()).filter(target => target.type === "page");
    } catch {
        return [];
    }
}

async function runOnPage(page, operation) {
    const socket = new WebSocket(page.webSocketDebuggerUrl);
    try {
        await new Promise((resolve, reject) => {
            socket.addEventListener("open", resolve, { once: true });
            socket.addEventListener("error", reject, { once: true });
        });
        let nextId = 0;
        function call(method, params = {}) {
            return new Promise((resolve, reject) => {
                const id = ++nextId;
                const timer = setTimeout(() => {
                    socket.removeEventListener("message", receive);
                    reject(new Error(`DevTools did not answer ${method}`));
                }, 5000);
                function receive(event) {
                    const message = JSON.parse(event.data);
                    if (message.id !== id) return;
                    clearTimeout(timer);
                    socket.removeEventListener("message", receive);
                    if (message.error) reject(new Error(message.error.message));
                    else resolve(message.result);
                }
                socket.addEventListener("message", receive);
                socket.send(JSON.stringify({ id, method, params }));
            });
        }
        const evaluate = async expression => (await call("Runtime.evaluate", { expression, returnByValue: true })).result.value;
        return await operation(call, evaluate);
    } finally {
        socket.close();
    }
}

async function pageAt(url) {
    return waitFor(url, async () => (await pages()).find(page => page.url === url && page.title.startsWith("Smoke ")));
}

function endTestBrowserProcess() {
    execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `
        $folder = Join-Path $env:BP_TEST_PROFILE 'EBWebView'
        $matches = @(Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" |
            Where-Object { $_.CommandLine -match [regex]::Escape($folder) -and $_.CommandLine -notmatch '(?:^|\\s)--type=' })
        if ($matches.Count -ne 1) { throw "Expected one browser process for the test profile" }
        Stop-Process -Id $matches[0].ProcessId -ErrorAction Stop
    `], { env: { ...process.env, BP_TEST_PROFILE: profile }, windowsHide: true });
}

function closeTestAppNormally() {
    execFileSync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", `
        $app = Get-Process -Id $env:BP_TEST_PID
        $deadline = [DateTime]::UtcNow.AddSeconds(10)
        while (-not $app.HasExited -and [DateTime]::UtcNow -lt $deadline) {
            $app.Refresh()
            if (-not $app.HasExited -and $app.MainWindowHandle -ne 0) { [void]$app.CloseMainWindow() }
            [void]$app.WaitForExit(250)
        }
        if (-not $app.HasExited) { throw 'The test windows did not close' }
    `], { env: { ...process.env, BP_TEST_PID: String(child.pid) }, windowsHide: true });
}

try {
    writeFileSync(join(profile, "settings.json"), JSON.stringify({ introSeen: true, extensionsEnabled: true, continueWhereLeftOff: true }));
    const seedSession = () => writeFileSync(join(profile, "session.json"), JSON.stringify({
        windows: urls.map(url => ({ tabs: [{ url, title: "" }], selected: 0 })),
    }));
    seedSession();
    start(true);
    const first = await pageAt(urls[0]);
    await pageAt(urls[1]);

    await waitFor("extension installation", () => {
        try { return readFileSync(join(profile, "debug.log"), "utf8").includes("BP_EXT_ADD: added"); }
        catch { return false; }
    });
    await runOnPage(first, call => call("Page.reload"));
    await waitFor("extension content script", async () =>
        runOnPage(await pageAt(urls[0]), (_, evaluate) => evaluate("!!document.querySelector('#smokeExtension')")));

    await runOnPage(await pageAt(urls[0]), async (call, evaluate) => {
        const { x, y } = await evaluate("({x: signIn.offsetLeft + 6, y: signIn.offsetTop + 6})");
        await call("Input.dispatchMouseEvent", { type: "mousePressed", x, y, button: "left", clickCount: 1 });
        await call("Input.dispatchMouseEvent", { type: "mouseReleased", x, y, button: "left", clickCount: 1 });
        await waitFor("sign-in popup return", () => evaluate("result.value === 'Signed in'"));
    });
    await waitFor("sign-in popup to close", async () => !(await pages()).some(page => page.url.endsWith("/popup")));
    console.log("Passed: extension installation and popup round-trip");

    closeTestAppNormally();
    await waitFor("the old WebView2 instance to exit", async () => (await pages()).length === 0);
    seedSession();
    start(false);
    const restarted = await pageAt(urls[0]);
    await waitFor("the extension after app restart", () =>
        runOnPage(restarted, (_, evaluate) => evaluate("!!document.querySelector('#smokeExtension')")));
    const restartedSecond = await pageAt(urls[1]);
    console.log("Passed: extension persistence after restart");

    endTestBrowserProcess();
    await waitFor("both windows to recover", async () => {
        const current = await pages();
        return urls.every(url => current.some(page => page.url === url && ![restarted.id, restartedSecond.id].includes(page.id)));
    });
    console.log("Passed: two-window engine crash recovery");

    await runOnPage(await pageAt(urls[0]), async (call, evaluate) => {
        await evaluate("document.querySelector('#draft').focus()");
        await call("Input.insertText", { text: "unsent smoke draft" });
        await call("Input.dispatchKeyEvent", { type: "rawKeyDown", modifiers: 2, code: "KeyT", key: "t", windowsVirtualKeyCode: 84 });
        await waitFor("the draft tab to be hidden", () => evaluate("document.hidden"));
        await delay(8500);
        assert.equal(await evaluate("document.querySelector('#draft').value"), "unsent smoke draft");
    });
    console.log("Passed: idle tab retained an unsent draft");
    closeTestAppNormally();
} finally {
    await stop();
    fixture.close();
    console.log(`Test data retained at ${profile}`);
}
