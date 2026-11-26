using BrowsePocket.Browser;
using Microsoft.Web.WebView2.Core;

namespace BrowsePocket.App;

/// <summary>
/// Browser extensions (W-05). WebView2 installs only unpacked extension folders (not from the Chrome or Edge stores),
/// runs their background code and the scripts they put in pages, and does not draw their toolbar buttons or pop-ups.
/// So BrowsePocket adds an extension from a folder the person picks, after showing what it can do, and lists, switches
/// off and removes them in Settings. Off until the person turns extensions on, and never in private windows.
/// </summary>
public static class ExtensionsHost
{
    /// <summary>The most an extension folder may hold: enough for a real extension, not for something else in disguise.</summary>
    public const int MaxFiles = 4000;
    public const long MaxBytes = 60L * 1024 * 1024;

    /// <summary>BrowsePocket's own copies of added extensions, so deleting the folder it came from doesn't break it.</summary>
    public static string Folder => Path.Combine(Engine.DataDirectory, "extensions");

    private static Microsoft.UI.Xaml.Controls.WebView2? _holder;
    private static uint _holderProcessId;

    internal static void CloseProfileHolder(uint processId)
    {
        if (_holder is not { } view || _holderProcessId != processId) return;
        _holder = null;
        _holderProcessId = 0;
        if (view.Parent is Microsoft.UI.Xaml.Controls.Panel parent) parent.Children.Remove(view);
        view.Close();
    }

    /// <summary>
    /// The normal profile only exists once a page has been opened. To list or add extensions before that, a small hidden
    /// blank page is made in <paramref name="host"/> and kept for the session: it holds the profile and loads nothing.
    /// </summary>
    public static async Task<bool> EnsureProfileAsync(Microsoft.UI.Xaml.Controls.Panel host)
    {
        if (Engine.NormalProfile != null) return true;
        if (!Engine.StartedExtensions) return false;
        try
        {
            var environment = await Engine.Environment;
            if (Engine.NormalProfile != null) return true; // a tab got there first
            var view = new Microsoft.UI.Xaml.Controls.WebView2 { Visibility = Microsoft.UI.Xaml.Visibility.Collapsed };
            host.Children.Insert(0, view);
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = false;
            options.ProfileName = "Default";
            await view.EnsureCoreWebView2Async(environment, options);
            _holder = view;
            _holderProcessId = view.CoreWebView2.BrowserProcessId;
            Engine.NormalProfile ??= view.CoreWebView2.Profile;
#if DEBUG
            DebugAdd();
#endif
            return true;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            Engine.Log($"Profile for extensions failed: {e.Message}");
            return false;
        }
    }

    public static async Task<IReadOnlyList<CoreWebView2BrowserExtension>> ListAsync()
    {
        if (!Engine.StartedExtensions || Engine.NormalProfile is not { } profile) return [];
        try
        {
            return (await profile.GetBrowserExtensionsAsync()).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Engine.Log($"Listing extensions failed: {e.Message}");
            return [];
        }
    }

    /// <summary>Reads a picked folder's manifest. The problem is in words for the person when it can't be used.</summary>
    public static (ExtensionInfo? Info, string? Problem) Read(string folder)
    {
        var manifest = Path.Combine(folder, "manifest.json");
        if (!File.Exists(manifest))
        {
            var inside = Directory.Exists(folder) ? Directory.GetDirectories(folder).FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json"))) : null;
            return (null, inside != null
                ? $"There's no manifest.json in this folder, but there is one in “{Path.GetFileName(inside)}”. Pick that folder instead."
                : "This folder has no manifest.json, so it isn't an unpacked extension. Unzip the extension and pick the folder that has manifest.json in it.");
        }
        try
        {
            var length = new FileInfo(manifest).Length;
            if (length > ExtensionManifest.MaxBytes) return (null, "That manifest.json is far too large to be an extension's.");
            var info = ExtensionManifest.Parse(File.ReadAllText(manifest), new DirectoryInfo(folder).Name, key => Localised(folder, key));
            return info == null ? (null, "manifest.json isn't one BrowsePocket can read (it needs a name and manifest_version 2 or 3).") : (info, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, "BrowsePocket couldn't read that folder: " + e.Message);
        }
    }

