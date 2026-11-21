using System.Globalization;
using System.Text.Json;

namespace BrowsePocket.Feeds;

/// <summary>A place the person chose for the weather, found by searching its name (never from the PC's location).</summary>
public sealed class WeatherPlace
{
    public string Name { get; set; } = "";
    public string Region { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }

    public string Label => Region.Length > 0 ? $"{Name}, {Region}" : Name;
}

public sealed record WeatherNow(double Temperature, double FeelsLike, int Humidity, double Wind, int Code, bool IsDay);

public sealed record WeatherDay(DateOnly Date, double High, double Low, int Code);

public sealed record Forecast(WeatherNow Now, IReadOnlyList<WeatherDay> Days, string TemperatureUnit, string WindUnit);

/// <summary>What a WMO weather code means, in words and as a symbol.</summary>
public static class WeatherCodes
{
    public static (string Text, string Symbol) Describe(int code, bool isDay = true) => code switch
    {
        0 => ("Clear sky", isDay ? "☀️" : "🌙"),
        1 => ("Mostly clear", isDay ? "🌤️" : "🌙"),
        2 => ("Partly cloudy", isDay ? "⛅" : "☁️"),
        3 => ("Overcast", "☁️"),
        45 or 48 => ("Fog", "🌫️"),
        51 => ("Light drizzle", "🌦️"),
        53 => ("Drizzle", "🌦️"),
        55 => ("Heavy drizzle", "🌧️"),
        56 or 57 => ("Freezing drizzle", "🌧️"),
        61 => ("Light rain", "🌦️"),
        63 => ("Rain", "🌧️"),
        65 => ("Heavy rain", "🌧️"),
        66 or 67 => ("Freezing rain", "🌧️"),
        71 => ("Light snow", "🌨️"),
        73 => ("Snow", "❄️"),
        75 => ("Heavy snow", "❄️"),
        77 => ("Snow grains", "❄️"),
        80 => ("Light showers", "🌦️"),
        81 => ("Showers", "🌧️"),
        82 => ("Violent showers", "⛈️"),
        85 or 86 => ("Snow showers", "🌨️"),
        95 => ("Thunderstorm", "⛈️"),
        96 or 99 => ("Thunderstorm with hail", "⛈️"),
        _ => ("Unknown", "🌡️"),
    };
}

/// <summary>
/// Open-Meteo (open-meteo.com, no account or key): the web addresses to ask, and reading what comes back.
/// Only a place's name and coordinates are sent; nothing about the person or what they browse.
/// </summary>
public static class OpenMeteo
{
    public const string ForecastHost = "https://api.open-meteo.com";
    public const string GeocodingHost = "https://geocoding-api.open-meteo.com";

    public static string ForecastUrl(WeatherPlace place, bool fahrenheit)
    {
        var units = fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "&wind_speed_unit=kmh";
        return $"{ForecastHost}/v1/forecast?latitude={place.Latitude.ToString("0.####", CultureInfo.InvariantCulture)}&longitude={place.Longitude.ToString("0.####", CultureInfo.InvariantCulture)}" +
               "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
               "&daily=weather_code,temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=5" + units;
    }

    public static string GeocodeUrl(string query) =>
        $"{GeocodingHost}/v1/search?name={Uri.EscapeDataString(query.Trim())}&count=6&language=en&format=json";

    /// <summary>Reads a forecast reply, or null when it isn't one.</summary>
    public static Forecast? ParseForecast(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var current = root.GetProperty("current");
            var now = new WeatherNow(
                current.GetProperty("temperature_2m").GetDouble(), current.GetProperty("apparent_temperature").GetDouble(),
                (int)Math.Round(current.GetProperty("relative_humidity_2m").GetDouble()), current.GetProperty("wind_speed_10m").GetDouble(),
                current.GetProperty("weather_code").GetInt32(), current.GetProperty("is_day").GetInt32() == 1);
            var daily = root.GetProperty("daily");
            var times = daily.GetProperty("time");
            var days = new List<WeatherDay>();
            for (var i = 0; i < times.GetArrayLength(); i++)
            {
                if (!DateOnly.TryParseExact(times[i].GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                days.Add(new WeatherDay(date, daily.GetProperty("temperature_2m_max")[i].GetDouble(), daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                    daily.GetProperty("weather_code")[i].GetInt32()));
            }
            var units = root.GetProperty("current_units");
            return new Forecast(now, days, units.GetProperty("temperature_2m").GetString() ?? "°C", units.GetProperty("wind_speed_10m").GetString() ?? "km/h");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Reads a place search reply into places (at most six), skipping anything without a name or coordinates.</summary>
    public static IReadOnlyList<WeatherPlace> ParsePlaces(string json)
    {
        var places = new List<WeatherPlace>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("results", out var results)) return places;
            foreach (var r in results.EnumerateArray())
            {
                if (!r.TryGetProperty("name", out var name) || !r.TryGetProperty("latitude", out var lat) || !r.TryGetProperty("longitude", out var lon)) continue;
                var region = string.Join(", ", new[] { Text(r, "admin1"), Text(r, "country") }.Where(t => t.Length > 0).Distinct());
                places.Add(new WeatherPlace { Name = name.GetString() ?? "", Region = region, Latitude = lat.GetDouble(), Longitude = lon.GetDouble() });
                if (places.Count == 6) break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
        }
        return places.Where(p => p.Name.Length > 0).ToList();
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
