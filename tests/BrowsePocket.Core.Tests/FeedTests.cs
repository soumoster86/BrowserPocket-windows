using BrowsePocket.Data;
using BrowsePocket.Feeds;
using Xunit;

namespace BrowsePocket.Core.Tests;

public class WeatherTests
{
    private const string ForecastJson = """
        {"latitude":22.53,"longitude":88.31,"timezone":"Asia/Kolkata",
         "current_units":{"time":"iso8601","temperature_2m":"°C","apparent_temperature":"°C","relative_humidity_2m":"%","weather_code":"wmo code","wind_speed_10m":"km/h","is_day":""},
         "current":{"time":"2026-11-21T13:30","interval":900,"temperature_2m":26.7,"apparent_temperature":30.7,"relative_humidity_2m":76,"weather_code":1,"wind_speed_10m":6.8,"is_day":1},
         "daily_units":{"time":"iso8601"},
         "daily":{"time":["2026-11-21","2026-11-22","2026-11-23","2026-11-24","2026-11-25"],"weather_code":[55,51,51,3,2],"temperature_2m_max":[26.7,29.2,28.9,27.6,26.0],"temperature_2m_min":[22.1,23.2,22.3,20.7,18.0]}}
        """;

    [Fact]
    public void A_forecast_reply_is_read_into_now_and_five_days()
    {
        var f = OpenMeteo.ParseForecast(ForecastJson);
        Assert.NotNull(f);
        Assert.Equal(26.7, f.Now.Temperature);
        Assert.Equal(30.7, f.Now.FeelsLike);
        Assert.Equal(76, f.Now.Humidity);
        Assert.Equal(1, f.Now.Code);
        Assert.True(f.Now.IsDay);
        Assert.Equal("°C", f.TemperatureUnit);
        Assert.Equal("km/h", f.WindUnit);
        Assert.Equal(5, f.Days.Count);
        Assert.Equal(new DateOnly(2026, 11, 21), f.Days[0].Date);
        Assert.Equal(29.2, f.Days[1].High);
        Assert.Equal(18.0, f.Days[4].Low);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"current\":{}}")]
    [InlineData("{\"error\":true,\"reason\":\"x\"}")]
    public void Anything_that_isnt_a_forecast_gives_nothing(string json) => Assert.Null(OpenMeteo.ParseForecast(json));

    [Fact]
    public void The_forecast_address_carries_only_coordinates_and_units()
    {
        var url = OpenMeteo.ForecastUrl(new WeatherPlace { Name = "Kolkata", Latitude = 22.56263, Longitude = 88.36304 }, fahrenheit: false);
        Assert.StartsWith("https://api.open-meteo.com/v1/forecast?latitude=22.5626&longitude=88.363", url);
        Assert.Contains("wind_speed_10m", url);
        Assert.DoesNotContain("Kolkata", url);
        Assert.DoesNotContain("fahrenheit", url);
        var f = OpenMeteo.ForecastUrl(new WeatherPlace { Latitude = 40.7, Longitude = -74 }, fahrenheit: true);
        Assert.Contains("temperature_unit=fahrenheit", f);
        Assert.Contains("wind_speed_unit=mph", f);
        Assert.Contains("longitude=-74&", f);
    }

    [Fact]
    public void The_place_search_address_escapes_the_name()
    {
        Assert.Equal("https://geocoding-api.open-meteo.com/v1/search?name=S%C3%A3o%20Paulo%20%26%20co&count=6&language=en&format=json", OpenMeteo.GeocodeUrl("  São Paulo & co "));
    }

    [Fact]
    public void Places_are_read_with_a_region_and_bad_rows_are_skipped()
    {
        const string json = """
            {"results":[
              {"id":1,"name":"Kolkata","latitude":22.56263,"longitude":88.36304,"country":"India","admin1":"West Bengal"},
              {"id":2,"name":"Kolkata","latitude":22.5,"longitude":88.3,"country":"India","admin1":"India"},
              {"id":3,"latitude":1,"longitude":2},
              {"id":4,"name":"NoCoords"}
            ]}
            """;
        var places = OpenMeteo.ParsePlaces(json);
        Assert.Equal(2, places.Count);
        Assert.Equal("Kolkata, West Bengal, India", places[0].Label);
        Assert.Equal("Kolkata, India", places[1].Label);
        Assert.Empty(OpenMeteo.ParsePlaces("{}"));
        Assert.Empty(OpenMeteo.ParsePlaces("garbage"));
    }

    [Theory]
    [InlineData(0, true, "Clear sky", "☀️")]
    [InlineData(0, false, "Clear sky", "🌙")]
    [InlineData(2, true, "Partly cloudy", "⛅")]
    [InlineData(55, true, "Heavy drizzle", "🌧️")]
    [InlineData(95, true, "Thunderstorm", "⛈️")]
    [InlineData(999, true, "Unknown", "🌡️")]
    public void Weather_codes_have_words_and_symbols(int code, bool day, string text, string symbol)
    {
        var (t, s) = WeatherCodes.Describe(code, day);
        Assert.Equal(text, t);
        Assert.Equal(symbol, s);
    }
}

