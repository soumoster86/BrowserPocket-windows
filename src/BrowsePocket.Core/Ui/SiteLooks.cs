namespace BrowsePocket.Ui;

/// <summary>
/// How a site shows up as a tile on the new-tab page: a short readable name instead of a long page title
/// ("Home - Google Drive" becomes "Google Drive"), and a stable letter avatar in a colour taken from its address.
/// Nothing here touches the network: no favicons are fetched for the tiles.
/// </summary>
public static class SiteLooks
{
    private static readonly string[] Separators = [" - ", " | ", " – ", " — ", " · ", " • ", " :: "];

    private const int MaxName = 22;

    /// <summary>A short name for a tile from the page title and the host, never empty.</summary>
    public static string FriendlyName(string? title, string host)
    {
        var text = (title ?? "").Trim();
        // "(991) YouTube", "[3] Inbox": the notification count in front isn't part of the name.
        while (text.Length > 0 && (text[0] == '(' || text[0] == '['))
        {
            var close = text.IndexOf(text[0] == '(' ? ')' : ']');
            if (close < 0 || close > 7) break;
            text = text[(close + 1)..].TrimStart();
        }
        var parts = SplitOn(text);
        // A "Page - Site" title names the site last; a "Site - slogan" title names it first.
        var fit = parts.Where(p => p.Length is >= 2 and <= MaxName && !p.Contains('@')).ToList();
        if (fit.Count > 0)
        {
            // The part that carries the site's own name ("Google Drive" on drive.google.com) is the name.
            var brand = BrandOf(host);
            if (brand.Length >= 3 && fit.Where(p => Squash(p).Contains(brand)).OrderBy(p => p.Length).FirstOrDefault() is { } named) return named;
            return parts.Count > 1 && fit.Contains(parts[^1]) ? parts[^1] : fit[0];
        }
        return FromHost(host);
    }

    private static List<string> SplitOn(string text)
    {
        var parts = new List<string> { text };
        foreach (var separator in Separators)
            parts = parts.SelectMany(p => p.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        // "Indmoney: Online investing…" — a colon splits off the name when what follows is long.
        parts = parts.SelectMany(p => p.Contains(": ") && p.Length > MaxName ? p.Split(": ", 2, StringSplitOptions.TrimEntries) : [p]).ToList();
        return parts.Where(p => p.Length > 0).ToList();
    }

    /// <summary>The site's own name from its address, lower case and without spaces: "google" for drive.google.com.</summary>
    private static string BrandOf(string host)
    {
        var labels = host.ToLowerInvariant().Replace("www.", "").Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0) return "";
        var main = labels.Length >= 2 ? labels[^2] : labels[0];
        if (labels.Length >= 3 && labels[^2].Length <= 3 && labels[^1].Length == 2) main = labels[^3];
        return main;
    }

    private static string Squash(string text) => new string(text.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>"drive.google.com" becomes "Google Drive"; "youtube.com" becomes "Youtube".</summary>
    public static string FromHost(string host)
    {
        var labels = host.ToLowerInvariant().Replace("www.", "").Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0) return host;
        var main = labels.Length >= 2 ? labels[^2] : labels[0];
        // A country suffix such as co.uk: the name is the label before it.
        if (labels.Length >= 3 && labels[^2].Length <= 3 && labels[^1].Length == 2) main = labels[^3];
        var sub = labels.Length >= 3 && labels[0] != main && labels[0] != "m" ? labels[0] : "";
        var name = sub.Length > 0 && !labels[^2].Equals(sub) ? $"{Capitalise(main)} {Capitalise(sub)}" : Capitalise(main);
        return name;
    }

    private static string Capitalise(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The letter shown in the avatar: the first letter or digit of the name, upper case.</summary>
    public static string Initial(string name)
    {
        foreach (var c in name)
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        return "•";
    }

    /// <summary>A hue 0–359 that is the same every time for the same site, spread evenly over the colour wheel.</summary>
    public static int Hue(string host)
    {
        // FNV-1a: stable across runs and machines, unlike string.GetHashCode.
        var hash = 2166136261u;
        foreach (var c in host.ToLowerInvariant().Replace("www.", ""))
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return (int)(hash % 360);
    }

    /// <summary>The avatar's background and letter colours for light or dark, readable against each other.</summary>
    public static (Rgb Back, Rgb Fore) Avatar(string host, bool dark)
    {
        var hue = Hue(host);
        return dark
            ? (Accents.FromHsl(hue, 0.45, 0.30), Accents.FromHsl(hue, 0.85, 0.88))
            : (Accents.FromHsl(hue, 0.70, 0.88), Accents.FromHsl(hue, 0.65, 0.25));
    }
}
