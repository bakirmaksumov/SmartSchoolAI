using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartSchoolAI.Services.I18n;

/// <summary>
/// The Math materials (Data/AMath: chapters, coursebook exercises, exit tests) in Uzbek and Russian. The texts were
/// translated ahead of time with the mathematics glossary (scripts/amath-i18n/translate_amath.py) into
/// Data/I18n/amath/{uz,ru}.json, English text → translation, which teachers can correct by hand. A page in another
/// language gets the same JSON with those texts swapped in; a text that has no translation stays in English.
/// Only the texts a student reads are swapped (<see cref="Keys"/>): ids, input kinds, answer keys and values, which
/// the marking compares, are never touched.
/// </summary>
public sealed class MaterialText
{
    /// <summary>The JSON properties that hold text to read. Keep in step with KEYS in translate_amath.py.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
    {
        "title", "summary", "lead", "goals", "alt", "caption", "vocab", "warmupBrief", "prompt", "hint", "solution",
        "ideas", "rule", "problem", "steps", "work", "fix", "formulas", "text", "intro", "stem", "answer", "options",
        "question", "label", "labels", "placeholder", "sections", "criteria", "xLabel", "yLabel", "suffix", "exercise",
        "error", "responses", "topic", "brief", "figure", "task", "action", "concept", "worked", "forms", "retry",
        "success", "order", "note", "unit", "rows", "papers",
    };

    private readonly Dictionary<string, Dictionary<string, string>> _byLanguage = new();
    private readonly ConcurrentDictionary<(string Language, string Json), string> _pages = new();

    /// <summary>The instance the app runs with (set when it is created), for views and code without injection.</summary>
    public static MaterialText? Shared { get; private set; }

    public MaterialText(IWebHostEnvironment env) : this(Path.Combine(env.ContentRootPath, "Data", "I18n", "amath")) => Shared = this;

    public MaterialText(string folder)
    {
        foreach (var language in new[] { UiText.Uzbek, UiText.Russian })
        {
            var file = Path.Combine(folder, language + ".json");
            _byLanguage[language] = File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? new()
                : new();
        }
    }

    /// <summary>The text in the language (the page's language when none is given); English when it has no translation.</summary>
    public string Text(string? english, string? language = null)
    {
        if (string.IsNullOrEmpty(english)) return english ?? "";
        return _byLanguage.TryGetValue(language ?? UiText.Current, out var map) && map.TryGetValue(english, out var t) && t.Length > 0
            ? t : english;
    }

    /// <summary><see cref="Text"/> with the app's instance (English when there is none, as in unit tests).</summary>
    public static string Of(string? english) => Shared?.Text(english) ?? english ?? "";

    /// <summary><see cref="Json"/> with the app's instance (the JSON as it is when there is none).</summary>
    public static string JsonOf(string json) => Shared?.Json(json) ?? json;

    /// <summary>A material's JSON in the language (the page's language when none is given). Kept per text, so a chapter is translated once.</summary>
    public string Json(string json, string? language = null)
    {
        language ??= UiText.Current;
        if (!_byLanguage.TryGetValue(language, out var map) || map.Count == 0 || string.IsNullOrEmpty(json)) return json;
        return _pages.GetOrAdd((language, json), key =>
        {
            var node = JsonNode.Parse(key.Json);
            Swap(node, null, map);
            return node?.ToJsonString() ?? key.Json;
        });
    }

    /// <summary>Swaps the texts of a JSON tree in place, into the page's language (or the one given).</summary>
    public void Swap(JsonNode? node, string? language = null)
    {
        if (_byLanguage.TryGetValue(language ?? UiText.Current, out var map) && map.Count > 0) Swap(node, null, map);
    }

    private static void Swap(JsonNode? node, string? key, Dictionary<string, string> map)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o.ToList())
                {
                    if (v is JsonValue value && Keys.Contains(k) && value.TryGetValue<string>(out var s) && map.TryGetValue(s, out var t) && t.Length > 0)
                        o[k] = t;
                    else Swap(v, k, map);
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue value && key is not null && Keys.Contains(key) && value.TryGetValue<string>(out var s) && map.TryGetValue(s, out var t) && t.Length > 0)
                        a[i] = t;
                    else Swap(a[i], key, map);
                }
                break;
        }
    }
}
