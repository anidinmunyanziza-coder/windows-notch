using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Platform.Windows.Interop;

public sealed record Place(string Name, string Country, double Lat, double Lon, string TimeZone);

public sealed record HourTemp(DateTime Time, double Temp, int Code);

public sealed record WeatherNow(Place Place, double Temp, int Code, bool IsDay, double High, double Low,
    IReadOnlyList<HourTemp> Next, DateTime FetchedAt);

/// <summary>
/// Weather from Open-Meteo (free, no account or key). Only the city name you
/// typed and its coordinates are sent. Places are looked up once and cached.
/// </summary>
public static class Weather
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly Dictionary<string, Place?> Places = new(StringComparer.OrdinalIgnoreCase);

    static Weather() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("AtollNotch/1.0");

    public static async Task<Place?> FindAsync(string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0) return null;
        lock (Places) if (Places.TryGetValue(name, out var hit)) return hit;

        var url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(name);
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        Place? place = null;
        if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
        {
            var r = results[0];
            place = new Place(
                r.GetProperty("name").GetString() ?? name,
                r.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "",
                r.GetProperty("latitude").GetDouble(),
                r.GetProperty("longitude").GetDouble(),
                r.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "UTC" : "UTC");
        }
        lock (Places) Places[name] = place;
        return place;
    }

    public static async Task<WeatherNow> CurrentAsync(Place p, bool fahrenheit, CancellationToken ct = default)
    {
        var url = FormattableString.Invariant(
            $"https://api.open-meteo.com/v1/forecast?latitude={p.Lat:0.####}&longitude={p.Lon:0.####}") +
            "&current=temperature_2m,weather_code,is_day&hourly=temperature_2m,weather_code" +
            "&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=2" +
            (fahrenheit ? "&temperature_unit=fahrenheit" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, ct));
        var root = doc.RootElement;
        var cur = root.GetProperty("current");
        var daily = root.GetProperty("daily");
        var hourly = root.GetProperty("hourly");

        var curTime = DateTime.Parse(cur.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
        var times = hourly.GetProperty("time").EnumerateArray().Select(t => DateTime.Parse(t.GetString()!, CultureInfo.InvariantCulture)).ToList();
        var temps = hourly.GetProperty("temperature_2m").EnumerateArray().Select(t => t.GetDouble()).ToList();
        var codes = hourly.GetProperty("weather_code").EnumerateArray().Select(t => t.GetInt32()).ToList();
        var next = new List<HourTemp>();
        for (var i = 0; i < times.Count && next.Count < 5; i++)
            if (times[i] > curTime) next.Add(new HourTemp(times[i], temps[i], codes[i]));

        return new WeatherNow(p,
            cur.GetProperty("temperature_2m").GetDouble(),
            cur.GetProperty("weather_code").GetInt32(),
            cur.GetProperty("is_day").GetInt32() == 1,
            daily.GetProperty("temperature_2m_max")[0].GetDouble(),
            daily.GetProperty("temperature_2m_min")[0].GetDouble(),
            next, DateTime.UtcNow);
    }

    /// <summary>WMO weather code → short description.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Cloudy",
        45 or 48 => "Fog",
        51 or 53 or 55 or 56 or 57 => "Drizzle",
        61 or 63 or 80 or 81 => "Rain",
        65 or 82 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 77 or 85 => "Snow",
        75 or 86 => "Heavy snow",
        95 => "Thunderstorm",
        96 or 99 => "Storm with hail",
        _ => "—",
    };

    /// <summary>The kind of sky, for picking an icon.</summary>
    public static string Kind(int code, bool day) => code switch
    {
        0 or 1 => day ? "sun" : "moon",
        2 => day ? "partly" : "moon",
        3 => "cloud",
        45 or 48 => "fog",
        >= 51 and <= 67 or >= 80 and <= 82 => "rain",
        >= 71 and <= 77 or 85 or 86 => "snow",
        >= 95 => "storm",
        _ => "cloud",
    };

    /// <summary>The time now in an IANA time zone ("Europe/London").</summary>
    public static DateTime TimeIn(string ianaZone)
    {
        try { return TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, ianaZone); }
        catch { return DateTime.UtcNow; }
    }
}
