using System.Text.Json.Nodes;
using SmartSchoolAI.Services.I18n;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

public class MaterialTextTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "material-text-" + Guid.NewGuid().ToString("N"));

    public MaterialTextTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "ru.json"), """
            { "Find $x$.": "Найдите $x$.", "Series": "Ряды", "Root": "Корень", "A root makes it zero.": "Корень обращает его в ноль.",
              "a": "а", "number": "число", "-32": "минус 32" }
            """);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
            return dir!.FullName;
        }
    }

    [Fact]
    public void The_texts_a_student_reads_are_swapped_and_what_the_marking_compares_is_not()
    {
        var text = new MaterialText(_folder);
        var json = """
            { "key": "pm1-series", "title": "Series", "vocab": [["Root", "$r$", "A root makes it zero."]],
              "warmup": [{ "prompt": "Find $x$.", "inputs": [{ "label": "a", "kind": "number" }], "answers": [{ "value": "-32" }] }] }
            """;

        var shown = JsonNode.Parse(text.Json(json, UiText.Russian))!;

        Assert.Equal("Ряды", (string?)shown["title"]);
        Assert.Equal("Корень", (string?)shown["vocab"]![0]![0]);
        Assert.Equal("$r$", (string?)shown["vocab"]![0]![1]);
        Assert.Equal("Корень обращает его в ноль.", (string?)shown["vocab"]![0]![2]);
        Assert.Equal("Найдите $x$.", (string?)shown["warmup"]![0]!["prompt"]);
        Assert.Equal("а", (string?)shown["warmup"]![0]!["inputs"]![0]!["label"]);
        // Ids, kinds and answer values stay as they are, whatever the dictionary holds.
        Assert.Equal("pm1-series", (string?)shown["key"]);
        Assert.Equal("number", (string?)shown["warmup"]![0]!["inputs"]![0]!["kind"]);
        Assert.Equal("-32", (string?)shown["warmup"]![0]!["answers"]![0]!["value"]);
    }

    [Fact]
    public void English_and_texts_without_a_translation_stay_as_written()
    {
        var text = new MaterialText(_folder);
        const string json = """{"title":"Series","summary":"Not translated yet"}""";

        Assert.Equal(json, text.Json(json, UiText.English));
        Assert.Equal(json, text.Json(json, UiText.Uzbek));                       // no uz.json in this folder
        Assert.Equal("Not translated yet", (string?)JsonNode.Parse(text.Json(json, UiText.Russian))!["summary"]);
        Assert.Equal("Ряды", text.Text("Series", UiText.Russian));
        Assert.Equal("Sequences", text.Text("Sequences", UiText.Russian));
    }

    [Fact]
    public void The_translation_script_and_the_server_swap_the_same_properties()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot, "scripts", "amath-i18n", "translate_amath.py"));
        var block = System.Text.RegularExpressions.Regex.Match(script, @"KEYS = \{(.*?)\}", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var keys = System.Text.RegularExpressions.Regex.Matches(block, "\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(keys.SetEquals(MaterialText.Keys), "KEYS in translate_amath.py and MaterialText.Keys differ.");
    }

    [Fact]
    public void Every_translation_of_the_materials_keeps_its_formulas()
    {
        foreach (var language in new[] { UiText.Uzbek, UiText.Russian })
        {
            var file = Path.Combine(RepoRoot, "Data", "I18n", "amath", language + ".json");
            if (!File.Exists(file)) continue;
            var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;
            foreach (var (en, t) in map)
            {
                var formulas = System.Text.RegularExpressions.Regex.Matches(en, @"\$\$.+?\$\$|(?<!\\)\$.+?(?<!\\)\$", System.Text.RegularExpressions.RegexOptions.Singleline).Select(m => System.Text.RegularExpressions.Regex.Replace(m.Value, @"\\(text|textbf)\{(?:[^{}]*\p{L}[^{}]*|[^{}\d]*)\}", @"\$1{…}")).Order().ToList();
                var kept = System.Text.RegularExpressions.Regex.Matches(t, @"\$\$.+?\$\$|(?<!\\)\$.+?(?<!\\)\$", System.Text.RegularExpressions.RegexOptions.Singleline).Select(m => System.Text.RegularExpressions.Regex.Replace(m.Value, @"\\(text|textbf)\{(?:[^{}]*\p{L}[^{}]*|[^{}\d]*)\}", @"\$1{…}")).Order().ToList();
                Assert.True(formulas.SequenceEqual(kept), $"{language}: the formulas of \"{en}\" changed in \"{t}\".");
            }
        }
    }
}
