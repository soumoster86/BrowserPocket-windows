using System.Security.Cryptography;
using System.Text;

namespace BrowsePocket.Browser;

/// <summary>
/// What BrowsePocket does with a web notification before showing it as a Windows toast (W-09): cleans the text a site
/// supplies and keeps one site from burying the person in toasts. The permission itself is asked per site, as for the
/// camera, and is never given in a private window.
/// </summary>
public static class WebNotifications
{
    public const int MaxTitle = 100;
    public const int MaxBody = 300;

    /// <summary>
    /// A site's text made safe for a toast: no control characters or invisible direction marks, one line per run of
    /// whitespace, at most <paramref name="max"/> characters with an ellipsis. A site can't smuggle in markup because
    /// the toast is built from text only.
    /// </summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new StringBuilder(Math.Min(text.Length, max + 1));
        var space = false;
        foreach (var c in text)
        {
            // Removed outright; only real whitespace separates words.
            if (IsInvisibleMark(c) || (char.IsControl(c) && !char.IsWhiteSpace(c))) continue;
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(c);
            if (builder.Length > max) break;
        }
        var result = builder.ToString();
        if (result.Length <= max) return result;
        // Cut on a character boundary, not inside a surrogate pair.
        var cut = max - 1;
        if (cut > 0 && char.IsHighSurrogate(result[cut - 1])) cut--;
        return result[..cut].TrimEnd() + (char)0x2026;
    }

    /// <summary>
    /// Zero-width space, left-to-right and right-to-left marks, and the embedding and override marks. An override can
    /// make "evil.exe" read as "exe.live", so none of them is passed on.
    /// </summary>
    private static bool IsInvisibleMark(char c) => c is (char)0x200B or (char)0x200E or (char)0x200F or (>= (char)0x202A and <= (char)0x202E) or (>= (char)0x2066 and <= (char)0x2069);

    /// <summary>
    /// A short stable name for "this site's notification with this tag", so a site that sends the same notification
    /// again replaces the toast instead of stacking a second one. Windows limits a tag to 64 characters.
    /// </summary>
    public static string TagFor(string origin, string? tag)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(origin.ToLowerInvariant() + "\n" + (tag ?? "")));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }
}

/// <summary>
/// Holds back a site that sends too many notifications at once: more than <c>Max</c> in <c>Window</c> and the rest are
/// dropped until the site has been quiet. Per site, kept in memory only.
/// </summary>
public sealed class NotificationLimiter(Func<DateTimeOffset> clock, int max = 5, TimeSpan? window = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, Queue<DateTimeOffset>> _recent = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);

    public enum Verdict { Show, Dropped, StartedHolding }

    /// <summary>The verdict for one more notification from <paramref name="origin"/>. StartedHolding is the first one dropped, so the person can be told once.</summary>
    public Verdict Check(string origin)
    {
        var now = clock();
        if (!_recent.TryGetValue(origin, out var times)) _recent[origin] = times = new Queue<DateTimeOffset>();
        while (times.Count > 0 && now - times.Peek() > _window) times.Dequeue();
        if (times.Count >= max)
        {
            // Dropped ones count too, so a site that keeps pushing stays held until it stops.
            times.Enqueue(now);
            return _held.Add(origin) ? Verdict.StartedHolding : Verdict.Dropped;
        }
        _held.Remove(origin);
        times.Enqueue(now);
        return Verdict.Show;
    }
}
