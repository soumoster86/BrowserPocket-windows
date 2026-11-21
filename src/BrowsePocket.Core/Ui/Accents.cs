using System.Globalization;

namespace BrowsePocket.Ui;

/// <summary>A colour as three bytes.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static Rgb Parse(string hex) => new(
        byte.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
        byte.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
}

/// <summary>
/// The colours the app is drawn with for one theme, all derived from one accent: three surfaces, the
/// accent itself (Primary), text on the accent's container, a line colour, a quiet text colour, and the
/// seven shades Windows controls take their accent from.
/// </summary>
public sealed record Palette(
    Rgb Background, Rgb Surface, Rgb Container, Rgb OnContainer, Rgb Primary, Rgb Outline, Rgb Muted,
    Rgb Accent, Rgb Light1, Rgb Light2, Rgb Light3, Rgb Dark1, Rgb Dark2, Rgb Dark3);

/// <summary>One accent the person can pick.</summary>
public sealed record AccentChoice(string Key, string Name, double Hue, double Chroma);

/// <summary>
/// Accent colours (Settings › Appearance). A choice is a preset key such as "BLUE", "WINDOWS" (follow the
/// Windows accent) or a "#RRGGBB" colour of the person's own. "ROSE" is BrowsePocket's original colour
/// set, kept exactly; every other accent is a palette built from a hue so the same surfaces, containers and
/// text colours follow it in light and dark.
/// </summary>
public static class Accents
{
    public const string Default = "ROSE";
    public const string Windows = "WINDOWS";

    public static readonly IReadOnlyList<AccentChoice> Presets =
    [
        new("ROSE", "Rose", 331, 1), new("RED", "Red", 4, 1), new("ORANGE", "Orange", 22, 1), new("AMBER", "Amber", 42, 1),
        new("GREEN", "Green", 140, 1), new("TEAL", "Teal", 175, 1), new("BLUE", "Blue", 215, 1), new("INDIGO", "Indigo", 245, 1),
        new("PURPLE", "Purple", 280, 1), new("SLATE", "Slate", 215, 0.28), new("GRAPHITE", "Graphite", 0, 0),
    ];

    /// <summary>A valid choice, or the default when the text isn't one (an old backup, a typo in a file).</summary>
    public static string Normalize(string? choice)
    {
        if (string.IsNullOrWhiteSpace(choice)) return Default;
        var text = choice.Trim();
        if (text.Equals(Windows, StringComparison.OrdinalIgnoreCase)) return Windows;
        if (TryParseHex(text, out var rgb)) return rgb.Hex;
        var preset = Presets.FirstOrDefault(p => p.Key.Equals(text, StringComparison.OrdinalIgnoreCase));
        return preset?.Key ?? Default;
    }

    public static bool TryParseHex(string text, out Rgb rgb)
    {
        rgb = default;
        if (text.Length != 7 || text[0] != '#' || !text.AsSpan(1).ToString().All(Uri.IsHexDigit)) return false;
        rgb = Rgb.Parse(text);
        return true;
    }

    /// <summary>A name for the settings page: "Blue", "Windows accent" or "Custom #3A7BD5".</summary>
    public static string NameOf(string choice)
    {
        var normal = Normalize(choice);
        if (normal == Windows) return "Windows accent";
        if (normal.StartsWith('#')) return "Custom " + normal;
        return Presets.First(p => p.Key == normal).Name;
    }

    /// <summary>The palette for a choice in one theme. <paramref name="windowsAccent"/> is read from Windows by the caller.</summary>
    public static Palette Build(string choice, bool dark, Rgb? windowsAccent = null)
    {
        var normal = Normalize(choice);
        if (normal == Default) return dark ? RoseDark : RoseLight;
        double hue, chroma;
        if (normal == Windows || normal.StartsWith('#'))
        {
            var seed = normal == Windows ? windowsAccent ?? Rgb.Parse("#0078D4") : Rgb.Parse(normal);
            var (h, s, _) = ToHsl(seed);
            // A grey seed still gets some colour in its surfaces, so the app doesn't turn lifeless.
            (hue, chroma) = (h, Math.Clamp(s, 0.25, 1));
        }
        else
        {
            var preset = Presets.First(p => p.Key == normal);
            (hue, chroma) = (preset.Hue, preset.Chroma);
        }
        return dark ? Dark(hue, chroma) : Light(hue, chroma);
    }

