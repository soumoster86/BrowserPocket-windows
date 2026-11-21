using System.Globalization;

namespace BrowsePocket.Browser;

/// <summary>A video, audio file or stream address a page loaded, which a download manager could fetch.</summary>
/// <param name="Url">The address to download.</param>
/// <param name="Kind">"video", "audio" or "stream" (a playlist that points to the pieces).</param>
/// <param name="Type">The content type the server reported, such as "video/mp4".</param>
/// <param name="Bytes">The full size, or -1 for a stream.</param>
public sealed record MediaFind(string Url, string Kind, string Type, long Bytes)
{
    /// <summary>Two finds are the same file when host and path match, whatever signature the query carries.</summary>
    public string Key => Urls.Host(Url) + Path;

    private string Path
    {
        get
        {
            var start = Url.IndexOf("://", StringComparison.Ordinal) + 3;
            var slash = Url.IndexOf('/', start);
            if (slash < 0) return "/";
            var end = Url.IndexOfAny(['?', '#'], slash);
            return end < 0 ? Url[slash..] : Url[slash..end];
        }
    }

    public string Describe()
    {
        var what = Kind switch { "stream" => "Stream", "audio" => "Audio", _ => "Video" };
        return Bytes < 0 ? $"{what} ({Type})" : $"{what} · {Size(Bytes)}";
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => Math.Max(1, bytes >> 10) + " KB",
    };
}

/// <summary>
/// Decides whether a response a page received is a whole video or audio file worth offering to a
/// download manager. Pieces of an adaptive stream (YouTube's ranged chunks, .ts and .m4s segments)
/// are left out, since downloading one of them gives a few seconds of a film.
/// </summary>
public static class MediaSniffer
{
    /// <summary>Smaller files are sounds and previews, not what someone wants to save.</summary>
    public const long MinBytes = 300_000;

    private static readonly string[] Playlists =
    [
        "application/vnd.apple.mpegurl", "application/x-mpegurl", "audio/mpegurl", "audio/x-mpegurl", "application/dash+xml",
    ];

    private static readonly string[] SegmentMarks = ["videoplayback", "/seg-", "/segment", "fragment", "chunk"];

    /// <summary>A quick test on the content type and address alone, so most responses never need their other headers read.</summary>
    public static bool MightBeMedia(string url, string? contentType)
    {
        var type = contentType ?? "";
        if (type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) return true;
        if (type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) || type.Contains("dash+xml", StringComparison.OrdinalIgnoreCase)) return true;
        // A playlist some servers label with no type or a generic one.
        var path = url.Split('?', '#')[0];
        return type.Length == 0 && (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="contentRange">The Content-Range header of a 206 reply, such as "bytes 0-1023/52428800".</param>
    public static MediaFind? Classify(string url, int status, string? contentType, long? contentLength, string? contentRange)
    {
        if (!Urls.IsWeb(url) || status is not (200 or 206)) return null;
        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        var lowerUrl = url.ToLowerInvariant();
        var path = lowerUrl.Split('?', '#')[0];

        if (Playlists.Contains(type) || path.EndsWith(".m3u8", StringComparison.Ordinal) || path.EndsWith(".mpd", StringComparison.Ordinal))
        {
            // Only a real playlist: a page that merely mentions one has another type.
            return Playlists.Contains(type) || type.Length == 0 ? new MediaFind(url, "stream", type.Length > 0 ? type : "playlist", -1) : null;
        }
        if (!type.StartsWith("video/", StringComparison.Ordinal) && !type.StartsWith("audio/", StringComparison.Ordinal)) return null;
        if (path.EndsWith(".ts", StringComparison.Ordinal) || path.EndsWith(".m4s", StringComparison.Ordinal) || SegmentMarks.Any(lowerUrl.Contains)) return null;

        long? size = contentLength;
        if (status == 206)
        {
            // A partial reply counts only when it starts at the beginning, and then the total is what matters.
            if (!TryRange(contentRange, out var from, out var total) || from != 0) return null;
            // (Content-Length of a partial reply is only the piece, so without a total there is no size to trust.)
            size = total;
        }
        if (size is not { } known || known < MinBytes) return null;
        return new MediaFind(url, type.StartsWith("audio/", StringComparison.Ordinal) ? "audio" : "video", type, known);
    }

    /// <summary>"bytes 0-1023/52428800" gives from 0 and total 52428800; "/*" means the total is not known.</summary>
    private static bool TryRange(string? header, out long from, out long? total)
    {
        from = 0;
        total = null;
        if (header == null) return false;
        var text = header.Trim();
        if (!text.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = text[6..].Split('/');
        if (parts.Length != 2) return false;
        var span = parts[0].Split('-');
        if (span.Length != 2 || !long.TryParse(span[0], NumberStyles.None, CultureInfo.InvariantCulture, out from)) return false;
        if (long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var all)) total = all;
        return true;
    }
}
