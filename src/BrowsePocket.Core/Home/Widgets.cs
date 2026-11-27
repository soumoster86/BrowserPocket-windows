using System.Globalization;
using System.Text.Json;
using BrowsePocket.Data;

namespace BrowsePocket.Home;

/// <summary>A card the home page can show.</summary>
/// <param name="Wide">Takes the full width of the page even when the others sit two to a row.</param>
public sealed record WidgetInfo(string Id, string Name, string Description, string Glyph, bool Wide = false);

/// <summary>
/// The home page's widgets: which there are, which are on (each has its own setting), and the order they show in.
/// </summary>
public static class Widgets
{
    public const string Weather = "weather";
    public const string Privacy = "privacy";
    public const string News = "news";
    public const string Currency = "currency";
    public const string Calendar = "calendar";
    public const string Notes = "notes";
    public const string Tip = "tip";
    public const string Tasks = "tasks";

    /// <summary>Every widget, in the order they show until the person moves them.</summary>
    public static readonly IReadOnlyList<WidgetInfo> All =
    [
        new(Weather, "Weather", "Now and the coming days, for a city you choose", ""),
        new(Privacy, "Privacy", "Ads and trackers blocked, and which protections are on", ""),
        new(Calendar, "Calendar", "This month at a glance", ""),
        new(Tasks, "Tasks", "A short to-do list", ""),
        new(Notes, "Sticky note", "A note to yourself", ""),
        new(Currency, "Currency converter", "Daily exchange rates from the European Central Bank", ""),
        new(Tip, "Tip of the day", "Something BrowsePocket can do", ""),
        new(News, "News", "Headlines from the sites you pick", "", Wide: true),
    ];

    public static WidgetInfo? Find(string id) => All.FirstOrDefault(w => w.Id == id);

    public static bool IsOn(Settings s, string id) => id switch
    {
        Weather => s.ShowWeather,
        Privacy => s.ShowPrivacyDashboard,
        News => s.ShowNews,
        Currency => s.ShowCurrency,
        Calendar => s.ShowCalendar,
        Notes => s.ShowNotes,
        Tip => s.ShowTip,
        Tasks => s.ShowTasks,
        _ => false,
    };

    public static Settings WithOn(Settings s, string id, bool on) => id switch
    {
        Weather => s with { ShowWeather = on },
        Privacy => s with { ShowPrivacyDashboard = on },
        News => s with { ShowNews = on },
        Currency => s with { ShowCurrency = on },
        Calendar => s with { ShowCalendar = on },
        Notes => s with { ShowNotes = on },
        Tip => s with { ShowTip = on },
        Tasks => s with { ShowTasks = on },
        _ => s,
    };

    /// <summary>
    /// Turns a widget on and puts it last, where the person will see it appear; turning one off leaves the order alone.
    /// </summary>
    public static Settings Add(Settings s, string id)
    {
        if (Find(id) == null) return s;
        var order = Order(s).Where(o => o != id).ToList();
        var shown = Shown(s).Where(o => o != id).ToList();
        // Put it straight after the last shown widget, so it ends up last on the page.
        var at = shown.Count == 0 ? 0 : order.IndexOf(shown[^1]) + 1;
        order.Insert(at, id);
        return WithOn(s, id, true) with { WidgetOrder = [.. order] };
    }

    /// <summary>Every widget id in order: the saved order first, then any it doesn't name yet in their default place.</summary>
    public static IReadOnlyList<string> Order(Settings s)
    {
        var saved = s.WidgetOrder.Where(id => Find(id) != null).Distinct().ToList();
        foreach (var w in All)
        {
            if (saved.Contains(w.Id)) continue;
            // A widget the saved order doesn't know (new in this version) goes after the one before it in the default order.
            var before = All.TakeWhile(x => x.Id != w.Id).Select(x => x.Id).LastOrDefault(saved.Contains);
            saved.Insert(before == null ? 0 : saved.IndexOf(before) + 1, w.Id);
        }
        return saved;
    }

    /// <summary>The widgets that are on, in the order they show.</summary>
    public static IReadOnlyList<string> Shown(Settings s) => Order(s).Where(id => IsOn(s, id)).ToList();

