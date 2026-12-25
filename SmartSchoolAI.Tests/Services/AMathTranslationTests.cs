using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SmartSchoolAI.Services.I18n;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>
/// Checks the real Uzbek and Russian dictionaries of the Math materials (Data/I18n/amath) against the materials
/// themselves (Data/AMath): every text a student reads has a translation, and a translation keeps the formulas,
/// markup and line breaks of its English text. The texts are collected as scripts/amath-i18n/translate_amath.py does.
/// </summary>
public class AMathTranslationTests
{
    private static readonly string[] Languages = { UiText.Uzbek, UiText.Russian };

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
            return dir!.FullName;
        }
    }

    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Dictionaries = new(() =>
        Languages.ToDictionary(l => l, l => JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(RepoRoot, "Data", "I18n", "amath", l + ".json")))!));

    // ---- the texts, as translate_amath.py collects them ----

    private static IEnumerable<string> Strings(JsonNode? node, string? key)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) foreach (var s in Strings(v, k)) yield return s;
                break;
            case JsonArray a:
                foreach (var v in a) foreach (var s in Strings(v, key)) yield return s;
                break;
            case JsonValue v when key is not null && MaterialText.Keys.Contains(key) && v.TryGetValue<string>(out var text):
                yield return text;
                break;
        }
    }

    private static readonly Regex MathPart = new(@"\$\$.+?\$\$|(?<!\\)\$.+?(?<!\\)\$|\\\(.+?\\\)|\\\[.+?\\\]", RegexOptions.Singleline);

    /// <summary>The text with each formula (KaTeX markup or TeX) replaced by ⟦n⟧, and the formulas in order.</summary>
    private static (string Masked, List<string> Parts) Mask(string text)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        int last = 0, i = 0;
        while ((i = text.IndexOf("<span class=\"katex", i, StringComparison.Ordinal)) >= 0)
        {
            var depth = 0;
            var end = -1;
            foreach (Match m in Regex.Matches(text[i..], @"<span\b|</span>"))
            {
                depth += m.Value == "<span" ? 1 : -1;
                if (depth == 0) { end = i + m.Index + m.Length; break; }
            }
            if (end < 0) break;
            sb.Append(text, last, i - last).Append('⟦').Append(parts.Count).Append('⟧');
            parts.Add(text[i..end]);
            last = i = end;
        }
        sb.Append(text, last, text.Length - last);
        var masked = MathPart.Replace(sb.ToString(), m => { parts.Add(m.Value); return $"⟦{parts.Count - 1}⟧"; });
        return (masked, parts);
    }

    private static bool Worth(string text)
    {
        var plain = Regex.Replace(Mask(text).Masked, @"<[^>]+>|⟦\d+⟧", " ");
        if (Regex.IsMatch(plain, @"^\s*\(?[ivx]+\)?\s*$")) return false;
        return Regex.IsMatch(plain, "[A-Za-z]{2,}");
    }

    private static readonly Lazy<HashSet<string>> MaterialTexts = new(() =>
    {
        var folder = Path.Combine(RepoRoot, "Data", "AMath");
        return Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "answers-index.json")
            .SelectMany(f => Strings(JsonNode.Parse(File.ReadAllText(f)), null))
            .Where(Worth)
            .ToHashSet(StringComparer.Ordinal);
    });

    /// <summary>Each English text with its translation, in every language.</summary>
    private static IEnumerable<(string Language, string English, string Text)> Pairs() =>
        Dictionaries.Value.SelectMany(d => d.Value.Select(p => (d.Key, p.Key, p.Value)));

    private static void NoFailures(List<string> failures, string what) =>
        Assert.True(failures.Count == 0, $"{failures.Count} {what}:\n" + string.Join("\n", failures.Take(15)));

    // ---- the checks ----

    [Fact]
    public void Every_text_of_the_materials_has_a_translation()
    {
        Assert.NotEmpty(MaterialTexts.Value);
        var failures = new List<string>();
        foreach (var language in Languages)
            foreach (var english in MaterialTexts.Value)
                if (!Dictionaries.Value[language].TryGetValue(english, out var t) || string.IsNullOrWhiteSpace(t))
                    failures.Add($"{language}: {Short(english)}");
        NoFailures(failures, "texts of the materials without a translation");
    }

    [Theory]
    [InlineData("amath/uz.json")]
    [InlineData("amath/ru.json")]
    [InlineData("uz.json")]
    [InlineData("ru.json")]
    public void A_dictionary_has_no_key_twice(string file)
    {
        // A JSON object may repeat a key and the deserializer keeps the last one silently: read the keys one by one.
        var bytes = File.ReadAllBytes(Path.Combine(RepoRoot, "Data", "I18n", file));
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var twice = new List<string>();
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && !seen.Add(reader.GetString()!))
                twice.Add(reader.GetString()!);
        NoFailures(twice, $"keys repeated in {file}");
    }

    /// <summary>A formula with the words of its \\text{…} left out: they are translated (scripts/amath-i18n/formula_text.json).</summary>
    private static string WithoutWords(string formula) => Regex.Replace(formula, @"\\(text|textbf)\{(?:[^{}]*\p{L}[^{}]*|[^{}\d]*)\}", @"\$1{…}");

    [Fact]
    public void A_translation_keeps_every_formula_unchanged()
    {
        var failures = new List<string>();
        foreach (var (language, english, text) in Pairs())
        {
            var want = Mask(english).Parts.Select(WithoutWords).Order(StringComparer.Ordinal);
            var got = Mask(text).Parts.Select(WithoutWords).Order(StringComparer.Ordinal);
            if (!want.SequenceEqual(got)) failures.Add($"{language}: {Short(english)} → {Short(text)}");
        }
        NoFailures(failures, "translations whose formulas changed");
    }

    [Fact]
    public void A_translation_keeps_the_markup_and_line_breaks()
    {
        static string Tags(string s) => string.Join(" ", Regex.Matches(Mask(s).Masked, @"</?([a-zA-Z][a-zA-Z0-9]*)").Select(m => m.Value).Order(StringComparer.Ordinal));
        static int Count(string s, string what) => (Mask(s).Masked.Length - Mask(s).Masked.Replace(what, "").Length) / what.Length;

        var failures = new List<string>();
        foreach (var (language, english, text) in Pairs())
        {
            if (Tags(english) != Tags(text)) failures.Add($"{language} tags: {Short(english)} → {Short(text)}");
            foreach (var mark in new[] { "**", "\n", "•" })
                if (Count(english, mark) != Count(text, mark))
                    failures.Add($"{language} {JsonSerializer.Serialize(mark)}: {Short(english)} → {Short(text)}");
        }
        NoFailures(failures, "translations whose markup changed");
    }

    [Fact]
    public void A_translation_has_no_stray_characters()
    {
        var failures = new List<string>();
        foreach (var (language, english, text) in Pairs())
        {
            if (string.IsNullOrWhiteSpace(text)) failures.Add($"{language} empty: {Short(english)}");
            // Formula markers of the translation step, the replacement character, zero-width and control characters.
            if (Regex.IsMatch(text, "[⟦⟧�​-‍⁠﻿]|[\u0000-\u0008\u000B\u000C\u000E-\u001F]"))
                failures.Add($"{language} stray character: {Short(text)}");
        }
        NoFailures(failures, "translations with stray characters");
    }

    [Fact]
    public void The_uzbek_translations_are_in_the_latin_alphabet_with_proper_o_and_g()
    {
        var failures = new List<string>();
        foreach (var (english, text) in Dictionaries.Value[UiText.Uzbek])
        {
            var words = Regex.Replace(Mask(text).Masked, "<[^>]+>", " ");
            if (Regex.IsMatch(words, @"\p{IsCyrillic}")) failures.Add($"Cyrillic: {Short(text)}");
            if (Regex.IsMatch(words, @"[OoGg]['`ʻ]")) failures.Add($"o' / g': {Short(text)}");
        }
        NoFailures(failures, "Uzbek translations with wrong letters");
    }

    [Fact]
    public void The_dictionaries_are_read_once_and_a_page_is_translated_once()
    {
        var text = new MaterialText(Path.Combine(RepoRoot, "Data", "I18n", "amath"));
        var english = MaterialTexts.Value.First();
        var json = JsonSerializer.Serialize(new { title = english });

        var first = text.Json(json, UiText.Russian);
        Assert.Same(first, text.Json(json, UiText.Russian));                     // cached, not swapped again
        Assert.Equal(Dictionaries.Value[UiText.Russian][english], (string?)JsonNode.Parse(first)!["title"]);
        Assert.Equal(json, text.Json(json, UiText.English));                       // English is never touched
    }

    private static string Short(string s) => s.Length > 120 ? s[..120] + "…" : s.Replace("\n", "\\n");
}
