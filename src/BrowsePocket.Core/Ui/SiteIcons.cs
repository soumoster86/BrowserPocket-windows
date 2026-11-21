using System.Text;

namespace BrowsePocket.Ui;

/// <summary>
/// Site icons for the new-tab page's top sites, kept on this PC (icons\&lt;site&gt;.png in the data folder).
///
/// An icon is saved only from a page you opened in a normal window, from what the web engine already loaded: nothing
/// is fetched for it, so no icon service learns which sites you use. Like history, the icons show where you've been,
/// so clearing history clears them. A site without a saved icon keeps its letter avatar.
/// </summary>
public sealed class SiteIcons(string folder)
{
    /// <summary>Larger than any real favicon; a bigger file isn't an icon worth keeping.</summary>
    public const int MaxBytes = 256 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public string Folder { get; } = folder;

    /// <summary>
    /// The file name for a site: its host without "www.", in lower case, with anything outside letters, digits, dots
    /// and dashes replaced, so a host can never reach outside the folder. Null when there's no usable host.
    /// </summary>
    public static string? FileNameFor(string host)
    {
        var name = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (name.StartsWith("www.", StringComparison.Ordinal)) name = name[4..];
        if (name.Length is 0 or > 253) return null;
        var safe = new StringBuilder(name.Length);
        foreach (var c in name) safe.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-' ? c : '_');
        var result = safe.ToString().Trim('.');
        return result.Length == 0 || result.Contains("..", StringComparison.Ordinal) ? null : result + ".png";
    }

    /// <summary>The saved icon's path for a site, or null when there is none.</summary>
    public string? PathFor(string host) =>
        FileNameFor(host) is { } file && Path.Combine(Folder, file) is var path && File.Exists(path) ? path : null;

    /// <summary>Keeps a site's icon (PNG bytes from the web engine). False when it isn't a PNG or is too large.</summary>
    public bool Save(string host, byte[] png)
    {
        if (FileNameFor(host) is not { } file || png.Length is 0 or > MaxBytes || !png.AsSpan().StartsWith(PngSignature)) return false;
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, file);
        // Unchanged icons aren't rewritten on every visit.
        if (File.Exists(path) && new FileInfo(path).Length == png.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(png)) return true;
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, png);
        File.Move(temp, path, overwrite: true);
        return true;
    }

    /// <summary>Forgets every saved icon (with history).</summary>
    public void Clear()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
    }
}
