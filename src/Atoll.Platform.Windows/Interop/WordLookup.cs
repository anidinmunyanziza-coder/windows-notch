using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Atoll.Platform.Windows.Interop;

/// <summary>One sense of a word: "adjective", "Lasting for a very short time.".</summary>
public sealed record WordSense(string PartOfSpeech, string Definition, string? Example);

public sealed record WordEntry(string Word, string? Phonetic, IReadOnlyList<WordSense> Senses, IReadOnlyList<string> Synonyms);

/// <summary>
/// English definitions for Look Up, from Free Dictionary API
/// (dictionaryapi.dev): free, no account or key. Only the looked-up word is sent.
/// </summary>
public static class WordLookup
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>The word to look up from a selection: the first word, without
    /// punctuation; null when there isn't one.</summary>
    public static string? WordFrom(string? selection)
    {
        if (string.IsNullOrWhiteSpace(selection)) return null;
        var first = selection.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        var word = new string(first.Where(c => char.IsLetter(c) || c is '-' or '\'').ToArray()).Trim('-', '\'');
        return word.Length is > 0 and <= 40 ? word : null;
    }

    /// <summary>Null when the word isn't in the dictionary; throws on network errors.</summary>
    public static async Task<WordEntry?> LookUpAsync(string word, CancellationToken ct = default)
    {
        var url = "https://api.dictionaryapi.dev/api/v2/entries/en/" + Uri.EscapeDataString(word.ToLowerInvariant());
        using var res = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Reads the API's JSON: up to 3 senses, the first per part of
    /// speech first, and up to 5 synonyms.</summary>
    public static WordEntry? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;

        string? word = null, phonetic = null;
        var firsts = new List<WordSense>();
        var rest = new List<WordSense>();
        var synonyms = new List<string>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            word ??= Str(entry, "word");
            phonetic ??= Str(entry, "phonetic");
            if (phonetic is null && entry.TryGetProperty("phonetics", out var ph) && ph.ValueKind == JsonValueKind.Array)
                phonetic = ph.EnumerateArray().Select(p => Str(p, "text")).FirstOrDefault(t => !string.IsNullOrEmpty(t));
            if (!entry.TryGetProperty("meanings", out var meanings) || meanings.ValueKind != JsonValueKind.Array) continue;
            foreach (var m in meanings.EnumerateArray())
            {
                var pos = Str(m, "partOfSpeech") ?? "";
                AddSynonyms(m, synonyms);
                if (!m.TryGetProperty("definitions", out var defs) || defs.ValueKind != JsonValueKind.Array) continue;
                var first = true;
                foreach (var d in defs.EnumerateArray())
                {
                    if (Str(d, "definition") is not { Length: > 0 } text) continue;
                    var sense = new WordSense(pos, text, Str(d, "example"));
                    if (first && firsts.All(s => s.PartOfSpeech != pos)) firsts.Add(sense); else rest.Add(sense);
                    first = false;
                    AddSynonyms(d, synonyms);
                }
            }
        }
        if (word is null || firsts.Count + rest.Count == 0) return null;
        var senses = firsts.Concat(rest).Take(3).ToList();
        return new WordEntry(word, phonetic, senses,
            synonyms.Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList());
    }

    private static void AddSynonyms(JsonElement e, List<string> into)
    {
        if (e.TryGetProperty("synonyms", out var s) && s.ValueKind == JsonValueKind.Array)
            foreach (var x in s.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } v) into.Add(v);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
}
