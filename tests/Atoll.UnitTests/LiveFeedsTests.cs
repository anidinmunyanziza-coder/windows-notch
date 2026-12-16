using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class LiveFeedsTests
{
    private const string Scoreboard = """
    {"events":[{"id":"401","date":"2026-12-17T00:00Z",
      "status":{"type":{"state":"in","shortDetail":"Q3 4:12"}},
      "competitions":[{"competitors":[
        {"homeAway":"home","score":"88","team":{"abbreviation":"BOS","displayName":"Boston Celtics","logo":"https://x/bos.png"}},
        {"homeAway":"away","score":"80","team":{"abbreviation":"WSH","displayName":"Washington Wizards"}}]}]}]}
    """;

    [Fact]
    public void ParsesAGame()
    {
        var g = Assert.Single(LiveFeeds.ParseScoreboard(Scoreboard, "NBA"));
        Assert.Equal("BOS", g.Home.Abbr);
        Assert.Equal("88", g.Home.Score);
        Assert.Equal("WSH", g.Away.Abbr);
        Assert.Equal("in", g.State);
        Assert.Equal("Q3 4:12", g.Detail);
        Assert.Equal("NBA", g.League);
    }

    [Theory]
    [InlineData("Celtics", true)]
    [InlineData("celtics", true)]
    [InlineData("BOS", true)]
    [InlineData("Boston Celtics", true)]
    [InlineData("Wizards", true)]
    [InlineData("Lakers", false)]
    [InlineData("Celt", false)]
    public void FollowsByNameOrAbbreviation(string team, bool expected)
    {
        var g = LiveFeeds.ParseScoreboard(Scoreboard, "NBA")[0];
        Assert.Equal(expected, LiveFeeds.Follows(g, new[] { team }));
    }

    [Fact]
    public void CommonWordAloneDoesNotMatch()
    {
        var json = Scoreboard.Replace("Boston Celtics", "Manchester City");
        var g = LiveFeeds.ParseScoreboard(json, "EPL")[0];
        Assert.False(LiveFeeds.Follows(g, new[] { "City" }));
        Assert.True(LiveFeeds.Follows(g, new[] { "Manchester City" }));
    }

    [Fact]
    public void ParsesAFlightInTheAir()
    {
        var f = LiveFeeds.ParseFlight("""{"ac":[{"flight":"AAL1206 ","t":"B738","alt_baro":35000,"gs":546.6,"baro_rate":-64}]}""", "AAL1206");
        Assert.NotNull(f);
        Assert.Equal("AAL1206", f!.Callsign);
        Assert.False(f.OnGround);
        Assert.Equal("Cruising · 35,000 ft · 547 kt", LiveFeeds.Describe(f).Replace(' ', ','));
    }

    [Fact]
    public void ParsesAFlightOnTheGround()
    {
        var f = LiveFeeds.ParseFlight("""{"ac":[{"flight":"UAL1","alt_baro":"ground","gs":12}]}""", "UAL1");
        Assert.True(f!.OnGround);
        Assert.Equal("On the ground · taxiing 12 kt", LiveFeeds.Describe(f));
    }

    [Fact]
    public void NoFlightWhenNotBroadcasting() =>
        Assert.Null(LiveFeeds.ParseFlight("""{"ac":[],"total":0}""", "UAL1"));
}
