namespace BrowsePocket.Browser;

/// <summary>
/// Which local files BrowsePocket will show in a tab when the person drops them on the window. Only types a
/// browser displays: web documents, images, PDF, plain text, audio and video. Programs, scripts and shortcuts
/// (.exe, .bat, .lnk…) are never opened, and nothing is ever run.
/// </summary>
public static class LocalFiles
{
    private static readonly HashSet<string> Showable = new(StringComparer.OrdinalIgnoreCase)
    {
        // Web documents
        ".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".webp", ".mhtml", ".mht",
        // Images
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".ico", ".avif",
        // Documents
        ".pdf", ".txt", ".log", ".json", ".xml",
        // Audio and video
        ".mp3", ".m4a", ".wav", ".ogg", ".oga", ".opus", ".flac", ".aac", ".mp4", ".m4v", ".webm", ".ogv", ".mov",
    };

    public static bool CanShow(string path) => Showable.Contains(Path.GetExtension(path));

    /// <summary>The file:/// address for a fully qualified path of a showable type, or null.</summary>
    public static string? ToAddress(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !CanShow(path)) return null;
            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            return null;
        }
    }
}
