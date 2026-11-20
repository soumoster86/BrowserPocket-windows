namespace BrowsePocket.Browser;

/// <summary>
/// Page zoom (FR-25): the same steps Chromium uses for Ctrl+plus and Ctrl+minus. The level is a
/// per cent and is remembered per site in <c>SiteSettings.TextZoom</c>.
/// </summary>
public static class Zoom
{
    public const int Default = 100;

    public static readonly IReadOnlyList<int> Levels = [25, 33, 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500];

    public static int Min => Levels[0];
    public static int Max => Levels[^1];

    /// <summary>The next level up (<paramref name="direction"/> &gt; 0) or down (&lt; 0); 0 gives the default. Stays put at the ends.</summary>
    public static int Step(int current, int direction)
    {
        if (direction == 0) return Default;
        if (direction > 0) return Levels.FirstOrDefault(l => l > current, Max);
        return Levels.LastOrDefault(l => l < current, Min);
    }

    /// <summary>Keeps a stored value (a backup may carry any int) inside what the page can show.</summary>
    public static int Clamp(int percent) => Math.Clamp(percent, Min, Max);

    public static string Label(int percent) => percent + "%";
}

/// <summary>What a jump-list entry or a command line asks the app to open besides a link.</summary>
public enum LaunchAction
{
    None,
    NewTab,
    NewWindow,
    PrivateWindow,
}

public static class LaunchActions
{
    public const string NewTabArgument = "--new-tab";
    public const string PrivateArgument = "--private-window";

    /// <summary>Reads <c>--new-tab</c> and <c>--private-window</c> (the jump list's arguments); anything else is None.</summary>
    public static LaunchAction FromCommandLine(IReadOnlyList<string> args)
    {
        foreach (var arg in args)
        {
            if (arg.Equals(PrivateArgument, StringComparison.OrdinalIgnoreCase)) return LaunchAction.PrivateWindow;
            if (arg.Equals(NewTabArgument, StringComparison.OrdinalIgnoreCase)) return LaunchAction.NewTab;
            if (arg.Equals("--new-window", StringComparison.OrdinalIgnoreCase)) return LaunchAction.NewWindow;
        }
        return LaunchAction.None;
    }
}
