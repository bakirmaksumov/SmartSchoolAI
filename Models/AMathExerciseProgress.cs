namespace SmartSchoolAI.Models;

/// <summary>
/// One student's practice on one coursebook exercise ("4B" of a chapter): the parts they checked and the parts they got
/// right. Written when a student presses Check; one row per student, chapter and exercise. A record of practice for the
/// student and their teachers, not a grade: nothing here reaches StudentResults or the gradebook.
/// </summary>
public class AMathExerciseProgress
{
    public Guid     Id         { get; set; } = Guid.NewGuid();
    public Guid     StudentId  { get; set; }
    /// <summary>Stable chapter key, e.g. "ps1-probability".</summary>
    public string   ChapterKey { get; set; } = string.Empty;
    /// <summary>The exercise as the book numbers it, e.g. "4B".</summary>
    public string   ExerciseId { get; set; } = string.Empty;
    /// <summary>JSON array of the part ids answered right at least once ("q3a"). Only ever grows.</summary>
    public string   Solved     { get; set; } = "[]";
    /// <summary>JSON array of the part ids checked at least once, right or wrong.</summary>
    public string   Tried      { get; set; } = "[]";
    public DateTime CreatedAt  { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt  { get; set; } = DateTime.UtcNow;

    public User Student { get; set; } = null!;
}