    /// <summary>"__MSG_appName__" from the extension's own _locales (its default language, else English).</summary>
    private static string? Localised(string folder, string key)
    {
        try
        {
            var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")),
                new System.Text.Json.JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = System.Text.Json.JsonCommentHandling.Skip });
            var language = manifest.RootElement.TryGetProperty("default_locale", out var l) ? l.GetString() : "en";
            foreach (var code in new[] { language, "en" })
            {
                if (string.IsNullOrEmpty(code) || code.Contains("..") || code.IndexOfAny(['/', '\\']) >= 0) continue;
                var file = Path.Combine(folder, "_locales", code, "messages.json");
                if (!File.Exists(file) || new FileInfo(file).Length > ExtensionManifest.MaxBytes) continue;
                using var messages = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                foreach (var property in messages.RootElement.EnumerateObject())
                {
                    if (!property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (property.Value.TryGetProperty("message", out var message) && message.GetString() is { } text) return text;
                }
            }
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Extension name lookup failed: {e.Message}");
        }
        return null;
    }

    /// <summary>Copies the extension into BrowsePocket's folder (nothing but ordinary files, within the limits) and installs it. A problem is returned in words.</summary>
    public static async Task<(CoreWebView2BrowserExtension? Extension, string? Problem)> AddAsync(string source, ExtensionInfo info)
    {
        if (!Engine.StartedExtensions) return (null, "Extensions are off. Turn them on and restart BrowsePocket first.");
        if (Engine.NormalProfile is not { } profile) return (null, "BrowsePocket couldn't reach the web engine's profile just now. Try again in a moment.");
        // One at a time, so a double click can't add it twice.
        if (!await Adding.WaitAsync(0)) return (null, "An extension is being added already.");
        var target = Path.Combine(Folder, Guid.NewGuid().ToString("N")[..12]);
        CoreWebView2BrowserExtension? installed = null;
        try
        {
            if ((await ListAsync()).Any(e => e.Name.Equals(info.Name, StringComparison.CurrentCultureIgnoreCase)))
                return (null, $"An extension named “{info.Name}” is already added. Remove it first to add it again.");
            var problem = await Task.Run(() => CopyExtension(source, target));
            if (problem != null)
            {
                TryDelete(target);
                return (null, problem);
            }
            installed = await profile.AddBrowserExtensionAsync(target);
            // WebView2 monitors the installed directory. Keep app metadata beside it.
            await File.WriteAllTextAsync(target + IdFile, installed.Id);
            return (installed, null);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Engine.Log($"Adding an extension failed: {e.Message}");
            if (installed != null)
            {
                try { await installed.RemoveAsync(); }
                catch (Exception rollback) when (rollback is System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    Engine.Log($"Extension cleanup failed: {rollback.Message}");
                    return (installed, "The extension was added, but BrowsePocket couldn't save its installation details.");
                }
            }
            TryDelete(target);
            return (null, "Windows' web engine wouldn't add it: " + e.Message);
        }
        finally
        {
            Adding.Release();
        }
    }

    private static readonly SemaphoreSlim Adding = new(1, 1);

    private const string IdFile = ".browsepocket-id";

    public static async Task<string?> RemoveAsync(CoreWebView2BrowserExtension extension)
    {
        try
        {
            var id = extension.Id;
            await extension.RemoveAsync();
            DeleteCopyOf(id);
            return null;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return "It couldn't be removed: " + e.Message;
        }
    }

    /// <summary>Copies regular files only: a link in the folder (which could point anywhere) is never followed.</summary>
    private static string? CopyExtension(string source, string target)
    {
        var files = 0;
        long bytes = 0;
        string? Copy(DirectoryInfo from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in from.EnumerateFiles())
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (++files > MaxFiles || (bytes += file.Length) > MaxBytes) return "This folder is much bigger than an extension should be, so BrowsePocket won't add it.";
                file.CopyTo(Path.Combine(to, file.Name));
            }
            foreach (var dir in from.EnumerateDirectories())
            {
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (Copy(dir, Path.Combine(to, dir.Name)) is { } problem) return problem;
            }
            return null;
        }
        return Copy(new DirectoryInfo(source), target);
    }

    /// <summary>Deletes the managed copy. Older installs stored the marker inside the extension.</summary>
    private static void DeleteCopyOf(string id)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var dir in Directory.GetDirectories(Folder))
            {
                var sidecar = dir + IdFile;
                var marker = File.Exists(sidecar) ? sidecar : Path.Combine(dir, IdFile);
                if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != id) continue;
                TryDelete(dir);
                if (!Directory.Exists(dir) && marker == sidecar) File.Delete(sidecar);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Extension copy lookup failed: {e.Message}");
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Extension copy not removed: {e.Message}");
        }
    }

#if DEBUG
    /// <summary>Debug builds can add an extension at start-up (BP_EXT_ADD=folder), for tests that can't use the file picker.</summary>
    private static bool _debugAdded;

    public static async void DebugAdd()
    {
        if (System.Environment.GetEnvironmentVariable("BP_EXT_ADD") is not { Length: > 0 } folder || !Engine.StartedExtensions || _debugAdded) return;
        _debugAdded = true;
        var (info, problem) = Read(folder);
        if (info == null) { Engine.Log("BP_EXT_ADD: " + problem); return; }
        var (extension, addProblem) = await AddAsync(folder, info);
        Engine.Log(extension != null ? $"BP_EXT_ADD: added {extension.Name} ({extension.Id})" : "BP_EXT_ADD: " + addProblem);
    }
#endif
}