    /// <summary>Moves a shown widget one place earlier (-1) or later (+1) among the shown ones.</summary>
    public static Settings Move(Settings s, string id, int step)
    {
        var shown = Shown(s).ToList();
        var from = shown.IndexOf(id);
        var to = from + Math.Sign(step);
        if (from < 0 || to < 0 || to >= shown.Count) return s;
        var order = Order(s).ToList();
        var other = shown[to];
        var a = order.IndexOf(id);
        var b = order.IndexOf(other);
        (order[a], order[b]) = (order[b], order[a]);
        return s with { WidgetOrder = [.. order] };
    }

    /// <summary>Whether <paramref name="id"/> can move that way among the shown widgets.</summary>
    public static bool CanMove(Settings s, string id, int step)
    {
        var shown = Shown(s).ToList();
        var to = shown.IndexOf(id) + Math.Sign(step);
        return shown.Contains(id) && to >= 0 && to < shown.Count;
    }
}

/// <summary>A task on the home page's list.</summary>
public sealed class TaskEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>What the person wrote in the widgets (widgets.json): the sticky note and the tasks. Kept on this PC only.</summary>
public sealed class WidgetNotes
{
    public const int MaxNote = 5000;
    public const int MaxTasks = 100;
    public const int MaxTaskText = 300;

    public string Note { get; set; } = "";
    public List<TaskEntry> Tasks { get; set; } = [];

    /// <summary>Adds a task to the end; false when it is empty or the list is full.</summary>
    public bool AddTask(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || Tasks.Count >= MaxTasks) return false;
        Tasks.Add(new TaskEntry { Text = text.Length > MaxTaskText ? text[..MaxTaskText] : text });
        return true;
    }

    public int ClearDone() => Tasks.RemoveAll(t => t.Done);
}

/// <summary>A month laid out in weeks for the calendar widget.</summary>
public static class MonthGrid
{
    /// <summary>
    /// Six rows of seven days covering <paramref name="month"/> (a fixed height, so the card doesn't jump between
    /// months), starting on <paramref name="firstDay"/>; days of the months either side fill the gaps.
    /// </summary>
    public static IReadOnlyList<DateOnly> Days(int year, int month, DayOfWeek firstDay)
    {
        var first = new DateOnly(year, month, 1);
        var back = ((int)first.DayOfWeek - (int)firstDay + 7) % 7;
        var start = first.AddDays(-back);
        return Enumerable.Range(0, 42).Select(start.AddDays).ToList();
    }

    /// <summary>The first day of the week from the setting: MONDAY, SUNDAY, or the PC's region for anything else.</summary>
    public static DayOfWeek FirstDay(string setting, CultureInfo culture) => setting switch
    {
        "MONDAY" => DayOfWeek.Monday,
        "SUNDAY" => DayOfWeek.Sunday,
        _ => culture.DateTimeFormat.FirstDayOfWeek,
    };

    /// <summary>The seven day names in order from <paramref name="firstDay"/>, as short as the culture writes them.</summary>
    public static IReadOnlyList<string> DayNames(DayOfWeek firstDay, CultureInfo culture) =>
        Enumerable.Range(0, 7).Select(i => culture.DateTimeFormat.GetShortestDayName((DayOfWeek)(((int)firstDay + i) % 7))).ToList();
}

/// <summary>Things BrowsePocket can do, one a day on the home page.</summary>
public static class Tips
{
    public static readonly IReadOnlyList<string> All =
    [
        "Press Ctrl+Shift+T to bring back the tab you closed last.",
        "Press Ctrl+Shift+A to search your open tabs by name.",
        "Press Ctrl+Shift+E to show two tabs side by side.",
        "Press Ctrl+Shift+S to take a screenshot of the page, or of just part of it.",
        "Press F9 to read an article without ads and clutter in reader view.",
        "Press Ctrl+Shift+U to have the page read aloud to you.",
        "Press Ctrl+Shift+N for a private window: it keeps no history, cookies or form entries.",
        "Press Ctrl+Shift+B to show or hide the bookmarks bar.",
        "Press Ctrl+D to bookmark the page you're on.",
        "Press Ctrl+H to see your history, and Ctrl+J for your downloads.",
        "Press Ctrl+Shift+Delete to clear your browsing data.",
        "Press Ctrl+1 to Ctrl+8 to jump to a tab, and Ctrl+9 for the last one.",
        "Press Ctrl+L, Alt+D or F6 to go to the address bar.",
        "Press Ctrl+plus and Ctrl+minus to zoom, and Ctrl+0 to go back to 100%.",
        "Press F11 to fill the screen with the page.",
        "Press Alt+Home to go to your home page.",
        "Press Ctrl+F to find words on the page, then F3 for the next one.",
        "Right-click a tab to pin it, or to put it in a group with others.",
        "Save all the tabs in a window as a session and open them again later, from the main menu.",
        "The shield next to the address shows what was blocked on that page, and lets you allow a site.",
        "Hidden tabs are paused sooner on battery power, to make the charge last. Change it in Settings.",
        "Turn on secure DNS in Settings so your network can't see which sites you look up.",
        "Choose a theme or your own picture for the home page in Settings › Themes.",
        "Pin a site to the home page: right-click it under Top sites.",
        "Back up your bookmarks and settings in Settings, and bring them to another PC or your phone.",
        "Lock BrowsePocket with Windows Hello or a PIN in Settings.",
        "Add widgets to the home page with the Add widget button, and move or remove them from their … menu.",
    ];

