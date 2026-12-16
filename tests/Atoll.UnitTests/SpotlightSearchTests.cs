using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class SpotlightSearchTests
{
    [Theory]
    [InlineData("2+3*4", 14)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("2^10", 1024)]
    [InlineData("10/4", 2.5)]
    [InlineData("-3+5", 2)]
    [InlineData("sqrt(16)+1", 5)]
    [InlineData("50%*200", 100)]
    [InlineData("15% of 80", 12)]
    [InlineData("1,000 * 3", 3000)]
    public void Calculates(string text, double expected) =>
        Assert.Equal(expected, SpotlightSearch.Calculate(text)!.Value, 6);

    [Theory]
    [InlineData("42")]
    [InlineData("spotify")]
    [InlineData("covid-19")]
    [InlineData("2+")]
    [InlineData("(1+2")]
    [InlineData("report 2024")]
    public void IgnoresNonMaths(string text) => Assert.Null(SpotlightSearch.Calculate(text));

    [Theory]
    [InlineData("5 km in miles", "3.1069")]
    [InlineData("100 f to c", "37.7778")]
    [InlineData("0 c to f", "32")]
    [InlineData("2 gb to mb", "2000")]
    [InlineData("90 min to hours", "1.5")]
    [InlineData("1 lb to g", "453.5924")]
    public void Converts(string text, string value) =>
        Assert.Equal(value, SpotlightSearch.Convert(text)!.Value.Value);

    [Theory]
    [InlineData("5 km to kg")]
    [InlineData("5 parsecs to km")]
    [InlineData("hello to world")]
    public void RejectsBadConversions(string text) => Assert.Null(SpotlightSearch.Convert(text));
}
