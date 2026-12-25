namespace SmartSchoolAI.Services.I18n;

/// <summary>
/// What an AI that talks to the student directly (the tutor) is told about the language: reply in the student's
/// language, keep the maths as it is, and use the school textbooks' terms (<see cref="MathGlossary"/>) for the
/// terms in the conversation. Nothing for English, so English conversations are exactly as before.
/// </summary>
public static class AiLanguage
{
    public static string? Instruction(string language, MathGlossary glossary, IEnumerable<string?> conversation)
    {
        if (language is not (UiText.Uzbek or UiText.Russian)) return null;
        var name = language == UiText.Russian ? "Russian" : "Uzbek in the Latin script (o‘ and g‘ written with ‘)";
        var terms = glossary.In(conversation.Where(t => !string.IsNullOrWhiteSpace(t))!.Cast<string>());
        var list = terms.Count == 0 ? "" :
            "\nUse these terms, as in the school textbooks of Uzbekistan (English = " + (language == UiText.Russian ? "Russian" : "Uzbek") + "):\n" +
            string.Join("\n", terms.Take(40).Select(t => $"{t.En} = {t.In(language)}"));
        return $"""
                LANGUAGE: the student reads {name}. Write every reply in {name}, whatever language the question or the
                earlier messages are in. Keep all mathematics (LaTeX, numbers, variable names) exactly as it is.{list}
                """;
    }
}
