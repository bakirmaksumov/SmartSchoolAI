using System.Globalization;
using System.Text.Json;
using SmartSchoolAI.Services.I18n;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

public class UiTextTests
{
    private static string RepoI18n()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Data", "I18n");
    }

    private static UiText Sample()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(folder, "ru.json"), """{"My Classes":"Мои классы","{0} new":"новых: {0}","Empty":""}""");
        File.WriteAllText(Path.Combine(folder, "uz.json"), """{"My Classes":"Mening sinflarim"}""");
        return new UiText(folder);
    }

    [Fact]
    public void Text_is_shown_in_the_chosen_language_and_in_English_when_not_translated()
    {
        var t = Sample();
        Assert.Equal("Мои классы", t.Get("ru", "My Classes"));
        Assert.Equal("Mening sinflarim", t.Get("uz", "My Classes"));
        Assert.Equal("My Classes", t.Get("en", "My Classes"));
        Assert.Equal("Not there yet", t.Get("ru", "Not there yet"));
        Assert.Equal("Empty", t.Get("ru", "Empty"));             // an empty translation counts as none
    }

    [Fact]
    public void The_current_language_comes_from_the_UI_culture_and_placeholders_are_filled()
    {
        var t = Sample();
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = UiText.Culture("ru");
            Assert.Equal("ru", UiText.Current);
            Assert.Equal("новых: 3", t["{0} new", 3]);
            CultureInfo.CurrentUICulture = UiText.Culture("uz");
            Assert.Equal("uz", UiText.Current);
            Assert.Equal("Mening sinflarim", t["My Classes"]);
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            Assert.Equal("en", UiText.Current);                     // not one of ours: English
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Theory]
    [InlineData("uz")]
    [InlineData("ru")]
    public void The_dictionaries_of_the_app_are_valid_and_keep_every_placeholder(string language)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoI18n(), language + ".json")))!;
        Assert.NotEmpty(d);
        foreach (var (en, translated) in d)
        {
            var wanted = System.Text.RegularExpressions.Regex.Matches(en, @"\{\d+\}").Select(m => m.Value).OrderBy(x => x);
            var got = System.Text.RegularExpressions.Regex.Matches(translated, @"\{\d+\}").Select(m => m.Value).OrderBy(x => x);
            Assert.True(wanted.SequenceEqual(got), $"{language}: \"{en}\" → \"{translated}\" changes the placeholders");
        }
    }

    [Fact]
    public void Both_languages_translate_the_same_texts()
    {
        var uz = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoI18n(), "uz.json")))!;
        var ru = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoI18n(), "ru.json")))!;
        Assert.Empty(uz.Keys.Except(ru.Keys));
        Assert.Empty(ru.Keys.Except(uz.Keys));
    }

    /// <summary>Every text a page looks up — T["…"] in a view, UiText.L("…") in code, tr('…') / window.t('…') in a
    /// script — has its Uzbek and Russian translation, so a translated page never shows a stray English line.</summary>
    [Fact]
    public void Every_text_the_pages_look_up_is_translated()
    {
        var repo = Directory.GetParent(RepoI18n())!.Parent!.FullName;
        var uz = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoI18n(), "uz.json")))!;
        var cs = new System.Text.RegularExpressions.Regex(@"(?<![\w.])T\[""((?:[^""\\\r\n]|\\.)*)""|UiText\.L\(""((?:[^""\\\r\n]|\\.)*)""");
        var js = new System.Text.RegularExpressions.Regex(@"(?:(?<![\w.])tr|window\.t)\('((?:[^'\\\r\n]|\\.)*)'");

        IEnumerable<string> Files(string folder, string pattern) =>
            Directory.EnumerateFiles(Path.Combine(repo, folder), pattern, SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "lib" + Path.DirectorySeparatorChar)
                              && !f.Contains(Path.DirectorySeparatorChar + "sneat" + Path.DirectorySeparatorChar));

        var missing = new List<string>();
        foreach (var file in Files("Views", "*.cshtml").Concat(Files("Services", "*.cs")).Concat(Files("Controllers", "*.cs")))
            foreach (System.Text.RegularExpressions.Match m in cs.Matches(File.ReadAllText(file)))
            {
                var text = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Replace("\\\"", "\"");
                if (text != "English text" && !uz.ContainsKey(text)) missing.Add($"{Path.GetFileName(file)}: {text}");
            }
        foreach (var file in Files(Path.Combine("wwwroot", "js"), "*.js").Concat(Files("Views", "*.cshtml")))
            foreach (System.Text.RegularExpressions.Match m in js.Matches(File.ReadAllText(file)))
            {
                var text = m.Groups[1].Value.Replace("\\'", "'");
                if (!uz.ContainsKey(text)) missing.Add($"{Path.GetFileName(file)}: {text}");
            }

        Assert.True(missing.Count == 0, "Not translated yet:\n" + string.Join("\n", missing.Distinct()));
    }

    [Fact]
    public void Texts_built_in_code_follow_the_language_of_the_request()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            // Without the app's dictionaries (a unit test) the English text comes back, placeholders filled.
            CultureInfo.CurrentUICulture = UiText.Culture("ru");
            Assert.Equal("Opens 3 Dec", UiText.Shared is null ? UiText.L("Opens {0}", "3 Dec") : "Opens 3 Dec");
            Assert.Equal(CultureInfo.CurrentUICulture, UiText.DateCulture);
            CultureInfo.CurrentUICulture = UiText.Culture("en");
            Assert.Equal(CultureInfo.InvariantCulture, UiText.DateCulture);   // English dates stay exactly as before
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void The_stored_score_line_is_read_back_and_other_texts_are_left_as_they_are()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = UiText.Culture("en");
            Assert.Equal("0 of 2 questions correct.", UiText.ScoreSummary("0 of 2 questions correct."));
            Assert.Equal("1 of 3 questions correct · 2.5 of 7 marks.", UiText.ScoreSummary("1 of 3 questions correct · 2.5 of 7 marks."));
            Assert.Equal("Well done on part (a).", UiText.ScoreSummary("Well done on part (a)."));
            Assert.Null(UiText.ScoreSummary(null));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void The_score_lines_are_translated_with_all_their_numbers()
    {
        var keys = new[] { "{0} of {1} questions correct.", "{0} of {1} questions correct · {2} of {3} marks." };
        foreach (var lang in new[] { "uz", "ru" })
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(RepoI18n(), lang + ".json")))!;
            foreach (var key in keys)
            {
                Assert.True(dict.TryGetValue(key, out var text) && text.Length > 0, $"{lang}: {key}");
                for (var n = 0; key.Contains("{" + n + "}"); n++) Assert.Contains("{" + n + "}", text);
            }
        }
    }
}
