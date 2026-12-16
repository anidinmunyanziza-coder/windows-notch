using System;
using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class AppUpdaterTests
{
    [Theory]
    [InlineData("v1.3.0", "1.3.0")]
    [InlineData("1.3", "1.3.0")]
    [InlineData("V2.0.1", "2.0.1")]
    [InlineData("1.3.0+3c0882ba56bab54f5fce3a71c1d91e4d7ec73d94", "1.3.0")]
    [InlineData("v1.4.0-beta", "1.4.0")]
    public void ParsesTags(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), AppUpdater.ParseTag(tag));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("f4hz_")]
    [InlineData("latest")]
    public void RejectsNonVersionTags(string? tag) => Assert.Null(AppUpdater.ParseTag(tag));

    [Theory]
    [InlineData("1.4.0", "1.3.0", true)]
    [InlineData("1.3.1", "1.3.0", true)]
    [InlineData("1.3.0", "1.3.0", false)]
    [InlineData("1.2.9", "1.3.0", false)]
    [InlineData("1.3.0", "1.3", false)]
    public void ComparesVersions(string candidate, string current, bool newer) =>
        Assert.Equal(newer, AppUpdater.IsNewer(Version.Parse(candidate), Version.Parse(current)));
}
