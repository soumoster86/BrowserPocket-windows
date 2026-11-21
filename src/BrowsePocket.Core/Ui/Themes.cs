namespace BrowsePocket.Ui;

/// <summary>A theme: a name, the accent it brings, and the colours of the new-tab page's background in light and dark.</summary>
public sealed record ThemePreset(string Key, string Name, string Accent, Rgb[] Light, Rgb[] Dark);

/// <summary>
/// Themes (Settings › Themes) make the app livelier than an accent alone: picking one sets the accent and paints the
/// new-tab page with a soft gradient. NONE keeps the plain background. Every gradient is pale in light mode and deep in
/// dark mode, so the page's text keeps its contrast on top of it.
/// </summary>
public static class Themes
{
    public const string None = "NONE";

    private static Rgb[] C(params string[] hex) => hex.Select(Rgb.Parse).ToArray();

    public static readonly IReadOnlyList<ThemePreset> Presets =
    [
        new("DAWN", "Dawn", "ROSE", C("#FFE4EC", "#FFF1E6", "#F3E8FF"), C("#3A1324", "#2A1530", "#1C1426")),
        new("AURORA", "Aurora", "TEAL", C("#DDF7F0", "#E3ECFF", "#F0E4FF"), C("#0B2E2B", "#10213D", "#24143A")),
        new("OCEAN", "Ocean", "BLUE", C("#DCEBFF", "#DFF6FB", "#EAF2FF"), C("#0B1E3A", "#0A2C38", "#101A2E")),
        new("FOREST", "Forest", "GREEN", C("#E2F5E1", "#F1F7DD", "#E4F2EC"), C("#0F2A17", "#1E2A10", "#0E221D")),
        new("SUNSET", "Sunset", "ORANGE", C("#FFE5D6", "#FFEFD2", "#FFE0E6"), C("#3A1A0C", "#3A2508", "#3A0F1C")),
        new("LAVENDER", "Lavender", "PURPLE", C("#EFE4FF", "#F8E6FA", "#E6E8FF"), C("#24153D", "#311638", "#171A3A")),
        new("CITRUS", "Citrus", "AMBER", C("#FFF5CC", "#EEF8D6", "#FFEBD1"), C("#33290A", "#243010", "#33200A")),
        new("MIDNIGHT", "Midnight", "INDIGO", C("#E4E7F5", "#E8ECF7", "#ECE6F5"), C("#0D1024", "#141A33", "#1D1235")),
    ];

    /// <summary>A known theme key, or NONE.</summary>
    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return None;
        var preset = Presets.FirstOrDefault(p => p.Key.Equals(key.Trim(), StringComparison.OrdinalIgnoreCase));
        return preset?.Key ?? None;
    }

    public static ThemePreset? Find(string? key) => Presets.FirstOrDefault(p => p.Key == Normalize(key));

    /// <summary>The gradient for a theme in one mode, or null for NONE.</summary>
    public static Rgb[]? Gradient(string? key, bool dark) => Find(key) is { } theme ? (dark ? theme.Dark : theme.Light) : null;
}
