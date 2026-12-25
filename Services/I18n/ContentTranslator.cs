using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services.I18n;

/// <summary>
/// Translates content (questions, exercises, feedback) into Uzbek or Russian with the AI, using the course's maths
/// glossary, and keeps every translation (<see cref="ContentTranslation"/>) so a text is translated once. Past-paper
/// questions are never given to it: they stay in English as printed.
///
/// It never breaks a page: when the AI is not available or its answer is unusable, the English text is returned.
/// </summary>
public class ContentTranslator
{
    private const int BatchSize = 25;
    private readonly AppDbContext _db;
    private readonly OpenRouterClient _ai;
    private readonly MathGlossary _glossary;
    private readonly IConfiguration _config;
    private readonly ILogger<ContentTranslator> _logger;

    public ContentTranslator(AppDbContext db, OpenRouterClient ai, MathGlossary glossary, IConfiguration config, ILogger<ContentTranslator> logger)
    {
        _db = db; _ai = ai; _glossary = glossary; _config = config; _logger = logger;
    }

    private string Model =>
        _config["OpenRouter:TranslationModel"] is { Length: > 0 } m ? m
        : _config["OpenRouter:Model"] is { Length: > 0 } p ? p : "openai/gpt-4o";

    public static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Whether a text has words to translate (not only numbers, maths or blanks).</summary>
    public static bool HasWords(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && System.Text.RegularExpressions.Regex.IsMatch(
               System.Text.RegularExpressions.Regex.Replace(text, @"\$\$[\s\S]*?\$\$|\$[^$]*\$|\\[A-Za-z]+", " "), @"\p{L}{2,}");

    /// <summary>The texts in the language: English text → translation. Texts with no words, and every text when the
    /// language is English, map to themselves.</summary>
    public async Task<IReadOnlyDictionary<string, string>> TranslateAsync(IEnumerable<string?> texts, string language, CancellationToken ct = default)
    {
        var distinct = texts.Where(t => !string.IsNullOrEmpty(t)).Select(t => t!).Distinct().ToList();
        var result = distinct.ToDictionary(t => t, t => t);
        if (language is not (UiText.Uzbek or UiText.Russian)) return result;

        var wanted = distinct.Where(HasWords).ToList();
        if (wanted.Count == 0) return result;

        var hashes = wanted.ToDictionary(t => t, Hash);
        var hashList = hashes.Values.Distinct().ToList();
        var stored = await _db.ContentTranslations.AsNoTracking()
            .Where(x => x.Language == language && hashList.Contains(x.SourceHash))
            .ToDictionaryAsync(x => x.SourceHash, x => x.Text, ct);

        var missing = new List<string>();
        foreach (var t in wanted)
            if (stored.TryGetValue(hashes[t], out var tr)) result[t] = tr; else missing.Add(t);

        foreach (var batch in missing.Chunk(BatchSize))
        {
            IReadOnlyList<string>? translated = null;
            try { translated = await AskAsync(batch, language, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Content translation into {Language} failed for {Count} texts; English is shown.", language, batch.Length);
            }
            if (translated is null) continue;

            for (var i = 0; i < batch.Length; i++)
            {
                var text = translated[i];
                if (string.IsNullOrWhiteSpace(text)) continue;
                result[batch[i]] = text;
                _db.ContentTranslations.Add(new ContentTranslation { Language = language, SourceHash = hashes[batch[i]], Text = text });
            }
            try { await _db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                // The same text translated by another request at the same moment: theirs is kept, ours is shown once.
                foreach (var e in _db.ChangeTracker.Entries<ContentTranslation>().ToList()) e.State = EntityState.Detached;
            }
        }
        return result;
    }

    /// <summary>
    /// The texts of an assignment's questions shown to a student, in the language: question index → translated title
    /// and solution text. Past-paper questions are left out (they stay in English as printed), and so is anything the
    /// marking compares (answer keys, choice options).
    /// </summary>
    public async Task<IReadOnlyDictionary<int, (string? Title, string? Explanation)>> ForQuestionsAsync(
        IReadOnlyList<SmartSchoolAI.Models.Dtos.QuestionDto> questions, string language, CancellationToken ct = default)
    {
        var shown = new Dictionary<int, (string? Title, string? Explanation)>();
        if (language is not (UiText.Uzbek or UiText.Russian)) return shown;
        var own = Enumerable.Range(0, questions.Count)
            .Where(i => !SmartSchoolAI.Models.Dtos.QuestionDto.IsPastPaper(questions, questions[i])).ToList();
        var map = await TranslateAsync(own.SelectMany(i => new[] { questions[i].Title, questions[i].Explanation }), language, ct);
        foreach (var i in own)
        {
            string? T(string? s) => s is not null && map.TryGetValue(s, out var t) && t != s ? t : null;
            var (title, explanation) = (T(questions[i].Title), T(questions[i].Explanation));
            if (title is not null || explanation is not null) shown[i] = (title, explanation);
        }
        return shown;
    }

    /// <summary>One text in the language (English when it cannot be translated).</summary>
    public async Task<string> TranslateAsync(string text, string language, CancellationToken ct = default) =>
        (await TranslateAsync(new[] { text }, language, ct)).GetValueOrDefault(text, text);

    internal const string Prompt = """
        You are a translator of mathematics teaching materials (Cambridge International AS & A Level Mathematics 9709)
        for school students in Uzbekistan. Translate each English text into the target language.

        Rules:
        - Use the GLOSSARY for every term it lists, exactly as given (the standard terms of Uzbek and Russian school
          mathematics). For other terms use the usual terms of school mathematics textbooks of Uzbekistan.
        - Keep all mathematics unchanged: everything between $…$ or $$…$$, LaTeX commands, numbers, variable names,
          units, labels like (a), (b)(i), [4], answer formats and line breaks. Never translate inside maths.
        - Keep markdown (**bold**, lists) and the meaning, tone and instructions exactly; add nothing, explain nothing.
        - Uzbek: the Latin alphabet, with o‘ and g‘ written with ‘ (U+2018). Russian: standard school terminology.

        Return JSON only: {"t": ["translation of text 1", "translation of text 2", …]} — one string per text, same order.
        """;

    private async Task<IReadOnlyList<string>?> AskAsync(IReadOnlyList<string> texts, string language, CancellationToken ct)
    {
        var name = language == UiText.Russian ? "Russian" : "Uzbek (Latin script)";
        var terms = _glossary.In(texts);
        var glossary = terms.Count == 0 ? "(none)" : string.Join("\n", terms.Select(t => $"{t.En} = {t.In(language)}"));
        var input = JsonSerializer.Serialize(new { texts }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        var reply = await _ai.CompleteAsync(Model, new object[]
            {
                new { role = "system", content = Prompt },
                new { role = "user", content = $"Target language: {name}\n\nGLOSSARY (English = {name}):\n{glossary}\n\nTEXTS (JSON):\n{input}" },
            },
            new AiCallContext("content-translation", CacheKey: $"{language}:{Hash(input)[..16]}"), temperature: 0.1,
            timeout: TimeSpan.FromSeconds(90), cancellationToken: ct);

        using var doc = JsonDocument.Parse(OpenRouterClient.CleanJson(reply.Content));
        if (!doc.RootElement.TryGetProperty("t", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() != texts.Count)
        {
            _logger.LogWarning("Content translation returned an unusable answer for {Count} texts.", texts.Count);
            return null;
        }
        return arr.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").ToList();
    }
}
