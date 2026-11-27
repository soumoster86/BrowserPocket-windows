namespace BrowsePocket.Browser;

/// <summary>A part of a picture, in its own pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>The sums behind taking a screenshot of a page. Pure, so they are unit-tested.</summary>
public static class Screenshot
{
    /// <summary>The longest side, in pixels, the engine can draw in one piece.</summary>
    public const int MaxPixels = 16_384;

    /// <summary>A drag smaller than this, in picture pixels, is a click rather than a selection.</summary>
    public const int MinSelection = 4;

    public static string FileName(string title, DateTime when) =>
        DownloadFiles.Clean($"Screenshot of {title}", "Screenshot", 80) + $" {when.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture)}.png";

    /// <summary>
    /// The size, in CSS pixels, of a picture of the whole page, cut where it would pass the engine's limit at this display
    /// scale. <c>Cut</c> says part of the page was left out.
    /// </summary>
    public static (double Width, double Height, bool Cut) FullPageSize(double contentWidth, double contentHeight, double scale)
    {
        var limit = Math.Floor(MaxPixels / Math.Max(scale, 0.1));
        var width = Math.Clamp(Math.Ceiling(contentWidth), 1, limit);
        var height = Math.Clamp(Math.Ceiling(contentHeight), 1, limit);
        return (width, height, contentWidth > limit || contentHeight > limit);
    }

    /// <summary>
    /// How large to draw a picture in a space: never larger than life, always as wide as it fits, and no taller than the
    /// space unless it is a whole page, which scrolls instead of shrinking to a sliver.
    /// </summary>
    public static (double Width, double Height) FitToSpace(double spaceWidth, double spaceHeight, int pixelWidth, int pixelHeight, double scale, bool wholePage)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || spaceWidth <= 0 || spaceHeight <= 0) return (0, 0);
        var factor = Math.Min(1 / Math.Max(scale, 0.1), spaceWidth / pixelWidth);
        if (!wholePage) factor = Math.Min(factor, spaceHeight / pixelHeight);
        return (pixelWidth * factor, pixelHeight * factor);
    }

    /// <summary>
    /// The part of the picture inside a rectangle dragged between two points on it, as drawn at
    /// <paramref name="shownWidth"/> × <paramref name="shownHeight"/>. Null when the drag was too small to mean anything.
    /// </summary>
    public static PixelRect? Selection(double shownWidth, double shownHeight, int pixelWidth, int pixelHeight, double x1, double y1, double x2, double y2)
    {
        if (shownWidth <= 0 || shownHeight <= 0) return null;
        int At(double value, double shown, int pixels) => (int)Math.Round(Math.Clamp(value, 0, shown) * pixels / shown);
        var left = At(Math.Min(x1, x2), shownWidth, pixelWidth);
        var right = At(Math.Max(x1, x2), shownWidth, pixelWidth);
        var top = At(Math.Min(y1, y2), shownHeight, pixelHeight);
        var bottom = At(Math.Max(y1, y2), shownHeight, pixelHeight);
        return right - left < MinSelection || bottom - top < MinSelection ? null : new PixelRect(left, top, right - left, bottom - top);
    }
}
