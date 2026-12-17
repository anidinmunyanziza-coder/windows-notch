using System;
using Atoll.Platform.Windows.Interop;
using Xunit;

namespace Atoll.UnitTests;

public class ToolsTests
{
    private const string Ephemeral = """
    [{"word":"ephemeral","phonetics":[{"text":"/əˈfɛm(ə)ɹəl/"}],
      "meanings":[
        {"partOfSpeech":"adjective","definitions":[
          {"definition":"Lasting for a short period of time.","example":"fame is ephemeral","synonyms":["fleeting"]},
          {"definition":"Existing for one day.","synonyms":[]}],
         "synonyms":["transient","fleeting"]},
        {"partOfSpeech":"noun","definitions":[{"definition":"Something which lasts for a short time.","synonyms":[]}],"synonyms":[]}]}]
    """;

    [Fact]
    public void Parse_puts_first_sense_of_each_part_of_speech_first()
    {
        var e = WordLookup.Parse(Ephemeral)!;
        Assert.Equal("ephemeral", e.Word);
        Assert.Equal("/əˈfɛm(ə)ɹəl/", e.Phonetic);
        Assert.Equal(3, e.Senses.Count);
        Assert.Equal("adjective", e.Senses[0].PartOfSpeech);
        Assert.Equal("fame is ephemeral", e.Senses[0].Example);
        Assert.Equal("noun", e.Senses[1].PartOfSpeech);
        Assert.Equal("Existing for one day.", e.Senses[2].Definition);
        Assert.Equal(new[] { "transient", "fleeting" }, e.Synonyms);
    }

    [Fact]
    public void Parse_returns_null_for_not_found_body()
    {
        Assert.Null(WordLookup.Parse("""{"title":"No Definitions Found"}"""));
        Assert.Null(WordLookup.Parse("[]"));
    }

    [Theory]
    [InlineData("  Ephemeral, gone by spring.", "Ephemeral")]
    [InlineData("\"well-known\"", "well-known")]
    [InlineData("don't", "don't")]
    [InlineData("1234 !!", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void WordFrom_takes_first_word_without_punctuation(string? selection, string? expected) =>
        Assert.Equal(expected, WordLookup.WordFrom(selection));

    [Fact]
    public void NextNight_is_3am_today_or_tomorrow()
    {
        Assert.Equal(new DateTime(2026, 12, 18, 3, 0, 0), RestartWatcher.NextNight(new DateTime(2026, 12, 17, 15, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 17, 3, 0, 0), RestartWatcher.NextNight(new DateTime(2026, 12, 17, 1, 0, 0)));
        // Less than 30 minutes away: wait for the next night.
        Assert.Equal(new DateTime(2026, 12, 18, 3, 0, 0), RestartWatcher.NextNight(new DateTime(2026, 12, 17, 2, 45, 0)));
    }

    [Theory]
    [InlineData(0x0409, 0x0409, "00000409")]
    [InlineData(0x0409, 0x0809, "00000809")]
    [InlineData(0x040C, 0x0000, "0000040C")]
    public void KlidFor_maps_plain_layouts(int lang, int device, string klid) =>
        Assert.Equal(klid, KeyboardLayoutMonitor.KlidFor(lang, device));

    [Theory]
    [InlineData("Headphones (WH-1000XM5)", AudioKind.Headphones)]
    [InlineData("Headset Earphone (Jabra)", AudioKind.Headphones)]
    [InlineData("DELL U2720Q (NVIDIA High Definition Audio)", AudioKind.Display)]
    [InlineData("LG TV (HDMI)", AudioKind.Display)]
    [InlineData("Speakers (Realtek(R) Audio)", AudioKind.Speakers)]
    public void KindOf_guesses_icon(string name, AudioKind kind) => Assert.Equal(kind, AudioSwitcher.KindOf(name));
}