public class NewsTests
{
    private const string Rss = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0"><channel><title>BBC News - World</title>
          <item><title><![CDATA[Big <b>story</b> &amp; more]]></title><link>https://www.bbc.com/news/world-1?at_medium=RSS</link><pubDate>Sat, 21 Nov 2026 08:00:00 GMT</pubDate></item>
          <item><title>Older story</title><link>https://www.bbc.com/news/world-2</link><pubDate>Fri, 20 Nov 2026 08:00:00 GMT</pubDate></item>
          <item><title>No link here</title></item>
          <item><title>Script link</title><link>javascript:alert(1)</link></item>
          <item><title></title><link>https://www.bbc.com/news/world-3</link></item>
        </channel></rss>
        """;

    private const string Atom = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom"><title>An Atom Blog</title>
          <entry><title type="html">Hello &lt;i&gt;Atom&lt;/i&gt;</title>
            <link rel="self" href="https://example.com/self"/><link rel="alternate" href="https://example.com/posts/1"/>
            <updated>2026-11-21T10:30:00Z</updated></entry>
          <entry><title>Second</title><link href="https://example.com/posts/2"/><published>2026-11-20T09:00:00+05:30</published></entry>
        </feed>
        """;

    [Fact]
    public void An_rss_feed_gives_clean_headlines_and_skips_unusable_items()
    {
        var items = FeedParser.Parse(Rss, "fallback");
        Assert.Equal(2, items.Count);
        Assert.Equal("Big story & more", items[0].Title);
        Assert.Equal("https://www.bbc.com/news/world-1?at_medium=RSS", items[0].Url);
        Assert.Equal("BBC News - World", items[0].Source);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 8, 0, 0, TimeSpan.Zero), items[0].Published);
        Assert.Equal("Older story", items[1].Title);
    }

    [Fact]
    public void An_atom_feed_uses_the_alternate_link_and_the_updated_or_published_time()
    {
        var items = FeedParser.Parse(Atom, "fallback");
        Assert.Equal(2, items.Count);
        Assert.Equal("Hello Atom", items[0].Title);
        Assert.Equal("https://example.com/posts/1", items[0].Url);
        Assert.Equal("An Atom Blog", items[0].Source);
        Assert.Equal("https://example.com/posts/2", items[1].Url);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.FromHours(5.5)), items[1].Published);
    }

    [Fact]
    public void A_hostile_feed_cannot_expand_entities_or_load_anything()
    {
        const string bomb = """
            <?xml version="1.0"?>
            <!DOCTYPE lolz [<!ENTITY lol "lol"><!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">]>
            <rss version="2.0"><channel><title>&lol2;</title><item><title>&lol2;</title><link>https://example.com/a</link></item></channel></rss>
            """;
        Assert.Empty(FeedParser.Parse(bomb, "x"));
        const string external = """
            <?xml version="1.0"?>
            <!DOCTYPE x [<!ENTITY xxe SYSTEM "file:///c:/windows/win.ini">]>
            <rss version="2.0"><channel><item><title>&xxe;</title><link>https://example.com/a</link></item></channel></rss>
            """;
        Assert.Empty(FeedParser.Parse(external, "x"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html><body>not a feed</body></html>")]
    [InlineData("not xml at all <<<")]
    public void Anything_that_isnt_a_feed_gives_nothing(string text) => Assert.Empty(FeedParser.Parse(text, "x"));

    [Fact]
    public void A_feed_gives_at_most_twenty_items_and_titles_are_bounded()
    {
        var rows = string.Concat(Enumerable.Range(0, 60).Select(i => $"<item><title>{new string('t', 400)}{i}</title><link>https://example.com/{i}</link></item>"));
        var items = FeedParser.Parse($"<rss version=\"2.0\"><channel><title>T</title>{rows}</channel></rss>", "x");
        Assert.Equal(20, items.Count);
        Assert.All(items, i => Assert.True(i.Title.Length <= 221));
    }

    [Fact]
    public void Combining_puts_the_newest_first_drops_repeats_and_limits_each_publisher()
    {
        var t = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        var a = new List<NewsItem> { new("A1", "https://a.com/1", "A", t), new("A2", "https://a.com/2", "A", t.AddHours(-1)), new("A3", "https://a.com/3", "A", t.AddHours(-2)) };
        var b = new List<NewsItem> { new("B1 same story", "https://a.com/1?utm=x", "B", t.AddMinutes(-5)), new("B2", "https://b.com/2", "B", t.AddHours(-3)), new("Undated", "https://b.com/3", "B", null) };
        var result = NewsMerge.Combine([a, b], total: 10, perSource: 2);
        Assert.Equal(["A1", "A2", "B2", "Undated"], result.Select(i => i.Title));
        Assert.Equal(2, NewsMerge.Combine([a, b], total: 2, perSource: 5).Count);
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(5 * 60, "5 min ago")]
    [InlineData(3 * 3600, "3 h ago")]
    [InlineData(30 * 3600, "yesterday")]
    public void Ages_read_naturally(int seconds, string expected)
    {
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, NewsMerge.Ago(now.AddSeconds(-seconds), now));
    }

    [Fact]
    public void Old_stories_show_a_date_and_missing_or_future_times_show_nothing()
    {
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("15 Nov", NewsMerge.Ago(now.AddDays(-6), now));
        Assert.Equal("", NewsMerge.Ago(null, now));
        Assert.Equal("", NewsMerge.Ago(now.AddHours(2), now));
    }

    [Theory]
    [InlineData("https://feeds.bbci.co.uk/news/world/rss.xml", true)]
    [InlineData("http://feeds.bbci.co.uk/news/world/rss.xml", false)]
    [InlineData("https://user:pass@example.com/feed", false)]
    [InlineData("https://localhost/feed", false)]
    [InlineData("https://192.168.1.5/feed", false)]
    [InlineData("https://intranet/feed", false)]
    [InlineData("file:///c:/feed.xml", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData("not a url", false)]
    public void Only_public_https_feed_addresses_are_fetched(string url, bool ok) => Assert.Equal(ok, NewsSources.IsAcceptableUrl(url));

    [Fact]
    public void The_feeds_to_fetch_are_the_valid_chosen_ones_or_the_defaults()
    {
        Assert.Equal(NewsSources.Defaults, NewsSources.Effective(null));
        Assert.Equal(NewsSources.Defaults, NewsSources.Effective(["http://nope.example.com/x", "garbage"]));
        var chosen = NewsSources.Effective(["https://a.example.com/f", "https://A.example.com/f", "https://b.example.com/f", "ftp://x.example.com/f"]);
        Assert.Equal(["https://a.example.com/f", "https://b.example.com/f"], chosen);
        var many = NewsSources.Effective(Enumerable.Range(0, 20).Select(i => $"https://s{i}.example.com/f"));
        Assert.Equal(NewsSources.MaxFeeds, many.Count);
    }

    [Fact]
    public void Every_preset_is_an_acceptable_address_and_has_a_name()
    {
        Assert.All(NewsSources.Presets, p => Assert.True(NewsSources.IsAcceptableUrl(p.Url), p.Url));
        Assert.Equal("NPR News", NewsSources.NameFor("https://feeds.npr.org/1001/rss.xml"));
        Assert.Equal("blog.example.com", NewsSources.NameFor("https://www.blog.example.com/feed".Replace("www.", "")));
    }
}

public class NewTabSettingsTests
{
    [Fact]
    public void Weather_and_news_are_off_until_the_person_turns_them_on()
    {
        var s = new Settings();
        Assert.False(s.ShowWeather);
        Assert.False(s.ShowNews);
        Assert.Null(s.WeatherPlace);
        Assert.Empty(s.NewsFeeds);
    }

    [Fact]
    public void The_chosen_place_and_feeds_survive_a_save_and_load()
    {
        var path = Path.Combine(Path.GetTempPath(), "bp-newtab-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new JsonStore<Settings>(path);
        store.Save(new Settings
        {
            ShowWeather = true, WeatherFahrenheit = true, ShowNews = true, NewsFeeds = ["https://a.example.com/f"],
            WeatherPlace = new WeatherPlace { Name = "Kolkata", Region = "India", Latitude = 22.5, Longitude = 88.3 },
        });
        var loaded = store.Load();
        Assert.True(loaded.ShowWeather);
        Assert.True(loaded.WeatherFahrenheit);
        Assert.Equal("Kolkata, India", loaded.WeatherPlace!.Label);
        Assert.Equal(["https://a.example.com/f"], loaded.NewsFeeds);
    }

    [Fact]
    public void A_place_and_feeds_are_never_put_in_a_backup()
    {
        var exported = BrowserData.ExportPreferences(new Settings { ShowWeather = true, ShowNews = true, NewsFeeds = ["https://a.example.com/f"], WeatherPlace = new WeatherPlace { Name = "Home" } });
        Assert.DoesNotContain(exported.Keys, k => k.Contains("weather", StringComparison.OrdinalIgnoreCase) || k.Contains("news", StringComparison.OrdinalIgnoreCase));
    }
}
