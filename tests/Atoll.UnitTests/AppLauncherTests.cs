using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class AppLauncherTests
{
    private static readonly (string Name, int Id)[] Apps =
    {
        ("Google Chrome", 1), ("Spotify", 2), ("Visual Studio Code", 3), ("Microsoft Edge", 4),
        ("Uninstall Spotify", 5), ("Notepad", 6), ("Discord", 7), ("File Explorer", 8), ("Calculator", 9),
    };

    [Theory]
    [InlineData("chrome", 1)]
    [InlineData("google chrome", 1)]
    [InlineData("spotify", 2)]
    [InlineData("spotfy", 2)]
    [InlineData("vs code", 3)]
    [InlineData("visual studio", 3)]
    [InlineData("edge", 4)]
    [InlineData("notepad", 6)]
    [InlineData("discrod", 7)]
    [InlineData("calc", 9)]
    [InlineData("uninstall spotify", 5)]
    public void Best_FindsClosestApp(string query, int expected) =>
        Assert.Equal(expected, AppLauncher.Best(Apps, a => a.Name, query)?.Id);

    [Theory]
    [InlineData("the meaning of life")]
    [InlineData("xyz")]
    public void Best_RejectsUnrelatedText(string query) =>
        Assert.Null(AppLauncher.Best(Apps, a => a.Name, query));
}
