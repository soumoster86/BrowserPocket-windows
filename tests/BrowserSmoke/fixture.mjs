import { createServer } from "node:http";
import { pathToFileURL } from "node:url";

export function serve(port = 0) {
    const server = createServer((request, response) => {
        const path = request.url;
        response.setHeader("Content-Type", "text/html; charset=utf-8");
        response.setHeader("Cache-Control", "no-store");
        if (path === "/popup") {
            response.end('<title>Smoke sign-in popup</title><script>opener.postMessage("signed-in", location.origin); close();</script>');
            return;
        }
        if (!["/first", "/second", "/private"].includes(path)) {
            response.writeHead(404).end();
            return;
        }
        response.end(`<!doctype html><title>Smoke ${path.slice(1)}</title>
<button id="signIn">Sign in</button>
<button id="requestLocation">Request location</button>
<output id="result"></output>
<label>Draft <textarea id="draft"></textarea></label>
<script>
document.querySelector("#signIn").onclick = () => open("/popup", "smokeLogin", "popup,width=420,height=320");
const result = document.querySelector("#result");
document.querySelector("#requestLocation").onclick = () => navigator.geolocation.getCurrentPosition(
    () => result.value = "Location allowed", error => result.value = "Location denied (" + error.code + ")");
addEventListener("message", event => {
    if (event.origin === location.origin && event.data === "signed-in") result.value = "Signed in";
});
localStorage.setItem("smoke", "present");
</script>`);
    });
    return new Promise((resolve, reject) => {
        server.once("error", reject);
        server.listen(port, "127.0.0.1", () => resolve(server));
    });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    const server = await serve(8123);
    console.log(`BrowsePocket smoke fixture at http://localhost:${server.address().port}/first`);
}
