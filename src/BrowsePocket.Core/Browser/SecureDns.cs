using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowsePocket.Browser;

/// <summary>
/// Secure DNS (Settings › Secure DNS): the web engine looks up site addresses over an encrypted connection
/// (DNS over HTTPS) with the chosen service, and with no fallback: if the service can't be reached, pages don't load.
/// DEFAULT leaves the lookups to the engine's usual behaviour. Read when BrowsePocket starts.
/// </summary>
public sealed record SecureDnsSettings
{
    public string Mode { get; init; } = "DEFAULT";

    /// <summary>CUSTOM: the service's https address, as the service publishes it (it may end in {?dns}).</summary>
    public string Custom { get; init; } = "";

    public static readonly IReadOnlyList<string> Modes = ["DEFAULT", "CLOUDFLARE", "GOOGLE", "QUAD9", "CUSTOM"];

    private static readonly Dictionary<string, (string Name, string Address)> Services = new()
    {
        ["CLOUDFLARE"] = ("Cloudflare", "https://cloudflare-dns.com/dns-query"),
        ["GOOGLE"] = ("Google", "https://dns.google/dns-query"),
        ["QUAD9"] = ("Quad9", "https://dns.quad9.net/dns-query"),
    };

    /// <summary>A setting with anything unknown replaced, so a hand-edited or newer file can't break start-up.</summary>
    public SecureDnsSettings Normalized()
    {
        var mode = (Mode ?? "").ToUpperInvariant();
        return this with { Mode = Modes.Contains(mode) ? mode : "DEFAULT", Custom = (Custom ?? "").Trim() };
    }

    /// <summary>What is wrong with the setting, in words for the settings page; null when it can be used.</summary>
    public string? Problem()
    {
        var s = Normalized();
        if (s.Mode != "CUSTOM") return null;
        const string wanted = "Enter the service's full address, starting with https://, for example https://dns.example.com/dns-query.";
        if (s.Custom.Any(char.IsWhiteSpace) || !s.Custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return wanted;
        var plain = s.Custom.Replace("{?dns}", "");
        return plain.Contains('{') || !Uri.TryCreate(plain, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0 ? wanted : null;
    }

    /// <summary>The address the engine is told to use, or null to leave lookups as they are (also for a setting with a problem).</summary>
    public string? Address()
    {
        var s = Normalized();
        if (s.Problem() != null) return null;
        return s.Mode == "CUSTOM" ? s.Custom : Services.TryGetValue(s.Mode, out var service) ? service.Address : null;
    }

    /// <summary>The chosen service's name, for the settings and About pages.</summary>
    public string Describe()
    {
        var s = Normalized();
        if (s.Address() == null) return "Windows' DNS";
        return s.Mode == "CUSTOM" ? $"encrypted lookups with {new Uri(s.Custom.Replace("{?dns}", "")).Host}" : $"encrypted lookups with {Services[s.Mode].Name}";
    }
}

/// <summary>
/// The web engine has no setting an app can call for secure DNS; it reads it from its own "Local State" file when it
/// starts. This changes that one entry and leaves everything else in the file as it was (the file also holds the key
/// that unlocks cookies and saved passwords), so it is only ever rewritten whole, from a file that was read correctly.
/// </summary>
public static class EngineLocalState
{
    private const string Entry = "dns_over_https";

    private static readonly JsonSerializerOptions Written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The file's new text with lookups going to <paramref name="address"/> (null: as usual), or null when nothing needs
    /// to change. <paramref name="text"/> is null when there is no file yet. Throws <see cref="JsonException"/> when the
    /// text isn't a JSON object, so it is never written over.
    /// </summary>
    public static string? WithSecureDns(string? text, string? address)
    {
        JsonObject root;
        if (text == null)
        {
            if (address == null) return null;
            root = [];
        }
        else
        {
            root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Not a JSON object.");
        }
        string? Value(string name) => root[Entry] is JsonObject entry && entry[name] is JsonValue value && value.TryGetValue<string>(out var found) ? found : null;
        if (address == null)
        {
            // Only what BrowsePocket sets ("secure") is taken out; anything else there is the engine's own.
            if (Value("mode") != "secure") return null;
            root.Remove(Entry);
        }
        else
        {
            if (Value("mode") == "secure" && Value("templates") == address) return null;
            root[Entry] = new JsonObject { ["mode"] = "secure", ["templates"] = address };
        }
        return root.ToJsonString(Written);
    }

    /// <summary>True when the file at <paramref name="path"/> would have to change.</summary>
    public static bool NeedsChange(string path, string? address) =>
        WithSecureDns(File.Exists(path) ? File.ReadAllText(path) : null, address) != null;

    /// <summary>Writes the choice into the engine's file, replacing it in one step. The engine must not be running.</summary>
    public static void Apply(string path, string? address)
    {
        var next = WithSecureDns(File.Exists(path) ? File.ReadAllText(path) : null, address);
        if (next == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".browsepocket";
        File.WriteAllText(temp, next);
        File.Move(temp, path, overwrite: true);
    }
}