    private static Palette Light(double h, double c)
    {
        var background = FromHsl(h, c, 0.985);
        // Yellow and cyan are bright even when dark-ish: darken the accent until text in it reads on white.
        var lightness = 0.40;
        var primary = FromHsl(h, 0.55 * c, lightness);
        while (lightness > 0.12 && Contrast(primary, Rgb.Parse("#FFFFFF")) < 4.8)
        {
            lightness -= 0.01;
            primary = FromHsl(h, 0.55 * c, lightness);
        }
        return new Palette(
            Background: background, Surface: Rgb.Parse("#FFFFFF"), Container: FromHsl(h, c, 0.925),
            OnContainer: FromHsl(h, c, 0.12), Primary: primary, Outline: FromHsl(h, 0.22 * c, 0.88), Muted: FromHsl(h, 0.10 * c, 0.30),
            Accent: primary, Light1: FromHsl(h, 0.55 * c, lightness + 0.07), Light2: FromHsl(h, 0.55 * c, lightness + 0.14), Light3: FromHsl(h, c, 0.85),
            Dark1: FromHsl(h, 0.55 * c, lightness - 0.07), Dark2: FromHsl(h, 0.6 * c, lightness - 0.16), Dark3: FromHsl(h, c, 0.12));
    }

    private static Palette Dark(double h, double c)
    {
        var primary = FromHsl(h, c, 0.85);
        var onContainer = FromHsl(h, c, 0.925);
        // Greens and yellows are bright at the same lightness: darken the container until the text on it reads.
        var lightness = 0.33;
        var container = FromHsl(h, 0.5 * c, lightness);
        while (lightness > 0.10 && Contrast(onContainer, container) < 4.8)
        {
            lightness -= 0.01;
            container = FromHsl(h, 0.5 * c, lightness);
        }
        return new Palette(
            Background: FromHsl(h, 0.20 * c, 0.08), Surface: FromHsl(h, 0.15 * c, 0.11), Container: container,
            OnContainer: onContainer, Primary: primary, Outline: FromHsl(h, 0.10 * c, 0.30), Muted: FromHsl(h, 0.10 * c, 0.80),
            Accent: primary, Light1: FromHsl(h, c, 0.89), Light2: FromHsl(h, c, 0.925), Light3: FromHsl(h, c, 0.96),
            Dark1: FromHsl(h, c, 0.78), Dark2: FromHsl(h, 0.6 * c, 0.63), Dark3: FromHsl(h, 0.45 * c, 0.43));
    }

    // BrowsePocket's own "dawn rose", as on Android (ui/theme/Theme.kt).
    private static readonly Palette RoseLight = new(
        Rgb.Parse("#FFF8F9"), Rgb.Parse("#FFFFFF"), Rgb.Parse("#FFD9E4"), Rgb.Parse("#3E0021"), Rgb.Parse("#9C3A66"), Rgb.Parse("#E8D7DC"), Rgb.Parse("#514347"),
        Rgb.Parse("#9C3A66"), Rgb.Parse("#B5527E"), Rgb.Parse("#CF6E98"), Rgb.Parse("#FFB0CC"), Rgb.Parse("#7F2650"), Rgb.Parse("#5F1137"), Rgb.Parse("#3E0021"));

    private static readonly Palette RoseDark = new(
        Rgb.Parse("#191113"), Rgb.Parse("#21191C"), Rgb.Parse("#7E294F"), Rgb.Parse("#FFD9E4"), Rgb.Parse("#FFB0CC"), Rgb.Parse("#514347"), Rgb.Parse("#D5C2C6"),
        Rgb.Parse("#FFB0CC"), Rgb.Parse("#FFC4D8"), Rgb.Parse("#FFD9E4"), Rgb.Parse("#FFECF1"), Rgb.Parse("#E895B4"), Rgb.Parse("#CF6E98"), Rgb.Parse("#9C3A66"));

    /// <summary>Hue 0–360, saturation and lightness 0–1.</summary>
    public static (double H, double S, double L) ToHsl(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max == min) return (0, 0, l);
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    public static Rgb FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360;
        s = Math.Clamp(s, 0, 1);
        l = Math.Clamp(l, 0, 1);
        if (s == 0) return Gray(l);
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        return new Rgb(Channel(p, q, h + 1.0 / 3), Channel(p, q, h), Channel(p, q, h - 1.0 / 3));
    }

    private static Rgb Gray(double l)
    {
        var v = (byte)Math.Round(l * 255);
        return new Rgb(v, v, v);
    }

    private static byte Channel(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        var v = t < 1.0 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2.0 / 3 ? p + (q - p) * (2.0 / 3 - t) * 6 : p;
        return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    /// <summary>The ratio of two colours' brightness (1 to 21); text needs 4.5 against its background.</summary>
    public static double Contrast(Rgb a, Rgb b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Rgb c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }
}
