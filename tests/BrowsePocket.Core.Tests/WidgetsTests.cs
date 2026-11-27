using System.Globalization;
using BrowsePocket.Data;
using BrowsePocket.Home;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class WidgetsTests
{
    private static readonly Settings Plain = new Settings() with { ShowPrivacyDashboard = false };

    [Fact]
    public void Every_widget_has_its_own_setting()
    {
        foreach (var w in Widgets.All)
        {
            var on = Widgets.WithOn(Plain, w.Id, true);
            Assert.True(Widgets.IsOn(on, w.Id));
            Assert.False(Widgets.IsOn(Widgets.WithOn(on, w.Id, false), w.Id));
            Assert.Equal([w.Id], Widgets.Shown(on));
        }
    }

    [Fact]
    public void The_default_order_is_the_catalogue_order() =>
        Assert.Equal(Widgets.All.Select(w => w.Id), Widgets.Order(new Settings()));

    [Fact]
    public void Only_the_privacy_dashboard_is_on_at_first() => Assert.Equal([Widgets.Privacy], Widgets.Shown(new Settings()));

    [Fact]
    public void An_added_widget_shows_last()
    {
        var s = Widgets.Add(new Settings(), Widgets.Tip);
        s = Widgets.Add(s, Widgets.Weather);
        Assert.Equal([Widgets.Privacy, Widgets.Tip, Widgets.Weather], Widgets.Shown(s));
    }

    [Fact]
    public void Adding_a_widget_that_is_already_on_moves_it_last()
    {
        var s = Widgets.Add(Widgets.Add(new Settings(), Widgets.Notes), Widgets.Privacy);
        Assert.Equal([Widgets.Notes, Widgets.Privacy], Widgets.Shown(s));
    }

    [Fact]
    public void Unknown_widgets_are_ignored()
    {
        Assert.Same(Plain, Widgets.Add(Plain, "clock"));
        var s = Plain with { WidgetOrder = ["clock", Widgets.Tasks, Widgets.Tasks], ShowTasks = true };
        Assert.Equal(Widgets.All.Count, Widgets.Order(s).Count);
        Assert.Equal([Widgets.Tasks], Widgets.Shown(s));
    }

    [Fact]
    public void A_widget_missing_from_a_saved_order_goes_after_its_neighbour()
    {
        // An order saved before the calendar existed: it lands after privacy, as in the default order.
        var s = new Settings { WidgetOrder = [Widgets.News, Widgets.Privacy, Widgets.Weather] };
        var order = Widgets.Order(s).ToList();
        Assert.Equal(order.IndexOf(Widgets.Privacy) + 1, order.IndexOf(Widgets.Calendar));
        Assert.Equal(Widgets.News, order[0]);
    }

    [Fact]
    public void Moving_steps_past_hidden_widgets()
    {
        var s = Widgets.Add(Widgets.Add(Plain, Widgets.Weather), Widgets.News);
        Assert.False(Widgets.CanMove(s, Widgets.Weather, -1));
        Assert.True(Widgets.CanMove(s, Widgets.Weather, 1));
        s = Widgets.Move(s, Widgets.Weather, 1);
        Assert.Equal([Widgets.News, Widgets.Weather], Widgets.Shown(s));
        Assert.Same(s, Widgets.Move(s, Widgets.Weather, 1));
        Assert.Same(s, Widgets.Move(s, Widgets.Tasks, -1));
    }

    [Fact]
    public void Tasks_are_trimmed_capped_and_cleared()
    {
        var notes = new WidgetNotes();
        Assert.False(notes.AddTask("   "));
        Assert.True(notes.AddTask("  Buy milk "));
        Assert.Equal("Buy milk", notes.Tasks[0].Text);
        Assert.True(notes.AddTask(new string('x', 1000)));
        Assert.Equal(WidgetNotes.MaxTaskText, notes.Tasks[1].Text.Length);
        notes.Tasks[0].Done = true;
        Assert.Equal(1, notes.ClearDone());
        Assert.Single(notes.Tasks);
        while (notes.Tasks.Count < WidgetNotes.MaxTasks) notes.AddTask("more");
        Assert.False(notes.AddTask("one too many"));
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, "2026-10-26")]
    [InlineData(DayOfWeek.Sunday, "2026-11-01")]
    public void A_month_fills_six_weeks_from_the_first_day(DayOfWeek first, string start)
    {
        var days = MonthGrid.Days(2026, 11, first);
        Assert.Equal(42, days.Count);
        Assert.Equal(DateOnly.Parse(start, CultureInfo.InvariantCulture), days[0]);
        Assert.Equal(first, days[0].DayOfWeek);
        Assert.Contains(new DateOnly(2026, 11, 30), days);
    }

    [Fact]
    public void The_week_start_follows_the_setting_or_the_region()
    {
        Assert.Equal(DayOfWeek.Monday, MonthGrid.FirstDay("MONDAY", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(DayOfWeek.Sunday, MonthGrid.FirstDay("SUNDAY", CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal(CultureInfo.GetCultureInfo("de-DE").DateTimeFormat.FirstDayOfWeek, MonthGrid.FirstDay("AUTO", CultureInfo.GetCultureInfo("de-DE")));
        var names = MonthGrid.DayNames(DayOfWeek.Monday, CultureInfo.InvariantCulture);
        Assert.Equal(7, names.Count);
        Assert.Equal("Mo", names[0]);
        Assert.Equal("Su", names[6]);
    }

    [Fact]
    public void The_tip_stays_all_day_and_next_moves_on()
    {
        var day = new DateOnly(2026, 11, 28);
        Assert.Equal(Tips.For(day), Tips.For(day));
        Assert.Equal(Tips.For(day.AddDays(1)), Tips.For(day, 1));
        Assert.Equal(Tips.For(day), Tips.For(day, Tips.All.Count));
        Assert.Equal(Tips.For(day.AddDays(-1)), Tips.For(day, -1));
    }

    private const string Sample = """{"amount":1.0,"base":"EUR","date":"2026-11-27","rates":{"INR":101.904,"USD":1.0957,"JPY":174.81,"BAD":-1}}""";

    [Fact]
    public void Rates_are_read_and_converted_through_the_euro()
    {
        var rates = ExchangeRates.Parse(Sample)!;
        Assert.Equal(new DateOnly(2026, 11, 27), rates.Date);
        Assert.False(rates.PerEuro.ContainsKey("BAD"));
        Assert.Equal(1.0957, rates.Convert(1, "EUR", "USD")!.Value, 6);
        Assert.Equal(1000 / 101.904 * 1.0957, rates.Convert(1000, "INR", "USD")!.Value, 6);
        Assert.Equal(5, rates.Convert(5, "USD", "USD")!.Value, 6);
        Assert.Null(rates.Convert(1, "USD", "GBP"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("""{"base":"USD","date":"2026-11-27","rates":{"EUR":0.9}}""")]
    [InlineData("""{"base":"EUR","date":"yesterday","rates":{"USD":1.1}}""")]
    [InlineData("""{"base":"EUR","date":"2026-11-27","rates":{}}""")]
    public void Anything_else_is_not_rates(string json) => Assert.Null(ExchangeRates.Parse(json));

    [Fact]
    public void The_default_currencies_follow_the_region()
    {
        Assert.Equal("INR", ExchangeRates.DefaultFrom(new RegionInfo("IN")));
        Assert.Equal("USD", ExchangeRates.DefaultFrom(new RegionInfo("AE"))); // the dirham isn't an ECB rate
        Assert.Equal("USD", ExchangeRates.DefaultTo("INR"));
        Assert.Equal("EUR", ExchangeRates.DefaultTo("USD"));
        Assert.All(ExchangeRates.Currencies, c => Assert.Matches("^[A-Z]{3}$", c.Code));
    }
}
