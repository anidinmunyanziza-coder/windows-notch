using System;
using Atoll.Platform.Windows.Interop;
using Atoll.Platform.Windows.Windowing;
using Xunit;

namespace Atoll.UnitTests;

public class LaunchpadAndBadgeTests
{
    private static readonly (string App, string? AppId)[] Senders =
    {
        ("Discord", "com.squirrel.Discord.Discord"),
        ("Discord", "com.squirrel.Discord.Discord"),
        ("Mail", "microsoft.windowscommunicationsapps_8wekyb3d8bbwe!microsoft.windowslive.mail"),
        ("Snipping Tool", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App"),
    };

    [Fact]
    public void Badge_counts_notifications_from_the_tiles_app_by_id()
    {
        var s = DockShortcut.Create(ShortcutKind.App, "Discord", "com.squirrel.Discord.Discord");
        Assert.Equal(2, DockBadges.Count(s, Senders));
    }

    [Fact]
    public void Badge_falls_back_to_the_app_name()
    {
        var s = DockShortcut.Create(ShortcutKind.App, "Mail", "SomeOtherId");
        Assert.Equal(1, DockBadges.Count(s, Senders));
    }

    [Fact]
    public void Only_app_tiles_get_badges()
    {
        var site = DockShortcut.Create(ShortcutKind.Website, "Discord", "https://discord.com");
        var folder = DockShortcut.Create(ShortcutKind.Folder, "Mail", @"C:\Mail");
        Assert.Equal(0, DockBadges.Count(site, Senders));
        Assert.Equal(0, DockBadges.Count(folder, Senders));
    }

    [Theory]
    [InlineData(1, "1")]
    [InlineData(99, "99")]
    [InlineData(100, "99+")]
    public void Badge_label_caps_at_99(int n, string label) => Assert.Equal(label, DockBadges.Label(n));

    [Theory]
    [InlineData("vis", "Visual Studio Code", 3)]
    [InlineData("code", "Visual Studio Code", 2)]
    [InlineData("tudi", "Visual Studio Code", 1)]
    [InlineData("xyz", "Visual Studio Code", 0)]
    [InlineData("CALC", "Calculator", 3)]
    public void Launchpad_search_ranks_name_start_then_word_start_then_contains(string q, string name, int score)
        => Assert.Equal(score, LaunchpadWindow.Match(q, name));
}

public class AppVolumeTests
{
    [Theory]
    [InlineData("Spotify", "Spotify", "Spotify")]
    [InlineData("", "discord", "Discord")]
    [InlineData(null, "my_game-client", "My Game Client")]
    [InlineData("msedge.exe", "msedge", "Msedge")]
    [InlineData("  Microsoft Edge ", "msedge", "Microsoft Edge")]
    public void Mixer_names_use_the_exe_description_else_the_process(string? description, string process, string name)
        => Assert.Equal(name, AppVolumes.FriendlyName(description, process));
}

