using System.Text.RegularExpressions;

namespace BrowsePocket.Browser;

/// <summary>File names and safety words for downloads and saved pages (Android FileNames and DownloadRisk).</summary>
public static partial class DownloadFiles
{
    [GeneratedRegex(@"[\\/:*?""<>|\u0000-\u001F]")]
    private static partial Regex Illegal();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Names Windows reserves for devices; a file may not be called that, whatever its extension.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Files that run code when opened (design doc 6.4): the desktop counterpart of Android's APK
    /// warning. SmartScreen and Defender check them too; this adds a plain-words confirmation.
    /// </summary>
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "msi", "msix", "msixbundle", "appx", "appxbundle", "appinstaller", "bat", "cmd", "com", "ps1", "psm1", "vbs", "vbe",
        "js", "jse", "wsf", "wsh", "hta", "lnk", "scr", "pif", "cpl", "reg", "jar", "dll", "msp", "application", "url", "iso", "img", "vhd", "vhdx",
    };

    /// <summary>"A page: with &lt;odd&gt; chars" becomes "A page with odd chars"; an empty name becomes the fallback.</summary>
    public static string Clean(string name, string fallback = "download", int maxLength = 120)
    {
        var cleaned = Spaces().Replace(Illegal().Replace(name, " "), " ").Trim().Trim('.').Trim();
        if (cleaned.Length > maxLength)
        {
            var ext = Path.GetExtension(cleaned);
            cleaned = ext.Length is > 0 and <= 10 ? cleaned[..(maxLength - ext.Length)].TrimEnd() + ext : cleaned[..maxLength].TrimEnd();
        }
        if (cleaned.Length == 0) return fallback;
        return Reserved.Contains(Path.GetFileNameWithoutExtension(cleaned)) ? "_" + cleaned : cleaned;
    }

    public static string Pdf(string title) => Clean(title, "page", 80) + ".pdf";

    /// <summary>A path in <paramref name="directory"/> that no file has yet: "report.pdf", then "report (1).pdf".</summary>
    public static string Unique(string directory, string fileName)
    {
        var name = Clean(fileName);
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var path = Path.Combine(directory, name);
        for (var i = 1; File.Exists(path) && i < 10_000; i++) path = Path.Combine(directory, $"{stem} ({i}){ext}");
        return path;
    }

    public static bool IsProgram(string fileName) =>
        ProgramExtensions.Contains(Path.GetExtension(fileName).TrimStart('.'));

    /// <summary>"1.4 MB", "820 KB", "12 bytes".</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 0 => "",
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.00} GB",
    };
}
