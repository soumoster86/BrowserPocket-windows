namespace BrowsePocket.Browser;

/// <summary>One registry value: Key under HKEY_CURRENT_USER, Name (null = the key's default value), Value.</summary>
public sealed record RegistryValue(string Key, string? Name, string Value);

/// <summary>
/// The registry entries that make an unpackaged BrowsePocket a default-browser candidate (design doc
/// 6.1), per user, no admin rights. Windows then lists it in Settings › Default apps, where the user
/// chooses it; nothing here sets the default itself, and the UserChoice keys are never touched.
/// The MSIX package declares the same associations in its manifest instead.
/// </summary>
public static class DefaultBrowser
{
    public const string AppName = "BrowsePocket";
    public const string HtmlProgId = "BrowsePocketHTML";
    public const string UrlProgId = "BrowsePocketURL";
    public const string ClientKey = @"Software\Clients\StartMenuInternet\BrowsePocket";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";

    public static readonly IReadOnlyList<string> FileTypes = [".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".webp"];
    public static readonly IReadOnlyList<string> Protocols = ["http", "https"];

    /// <summary>Opens BrowsePocket's own page in Default apps, where Windows 11 offers "Set default".</summary>
    public const string SettingsUri = "ms-settings:defaultapps?registeredAppUser=BrowsePocket";

    /// <summary>
    /// The command Windows runs. "--single-argument" tells BrowsePocket that everything after it is
    /// one address or path, so an address with spaces or quotes can't be read as extra switches.
    /// </summary>
    public static string Command(string exePath) => $"\"{exePath}\" --single-argument %1";

    public static IReadOnlyList<RegistryValue> Entries(string exePath)
    {
        var icon = $"\"{exePath}\",0";
        var command = Command(exePath);
        var capabilities = ClientKey + @"\Capabilities";
        var list = new List<RegistryValue>
        {
            new(ClientKey, null, AppName),
            new(ClientKey + @"\DefaultIcon", null, icon),
            new(ClientKey + @"\shell\open\command", null, $"\"{exePath}\""),
            new(capabilities, "ApplicationName", AppName),
            new(capabilities, "ApplicationDescription", "A private web browser with built-in ad and tracker blocking."),
            new(capabilities, "ApplicationIcon", icon),
            new(capabilities + @"\StartMenu", "StartMenuInternet", AppName),
            new(RegisteredApplicationsKey, AppName, capabilities),
        };
        foreach (var protocol in Protocols) list.Add(new(capabilities + @"\URLAssociations", protocol, UrlProgId));
        foreach (var type in FileTypes) list.Add(new(capabilities + @"\FileAssociations", type, HtmlProgId));
        foreach (var (progId, description, isUrl) in new[] { (HtmlProgId, "BrowsePocket HTML Document", false), (UrlProgId, "BrowsePocket URL", true) })
        {
            var key = @"Software\Classes\" + progId;
            list.Add(new(key, null, description));
            if (isUrl) list.Add(new(key, "URL Protocol", ""));
            list.Add(new(key + @"\Application", "ApplicationName", AppName));
            list.Add(new(key + @"\Application", "ApplicationIcon", icon));
            list.Add(new(key + @"\DefaultIcon", null, icon));
            list.Add(new(key + @"\shell\open\command", null, command));
        }
        return list;
    }

    /// <summary>The keys to delete when unregistering, deepest first; RegisteredApplications loses only our value.</summary>
    public static IReadOnlyList<string> KeysToRemove =>
        [ClientKey, @"Software\Classes\" + HtmlProgId, @"Software\Classes\" + UrlProgId];

    /// <summary>
    /// Reads the address or file Windows passed on the command line. Returns a web address, a
    /// file:/// address for a local file of a type BrowsePocket opens, or null.
    /// </summary>
    public static string? FromCommandLine(IReadOnlyList<string> args)
    {
        string? raw = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--single-argument")
            {
                raw = string.Join(' ', args.Skip(i + 1));
                break;
            }
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) raw ??= args[i];
        }
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim().Trim('"');
        if (Urls.IsWeb(raw) && Urls.Host(raw).Length > 0) return raw.Replace(" ", "%20");
        if (UrlInput.ToAddress(raw) is { } address) return address;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile && IsOpenableFile(uri.LocalPath)) return uri.AbsoluteUri;
        try
        {
            var full = Path.GetFullPath(raw);
            if (Path.IsPathFullyQualified(raw) && IsOpenableFile(full)) return new Uri(full).AbsoluteUri;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return null;
    }

    private static bool IsOpenableFile(string path) =>
        FileTypes.Contains(Path.GetExtension(path).ToLowerInvariant()) || Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
}
