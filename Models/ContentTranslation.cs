namespace SmartSchoolAI.Models;

/// <summary>
/// One piece of content (a question, an exercise, a feedback text) translated by the AI into Uzbek or Russian, kept so
/// the same text is translated once and every student sees the same wording. Found by the language and the SHA-256 of
/// the English text; a changed text has a new hash and is translated again.
/// </summary>
public class ContentTranslation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>"uz" or "ru".</summary>
    public string Language { get; set; } = "";
    /// <summary>SHA-256 (hex) of the English text.</summary>
    public string SourceHash { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
