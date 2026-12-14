using System.Globalization;
using System.Text.Json;

namespace SmartSchoolAI.Services.I18n;

/// <summary>
/// The interface in English, Uzbek (Latin) and Russian. Pages are written in English; every English text shown to
/// people is looked up in <c>Data/I18n/{uz,ru}.json</c> (English text → translation, checked by a person). A text
/// with no translation yet is shown in English, so a missing entry never breaks a page.
///
/// The language of a request is set by <see cref="SmartSchoolAI.Middleware.LanguageMiddleware"/> as the current UI
/// culture (only the UI culture: numbers and dates keep their invariant format, so "0.5" stays "0.5" in every
/// language and nothing a student types is read differently).
/// </summary>
public sealed class UiText
{
    public const string English = "en", Uzbek = "uz", Russian = "ru";
    public const string CookieName = "lang";

    /// <summary>The languages offered, in menu order: code, own name, short label.</summary>
    public static readonly IReadOnlyList<(string Code, string Name, string Short)> Languages = new[]
    {
        (English, "English", "EN"),
        (Uzbek, "O‘zbekcha", "UZ"),
        (Russian, "Русский", "RU"),
    };

    public static bool IsSupported(string? code) => code is English or Uzbek or Russian;

    /// <summary>The culture used for a language code ("uz" is Uzbek in the Latin script).</summary>
    public static CultureInfo Culture(string code) => code switch
    {
        Uzbek => new CultureInfo("uz-Latn-UZ"),
        Russian => new CultureInfo("ru-RU"),
        _ => new CultureInfo("en-GB"),
    };

    /// <summary>The language of the current request (from the UI culture), "en" when none of ours.</summary>
    public static string Current
    {
        get
        {
            var code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return IsSupported(code) ? code : English;
        }
    }

    /// <summary>The culture dates are written in: invariant in English (as before), the language's own culture
    /// otherwise, so "03 Dec" reads "03 dek" / "03 дек.". Only for showing dates, never for reading input.</summary>
    public static CultureInfo DateCulture => Current == English ? CultureInfo.InvariantCulture : CultureInfo.CurrentUICulture;

    /// <summary>The app's dictionaries, for texts built in code (services, controllers) where nothing is injected.
    /// Set by the app's own instance; until then (unit tests) <see cref="L"/> gives the English text.</summary>
    public static UiText? Shared { get; private set; }

    /// <summary>A text built in code, in the language of the current request, with its {0}, {1} … filled in.</summary>
    public static string L(string english, params object?[] args)
    {
        var text = Shared?.Get(Current, english) ?? english;
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    private static readonly System.Text.RegularExpressions.Regex ScoreLine = new(
        @"^(\d+) of (\d+) questions correct(?: · ([\d.]+) of ([\d.]+) marks)?\.$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The score line the marking stores with a result (GradingService.RecomputeResultScore), stored in
    /// English, in the language of the current request; any other text is given back as it is.</summary>
    public static string? ScoreSummary(string? text)
    {
        if (text is null) return null;
        var m = ScoreLine.Match(text.Trim());
        if (!m.Success) return text;
        return m.Groups[3].Success
            ? L("{0} of {1} questions correct · {2} of {3} marks.", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value)
            : L("{0} of {1} questions correct.", m.Groups[1].Value, m.Groups[2].Value);
    }

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _byLanguage = new();

    public UiText(IWebHostEnvironment env) : this(Path.Combine(env.ContentRootPath, "Data", "I18n")) => Shared = this;

    public UiText(string folder)
    {
        foreach (var code in new[] { Uzbek, Russian })
        {
            var file = Path.Combine(folder, code + ".json");
            _byLanguage[code] = File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file),
                      new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                  ?? new Dictionary<string, string>()
                : new Dictionary<string, string>();
        }
    }

    /// <summary>The text in the given language; the English text itself when there is no translation.</summary>
    public string Get(string language, string english)
    {
        if (string.IsNullOrEmpty(english) || language == English) return english;
        return _byLanguage.TryGetValue(language, out var d) && d.TryGetValue(english, out var t) && !string.IsNullOrWhiteSpace(t)
            ? t : english;
    }

    /// <summary>The text in the language of the current request.</summary>
    public string this[string english] => Get(Current, english);

    /// <summary>The text in the language of the current request with its {0}, {1} … filled in. The translation keeps
    /// the same placeholders, in whatever order the language needs.</summary>
    public string this[string english, params object?[] args] =>
        string.Format(CultureInfo.InvariantCulture, Get(Current, english), args);

    /// <summary>Every translation of a language, for the page scripts (window.I18N).</summary>
    public IReadOnlyDictionary<string, string> All(string language) =>
        _byLanguage.TryGetValue(language, out var d) ? d : new Dictionary<string, string>();
}
