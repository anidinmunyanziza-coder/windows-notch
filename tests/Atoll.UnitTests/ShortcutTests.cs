using System;
using System.IO;
using System.Linq;
using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class ShortcutTests
{
    [Theory]
    [InlineData("youtube.com", "https://youtube.com/")]
    [InlineData("https://github.com/anthropics", "https://github.com/anthropics")]
    [InlineData("  http://example.org/a?b=1 ", "http://example.org/a?b=1")]
    [InlineData("localhost:3000", "https://localhost:3000/")]
    public void NormalizesUrls(string input, string expected) =>
        Assert.Equal(expected, ShortcutLauncher.NormalizeUrl(input)!.AbsoluteUri);

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("notaurl")]
    [InlineData("ftp://files.example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows")]
    public void RejectsNonWebAddresses(string input) => Assert.Null(ShortcutLauncher.NormalizeUrl(input));

    [Theory]
    [InlineData("https://www.youtube.com/", "Youtube")]
    [InlineData("https://github.com/x", "Github")]
    [InlineData("https://mail.google.com/", "Mail")]
    public void NamesFromHost(string url, string name) =>
        Assert.Equal(name, ShortcutLauncher.NameFromUrl(new Uri(url)));

    [Fact]
    public void PrefersAppleTouchIconThenLargestAndSkipsSvg()
    {
        const string html = """
            <head>
            <link rel="icon" href="/favicon-16.png" sizes="16x16">
            <link rel="icon" type="image/svg+xml" href="/icon.svg">
            <link rel='icon' href='https://cdn.example.com/i-192.png' sizes='192x192'>
            <link href="/apple.png" rel="apple-touch-icon">
            <link rel="stylesheet" href="/site.css">
            <link rel="icon" href="data:image/png;base64,AAAA">
            </head>
            """;
        var links = ShortcutIcons.IconLinks(html, new Uri("https://example.com/page")).Select(u => u.AbsoluteUri).ToList();
        Assert.Equal(new[] { "https://example.com/apple.png", "https://cdn.example.com/i-192.png", "https://example.com/favicon-16.png" }, links);
    }

    [Fact]
    public void StoreSeedsSavesAndReorders()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atoll-shortcuts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ShortcutStore(dir);
            store.Load();
            Assert.Equal(3, store.Items.Count);
            var web = DockShortcut.Create(ShortcutKind.Website, "Example", "https://example.com/");
            store.Add(web);
            store.Move(web, 0);

            var again = new ShortcutStore(dir);
            again.Load();
            Assert.Equal(4, again.Items.Count);
            Assert.Equal(web, again.Items[0]);
            again.Remove(again.Items[0]);
            Assert.Equal(3, new ShortcutStore(dir).Also(s => s.Load()).Items.Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}

internal static class TestExtensions
{
    public static T Also<T>(this T t, Action<T> a) { a(t); return t; }
}
