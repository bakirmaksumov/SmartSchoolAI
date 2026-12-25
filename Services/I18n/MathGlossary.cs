using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartSchoolAI.Services.I18n;

/// <summary>
/// The mathematical terms of the course in English, Uzbek and Russian (<c>Data/I18n/math-glossary.json</c>). When a
/// text is translated, the terms it contains are given to the AI so each term is always translated the same way.
/// </summary>
public sealed class MathGlossary
{
    public sealed record Term(string Topic, string En, string Uz, string Ru)
    {
        public string In(string language) => language == UiText.Russian ? Ru : Uz;
    }

    private sealed class File { public List<Term> Terms { get; set; } = new(); }

    public IReadOnlyList<Term> Terms { get; }
    private readonly List<(Term Term, Regex Pattern)> _patterns;

    public MathGlossary(IWebHostEnvironment env) : this(Path.Combine(env.ContentRootPath, "Data", "I18n", "math-glossary.json")) { }

    public MathGlossary(string file)
    {
        Terms = System.IO.File.Exists(file)
            ? JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Terms ?? new()
            : new List<Term>();
        // "tangent (to a curve)" is found as "tangent"; a term matches whole words, any case, simple plurals too.
        _patterns = Terms
            .Select(t => (t, Regex.Replace(t.En, @"\s*\(.*?\)", "").Trim()))
            .Where(x => x.Item2.Length > 1)
            .Select(x => (x.t, new Regex(@"(?<![\p{L}])" + Regex.Escape(x.Item2).Replace(@"\ ", @"[\s-]+") + @"(s|es)?(?![\p{L}])",
                                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            .ToList();
    }

    /// <summary>The terms that occur in the texts, longest first ("standard normal distribution" before "normal").</summary>
    public IReadOnlyList<Term> In(IEnumerable<string> texts)
    {
        var all = string.Join("\n", texts);
        return _patterns.Where(p => p.Pattern.IsMatch(all)).Select(p => p.Term)
            .DistinctBy(t => t.En).OrderByDescending(t => t.En.Length).ToList();
    }
}
