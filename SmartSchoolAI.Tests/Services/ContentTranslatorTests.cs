using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSchoolAI.Models.Dtos;
using SmartSchoolAI.Services;
using SmartSchoolAI.Services.I18n;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

public class ContentTranslatorTests : IDisposable
{
    private readonly FileDb _files = new();
    private readonly FakeOpenRouter _ai = new();
    private static readonly IConfiguration Config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["OpenRouter:ApiKey"] = "test" }).Build();

    public void Dispose() => _files.Dispose();

    private static string GlossaryFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Data", "I18n", "math-glossary.json");
    }

    private ContentTranslator Translator() =>
        new(_files.NewContext(),
            new OpenRouterClient(Config, _ai, new AiUsageRecorder(_files.NewContext), NullLogger<OpenRouterClient>.Instance),
            new MathGlossary(GlossaryFile()), Config, NullLogger<ContentTranslator>.Instance);

    /// <summary>Answers like the model: each text prefixed with the language, in order.</summary>
    private void ReplyWithPrefix(string prefix) => _ai.Reply = r =>
    {
        var json = r.Text[(r.Text.IndexOf("TEXTS (JSON):\n", StringComparison.Ordinal) + "TEXTS (JSON):\n".Length)..];
        var texts = JsonDocument.Parse(json).RootElement.GetProperty("texts").EnumerateArray().Select(x => prefix + x.GetString()).ToList();
        return JsonSerializer.Serialize(new { t = texts });
    };

    [Fact]
    public void The_glossary_finds_the_terms_of_a_text_longest_first()
    {
        var g = new MathGlossary(GlossaryFile());
        var found = g.In(new[] { "Find the standard deviation and the interquartile range. Draw box-and-whisker diagrams." })
                     .Select(t => t.En).ToList();
        Assert.Contains("standard deviation", found);
        Assert.Contains("interquartile range", found);
        Assert.Contains("box-and-whisker diagram", found);       // plural and hyphens
        Assert.DoesNotContain("mean", found);                    // not in the text
        Assert.Equal(found.OrderByDescending(x => x.Length), found);
        Assert.Equal("standart chetlanish", g.Terms.First(t => t.En == "standard deviation").Uz);
    }

    [Fact]
    public void The_tutor_is_told_the_students_language_and_the_textbooks_terms()
    {
        var g = new MathGlossary(GlossaryFile());
        var conversation = new[] { "Find the stationary point of $y = x^2 - 4x$.", null };
        Assert.Null(AiLanguage.Instruction("en", g, conversation));                 // English: nothing changes

        var ru = AiLanguage.Instruction("ru", g, conversation)!;
        Assert.Contains("Write every reply in Russian", ru);
        Assert.Contains("stationary point = " + g.Terms.First(t => t.En == "stationary point").Ru, ru);

        var uz = AiLanguage.Instruction("uz", g, conversation)!;
        Assert.Contains("Uzbek in the Latin script", uz);
        Assert.Contains("stationary point = statsionar (kritik) nuqta", uz);
    }

    [Theory]
    [InlineData("Solve $x^2 = 4$.", true)]
    [InlineData("$x^2 + 3x = 0$", false)]
    [InlineData("12.5", false)]
    [InlineData("  ", false)]
    public void Only_texts_with_words_are_translated(string text, bool expected) =>
        Assert.Equal(expected, ContentTranslator.HasWords(text));

    [Fact]
    public async Task A_text_is_translated_once_with_its_glossary_terms_and_then_read_from_the_database()
    {
        ReplyWithPrefix("[ru] ");
        var first = await Translator().TranslateAsync(new[] { "Find the mean.", "$x = 2$", "Find the mean." }, "ru");
        Assert.Equal("[ru] Find the mean.", first["Find the mean."]);
        Assert.Equal("$x = 2$", first["$x = 2$"]);              // maths only: not sent
        var request = Assert.Single(_ai.All);
        Assert.Contains("mean = среднее значение", request.Text);

        var again = await Translator().TranslateAsync(new[] { "Find the mean." }, "ru");
        Assert.Equal("[ru] Find the mean.", again["Find the mean."]);
        Assert.Single(_ai.All);                                   // from the database, no second call
    }

    [Fact]
    public async Task English_is_shown_when_the_AI_fails_or_answers_badly_and_nothing_is_kept()
    {
        _ai.Fail = _ => System.Net.HttpStatusCode.ServiceUnavailable;
        Assert.Equal("Find the mean.", await Translator().TranslateAsync("Find the mean.", "uz"));

        _ai.Fail = _ => null;
        _ai.Reply = _ => """{"t":["one","two"]}""";             // two answers for one text
        Assert.Equal("Find the mean.", await Translator().TranslateAsync("Find the mean.", "uz"));
        await using var db = _files.NewContext();
        Assert.Empty(db.ContentTranslations);
    }

    [Fact]
    public async Task Past_paper_questions_and_English_pages_are_not_translated()
    {
        ReplyWithPrefix("[uz] ");
        var questions = new List<QuestionDto>
        {
            new() { Id = "a", Title = "Expand the brackets.", Explanation = "Multiply each term." },
            new() { Id = "g", Title = "The diagram shows a circle.", SourceGroup = "9709:abc#4" },        // a paper's shared question
            new() { Id = "b", Title = "Find the radius.", GroupId = "g" },                               // its part (saved before the flag)
            new() { Id = "c", Title = "Find the gradient.", PastPaper = true },
            new() { Id = "d", Title = "Find the mean.", SourceGroup = "library:123" },                    // a teacher's own question
        };
        var shown = await Translator().ForQuestionsAsync(questions, "uz");
        Assert.Equal(new[] { 0, 4 }, shown.Keys.OrderBy(i => i));
        Assert.Equal("[uz] Expand the brackets.", shown[0].Title);
        Assert.Equal("[uz] Multiply each term.", shown[0].Explanation);
        Assert.DoesNotContain(_ai.All, r => r.Text.Contains("circle") || r.Text.Contains("radius") || r.Text.Contains("gradient"));

        Assert.Empty(await Translator().ForQuestionsAsync(questions, "en"));
    }
}
