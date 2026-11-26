using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace BrowsePocket.App;

/// <summary>
/// Hands downloads to Internet Download Manager through its own COM interface (the one IDM's browser
/// add-ons use), with the page's cookies and address so files behind a sign-in still download.
/// IDM then shows its usual "Download File Info" window.
/// </summary>
public static class IdmService
{
    // ICIDMLinkTransmitter from IDM's type library (IDMan.exe); SendLinkToIDM is its first method.
    [ComImport, Guid("4BD46AAE-C51F-4BF7-8BC0-2E86E33D1873"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILinkTransmitter
    {
        [PreserveSig]
        int SendLinkToIDM([MarshalAs(UnmanagedType.BStr)] string url, [MarshalAs(UnmanagedType.BStr)] string referer,
            [MarshalAs(UnmanagedType.BStr)] string cookies, [MarshalAs(UnmanagedType.BStr)] string data,
            [MarshalAs(UnmanagedType.BStr)] string user, [MarshalAs(UnmanagedType.BStr)] string password,
            [MarshalAs(UnmanagedType.BStr)] string localPath, [MarshalAs(UnmanagedType.BStr)] string localFileName, int flags);
    }

    [ComImport, Guid("AC746233-E9D3-49CD-862F-068F7B7CCCA4")]
    private class LinkTransmitter
    {
    }

    private static bool? _available;

    /// <summary>True when IDM is installed on this PC (its program file is where its registry entry says).</summary>
    public static bool Available => _available ??= FindExe() != null;

    private static string? FindExe()
    {
#if DEBUG
        if (System.Environment.GetEnvironmentVariable("BP_FAKE_NO_IDM") == "1") return null;
#endif
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\DownloadManager", "ExePath", null) is string path && File.Exists(path)) return path;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            Engine.Log($"IDM lookup failed: {e.Message}");
        }
        foreach (var root in new[] { System.Environment.SpecialFolder.ProgramFilesX86, System.Environment.SpecialFolder.ProgramFiles })
        {
            var candidate = Path.Combine(System.Environment.GetFolderPath(root), "Internet Download Manager", "IDMan.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Only web addresses IDM can fetch itself: blob:, data: and file: pages live only inside the browser.</summary>
    public static bool CanHandle(string? url) => Available && url != null && Browser.Urls.IsWeb(url);

    /// <summary>Sends one address to IDM, with this page's cookies and address as referrer. False when IDM didn't take it.</summary>
    public static async Task<bool> SendAsync(CoreWebView2 core, string url, string? referer, bool isPrivate)
    {
        if (!CanHandle(url)) return false;
        var cookies = "";
        try
        {
            var list = await core.CookieManager.GetCookiesAsync(url);
            cookies = string.Join("; ", list.Select(c => $"{c.Name}={c.Value}"));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException)
        {
            if (!isPrivate) Engine.Log($"IDM: cookies not read: {e.Message}");
        }
        return Send(url, referer ?? "", cookies, isPrivate);
    }

    private static bool Send(string url, string referer, string cookies, bool isPrivate)
    {
        try
        {
            var transmitter = (ILinkTransmitter)new LinkTransmitter();
            try
            {
                // Flag 0: IDM shows its own "Download File Info" window, as it does from other browsers.
                var result = transmitter.SendLinkToIDM(url, referer, cookies, "", "", "", "", "", 0);
                if (!isPrivate) Engine.Log($"IDM: sent {Browser.Urls.Host(url)} -> 0x{result:X8}");
                return result >= 0;
            }
            finally
            {
                Marshal.ReleaseComObject(transmitter);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or FileNotFoundException)
        {
            if (!isPrivate) Engine.Log($"IDM: could not send: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }
}
