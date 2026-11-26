using BrowsePocket.Ui;

namespace BrowsePocket.Browser;

/// <summary>A named, coloured set of tabs in one window (FR-07). The Id ties tabs to it; the name and colour are the person's.</summary>
public sealed record TabGroup(string Id, string Name, string Colour, bool Collapsed = false);

/// <summary>The colours a group can have. Each is mid-tone, so white text reads on it and a faint tint of it sits well on a tab in light or dark.</summary>
public static class TabGroupColours
{
    public sealed record Choice(string Key, string Name, double Hue, double Saturation);

    public static readonly IReadOnlyList<Choice> Presets =
    [
        new("BLUE", "Blue", 215, 0.62), new("RED", "Red", 4, 0.62), new("GREEN", "Green", 140, 0.65), new("ORANGE", "Orange", 24, 0.80),
        new("PURPLE", "Purple", 275, 0.45), new("PINK", "Pink", 330, 0.55), new("TEAL", "Teal", 178, 0.80), new("GREY", "Grey", 215, 0.10),
    ];

    private static readonly Rgb White = new(255, 255, 255);

    public static string Normalize(string? key) =>
        Presets.FirstOrDefault(p => p.Key.Equals(key?.Trim(), StringComparison.OrdinalIgnoreCase))?.Key ?? Presets[0].Key;

    public static Rgb Colour(string? key)
    {
        var p = Presets.First(c => c.Key == Normalize(key));
        // Greens, oranges and teals are bright at the same lightness: darken until white text reads on the colour.
        var lightness = 0.40;
        var colour = Accents.FromHsl(p.Hue, p.Saturation, lightness);
        while (lightness > 0.15 && Accents.Contrast(colour, White) < 4.6)
        {
            lightness -= 0.01;
            colour = Accents.FromHsl(p.Hue, p.Saturation, lightness);
        }
        return colour;
    }

    /// <summary>The next colour for a new group: the first one no group in the window uses yet, then round again.</summary>
    public static string Next(IEnumerable<string> inUse)
    {
        var used = inUse.Select(Normalize).ToList();
        return Presets.Select(p => p.Key).FirstOrDefault(k => !used.Contains(k)) ?? Presets[used.Count % Presets.Count].Key;
    }
}

/// <summary>Where tabs sit in the strip so that a group stays together, and which tab carries the group's name.</summary>
public static class TabGroupLayout
{
    public const int MaxNameLength = 24;

    /// <summary>A group name that fits a tab: trimmed, one line, not too long. "Group" when nothing is left.</summary>
    public static string CleanName(string? name)
    {
        var text = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > MaxNameLength) text = text[..MaxNameLength].TrimEnd();
        return text.Length == 0 ? "Group" : text;
    }

    /// <summary>
    /// Where a tab goes when it joins a group: right after the group's last tab. The answer counts positions in the
    /// strip once the tab has been taken out of it; it equals <paramref name="index"/> when the tab can stay where it is.
    /// </summary>
    public static int InsertIndex(IReadOnlyList<string?> groupOfTab, int index, string group)
    {
        var others = groupOfTab.Where((_, i) => i != index).ToList();
        var last = others.FindLastIndex(g => g == group);
        return last < 0 ? index : last + 1;
    }

    /// <summary>For each tab in strip order: true when it is the first of its group, and so shows the group's name.</summary>
    public static IReadOnlyList<bool> FirstOfGroup(IReadOnlyList<string?> groupOfTab)
    {
        var seen = new HashSet<string>();
        return groupOfTab.Select(g => g != null && seen.Add(g)).ToList();
    }

    /// <summary>A saved session's tabs and groups made safe: a tab naming a group that isn't there loses it; names and colours are cleaned.</summary>
    public static (List<TabGroup> Groups, List<string?> TabGroups) Restore(IEnumerable<TabGroup>? saved, IEnumerable<string?> tabGroups)
    {
        var groups = new List<TabGroup>();
        foreach (var g in saved ?? [])
        {
            if (string.IsNullOrWhiteSpace(g.Id) || groups.Any(x => x.Id == g.Id)) continue;
            groups.Add(new TabGroup(g.Id, CleanName(g.Name), TabGroupColours.Normalize(g.Colour), g.Collapsed));
        }
        var ids = groups.Select(g => g.Id).ToHashSet();
        return (groups, tabGroups.Select(g => g != null && ids.Contains(g) ? g : null).ToList());
    }
}
