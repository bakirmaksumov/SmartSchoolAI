namespace SmartSchoolAI.Models;

/// <summary>
/// One student's progress through one A* Math chapter: where they are, what they have completed, and the lesson state
/// needed to carry on (answers typed, investigation positions, first attempts in the exit test). One row per student
/// and chapter. A self-check, not a grade: nothing here reaches StudentResults or the gradebook.
/// </summary>
public class AMathProgress
{
    public Guid     Id         { get; set; } = Guid.NewGuid();
    public Guid     StudentId  { get; set; }
    /// <summary>Stable chapter key, e.g. "pm1-quadratics".</summary>
    public string   ChapterKey { get; set; } = string.Empty;
    /// <summary>Stable key of the slide the student was last on, e.g. "u1-lab" (not its number).</summary>
    public string?  LastSlide  { get; set; }
    /// <summary>JSON array of completed activity keys ("q:p-0-1", "lab:garden"). Only ever grows.</summary>
    public string   Completed  { get; set; } = "[]";
    /// <summary>The lesson state as the page needs it to continue, normalised by the server (JSON, size-capped).</summary>
    public string   State      { get; set; } = "{}";
    /// <summary>The page load that saved last and its save number: a delayed save from the same page never overwrites a newer one.</summary>
    public Guid?    SessionId  { get; set; }
    public long     Sequence   { get; set; }
    public DateTime CreatedAt  { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt  { get; set; } = DateTime.UtcNow;

    public User Student { get; set; } = null!;
}