    /// <summary>The tip for a day (the same all day), moved on by <paramref name="offset"/> for "Next tip".</summary>
    public static string For(DateOnly day, int offset = 0)
    {
        var index = (day.DayNumber + offset) % All.Count;
        return All[(index + All.Count) % All.Count];
    }
}

/// <summary>Exchange rates against the euro, as the European Central Bank publishes them each working day.</summary>
public sealed record ExchangeRates(DateOnly Date, IReadOnlyDictionary<string, double> PerEuro)
{
    /// <summary>Frankfurter serves the ECB's reference rates: no key, no account, no cookies.</summary>
    public const string Url = "https://api.frankfurter.dev/v1/latest?base=EUR";

    /// <summary>The currencies the ECB publishes, with their English names, in the order of the lists.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Currencies =
    [
        ("AUD", "Australian dollar"), ("BRL", "Brazilian real"), ("GBP", "British pound"), ("CAD", "Canadian dollar"),
        ("CNY", "Chinese yuan"), ("CZK", "Czech koruna"), ("DKK", "Danish krone"), ("EUR", "Euro"), ("HKD", "Hong Kong dollar"),
        ("HUF", "Hungarian forint"), ("ISK", "Icelandic króna"), ("INR", "Indian rupee"), ("IDR", "Indonesian rupiah"),
        ("ILS", "Israeli new shekel"), ("JPY", "Japanese yen"), ("MYR", "Malaysian ringgit"), ("MXN", "Mexican peso"),
        ("NZD", "New Zealand dollar"), ("NOK", "Norwegian krone"), ("PHP", "Philippine peso"), ("PLN", "Polish złoty"),
        ("RON", "Romanian leu"), ("SGD", "Singapore dollar"), ("ZAR", "South African rand"), ("KRW", "South Korean won"),
        ("SEK", "Swedish krona"), ("CHF", "Swiss franc"), ("THB", "Thai baht"), ("TRY", "Turkish lira"), ("USD", "US dollar"),
    ];

    public static bool IsKnown(string? code) => code != null && Currencies.Any(c => c.Code == code);

    /// <summary>The PC region's currency when the ECB lists it, else US dollars.</summary>
    public static string DefaultFrom(RegionInfo region) => IsKnown(region.ISOCurrencySymbol) ? region.ISOCurrencySymbol : "USD";

    /// <summary>What to convert to by default: US dollars, or euros for someone whose own currency is the dollar.</summary>
    public static string DefaultTo(string from) => from == "USD" ? "EUR" : "USD";

    /// <summary>Reads Frankfurter's answer; null when it isn't one.</summary>
    public static ExchangeRates? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("base", out var b) || b.GetString() != "EUR"
                || !root.TryGetProperty("date", out var d) || !DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || !root.TryGetProperty("rates", out var r) || r.ValueKind != JsonValueKind.Object) return null;
            var rates = new Dictionary<string, double> { ["EUR"] = 1 };
            foreach (var p in r.EnumerateObject())
            {
                if (p.Name.Length == 3 && p.Value.ValueKind == JsonValueKind.Number && p.Value.GetDouble() is var v && v > 0 && double.IsFinite(v))
                    rates[p.Name] = v;
            }
            return rates.Count > 1 ? new ExchangeRates(date, rates) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>How much <paramref name="amount"/> of one currency is in another; null when a rate is missing.</summary>
    public double? Convert(double amount, string from, string to) =>
        PerEuro.TryGetValue(from, out var f) && PerEuro.TryGetValue(to, out var t) ? amount / f * t : null;
}
