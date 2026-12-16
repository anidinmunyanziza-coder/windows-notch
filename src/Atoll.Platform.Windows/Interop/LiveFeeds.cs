using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Platform.Windows.Interop;

public sealed record Side(string Abbr, string Name, string Score, string? Logo);

/// <summary>A game: <see cref="State"/> is "pre", "in" or "post".</summary>
public sealed record Game(string Id, string League, Side Away, Side Home, string State, string Detail, DateTime Start);

public sealed record Flight(string Callsign, string? Type, bool OnGround, int? AltitudeFt, int? SpeedKt, int? ClimbFpm);

/// <summary>
/// Data for Live Activities: scores from ESPN's public scoreboards and live
/// flight positions from adsb.lol. Both are free and need no account; only
/// the flight number you typed is sent (to adsb.lol).
/// </summary>
public static class LiveFeeds
{
    // ESPN sends gzip even when not asked.
    private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    static LiveFeeds() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("AtollNotch/1.0");

    /// <summary>Leagues searched for your teams: (sport/league path, short label).</summary>
    public static readonly (string Path, string Label)[] Leagues =
    {
        ("basketball/nba", "NBA"), ("basketball/wnba", "WNBA"), ("football/nfl", "NFL"),
        ("baseball/mlb", "MLB"), ("hockey/nhl", "NHL"), ("football/college-football", "NCAAF"),
        ("basketball/mens-college-basketball", "NCAAM"),
        ("soccer/eng.1", "Premier League"), ("soccer/esp.1", "LaLiga"), ("soccer/ger.1", "Bundesliga"),
        ("soccer/ita.1", "Serie A"), ("soccer/fra.1", "Ligue 1"), ("soccer/usa.1", "MLS"),
        ("soccer/uefa.champions", "Champions League"),
    };

    /// <summary>ESPN's current day (which still holds last night's late games
    /// in the morning) plus today's local date, merged.</summary>
    public static async Task<List<Game>> ScoreboardAsync(string path, string label, CancellationToken ct = default)
    {
        var url = $"https://site.api.espn.com/apis/site/v2/sports/{path}/scoreboard";
        var pages = await Task.WhenAll(
            Http.GetStringAsync(url, ct),
            Http.GetStringAsync(url + "?dates=" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), ct));
        return pages.SelectMany(p => ParseScoreboard(p, label)).GroupBy(g => g.Id).Select(g => g.First()).ToList();
    }

    public static List<Game> ParseScoreboard(string json, string label)
    {
        var games = new List<Game>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("events", out var events)) return games;
        foreach (var e in events.EnumerateArray())
        {
            try
            {
                var comp = e.GetProperty("competitions")[0];
                Side? home = null, away = null;
                foreach (var c in comp.GetProperty("competitors").EnumerateArray())
                {
                    var t = c.GetProperty("team");
                    var side = new Side(
                        Str(t, "abbreviation") ?? "?",
                        Str(t, "displayName") ?? Str(t, "name") ?? "?",
                        Str(c, "score") ?? "",
                        Str(t, "logo"));
                    if (Str(c, "homeAway") == "home") home = side; else away = side;
                }
                if (home is null || away is null) continue;
                var type = e.GetProperty("status").GetProperty("type");
                var start = DateTime.TryParse(Str(e, "date"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.UtcNow;
                games.Add(new Game(Str(e, "id") ?? "", label, away, home,
                    Str(type, "state") ?? "pre", Str(type, "shortDetail") ?? "", start));
            }
            catch { /* odd event; skip */ }
        }
        return games;
    }

    /// <summary>True when one of the two teams matches a name you follow.</summary>
    public static bool Follows(Game g, IReadOnlyList<string> teams) =>
        teams.Any(t => Matches(g.Home, t) || Matches(g.Away, t));

    private static bool Matches(Side s, string team)
    {
        team = team.Trim();
        if (team.Length < 2) return false;
        if (string.Equals(s.Abbr, team, StringComparison.OrdinalIgnoreCase)) return true;
        // Whole words only, so "City" doesn't match every "... City".
        var words = s.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var want = team.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (want.Length == 0) return false;
        for (var i = 0; i + want.Length <= words.Length; i++)
            if (want.Select((w, j) => string.Equals(words[i + j], w, StringComparison.OrdinalIgnoreCase)).All(x => x))
                return want.Length > 1 || !Common.Contains(team, StringComparer.OrdinalIgnoreCase);
        return false;
    }

    private static readonly string[] Common = { "City", "United", "FC", "State", "New", "Real", "Club", "St." };

    /// <summary>A flight in the air (or on the ground with a transponder on),
    /// by its ICAO callsign such as "UAL123". Null when it isn't broadcasting.</summary>
    public static async Task<Flight?> FlightAsync(string callsign, CancellationToken ct = default)
    {
        var cs = callsign.Trim().ToUpperInvariant().Replace(" ", "");
        if (cs.Length < 3) return null;
        var json = await Http.GetStringAsync("https://api.adsb.lol/v2/callsign/" + Uri.EscapeDataString(cs), ct);
        return ParseFlight(json, cs);
    }

    public static Flight? ParseFlight(string json, string callsign)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("ac", out var list) || list.GetArrayLength() == 0) return null;
        var a = list[0];
        var alt = a.TryGetProperty("alt_baro", out var ab) ? ab : default;
        var ground = alt.ValueKind == JsonValueKind.String;
        return new Flight(
            (Str(a, "flight") ?? callsign).Trim(),
            Str(a, "t"),
            ground,
            alt.ValueKind == JsonValueKind.Number ? alt.GetInt32() : null,
            a.TryGetProperty("gs", out var gs) && gs.ValueKind == JsonValueKind.Number ? (int)Math.Round(gs.GetDouble()) : null,
            a.TryGetProperty("baro_rate", out var br) && br.ValueKind == JsonValueKind.Number ? br.GetInt32() : null);
    }

    /// <summary>"Climbing · 12,300 ft · 410 kt".</summary>
    public static string Describe(Flight f)
    {
        if (f.OnGround) return "On the ground" + (f.SpeedKt is > 3 ? $" · taxiing {f.SpeedKt} kt" : "");
        var phase = f.ClimbFpm switch { > 400 => "Climbing", < -400 => "Descending", _ => "Cruising" };
        var parts = new List<string> { phase };
        if (f.AltitudeFt is { } alt) parts.Add($"{alt.ToString("#,0", CultureInfo.CurrentCulture)} ft");
        if (f.SpeedKt is { } kt) parts.Add($"{kt} kt");
        return string.Join(" · ", parts);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null
            : null;
}
