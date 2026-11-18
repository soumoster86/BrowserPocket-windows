using System.Runtime.InteropServices;
using System.Text;
using BrowsePocket.Browser;
using Microsoft.Win32;
using Windows.System;

namespace BrowsePocket.App;

/// <summary>
/// Default-browser registration (FR-33, design doc 6.1). An MSIX install is registered by its
/// manifest; an unpackaged build writes per-user entries when the user asks for it. Either way the
/// user makes the choice in Windows Settings: nothing here sets the default by itself.
/// </summary>
public static class DefaultBrowserService
{
    public static bool IsPackaged
    {
        get
        {
            try
            {
                return Windows.ApplicationModel.Package.Current != null;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    public static bool IsRegistered =>
        IsPackaged || Registry.CurrentUser.OpenSubKey(DefaultBrowser.ClientKey + @"\Capabilities") != null;

    /// <summary>True when Windows opens https links with this BrowsePocket.</summary>
    public static bool IsDefault
    {
        get
        {
            var handler = AssociatedExecutable("https");
            var self = System.Environment.ProcessPath;
            return handler != null && self != null && string.Equals(Path.GetFullPath(handler), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Writes the per-user registration of an unpackaged build. Asked for by the user in Settings.</summary>
    public static void Register()
    {
        if (IsPackaged) return;
        var exe = System.Environment.ProcessPath ?? throw new InvalidOperationException("The app's path is unknown.");
        foreach (var entry in DefaultBrowser.Entries(exe))
        {
            using var key = Registry.CurrentUser.CreateSubKey(entry.Key, writable: true);
            key.SetValue(entry.Name ?? "", entry.Value, RegistryValueKind.String);
        }
        SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Removes what <see cref="Register"/> wrote, for an unpackaged build being removed.</summary>
    public static void Unregister()
    {
        if (IsPackaged) return;
        foreach (var key in DefaultBrowser.KeysToRemove) Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        using (var apps = Registry.CurrentUser.OpenSubKey(DefaultBrowser.RegisteredApplicationsKey, writable: true))
            apps?.DeleteValue(DefaultBrowser.AppName, throwOnMissingValue: false);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Opens Default apps at BrowsePocket's own page, where the user picks it.</summary>
    public static async Task OpenSettingsAsync()
    {
        if (!await Launcher.LaunchUriAsync(new Uri(DefaultBrowser.SettingsUri)))
            await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
    }

    private static string? AssociatedExecutable(string protocol)
    {
        uint size = 1024;
        var buffer = new StringBuilder((int)size);
        // ASSOCF_IS_PROTOCOL, ASSOCSTR_EXECUTABLE
        var result = AssocQueryString(0x00001000, 2, protocol, null, buffer, ref size);
        return result == 0 ? buffer.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint AssocQueryString(uint flags, int str, string assoc, string? extra, StringBuilder? output, ref uint size);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
