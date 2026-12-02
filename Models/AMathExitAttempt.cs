namespace SmartSchoolAI.Models;

public enum AMathAttemptStatus
{
    /// <summary>Being answered; saved as the student works (one draft per student and chapter).</summary>
    Draft = 0,
    /// <summary>Handed in. Marked automatically where it could be; parts that need a teacher wait for review.</summary>
    Submitted = 1,
    /// <summary>A teacher has marked the parts that needed review.</summary>
    Reviewed = 2
}

/// <summary>
/// One attempt at a chapter's exit test (Cambridge Mathematics 9709 · A* Math). Kept with the version of the questions it
/// answered, so an attempt made before a test changed is still shown with the questions it was given. A self-check, not a
/// grade: nothing here reaches StudentResults or the gradebook.
/// </summary>
public class AMathExitAttempt
{
    public Guid     Id           { get; set; } = Guid.NewGuid();
    public Guid     StudentId    { get; set; }
    public string   ChapterKey   { get; set; } = string.Empty;
    /// <summary>The version of the exit test questions this attempt answered.</summary>
    public int      TestVersion  { get; set; }
    /// <summary>1, 2, … among this student's handed-in attempts at this chapter (0 while a draft).</summary>
    public int      Number       { get; set; }
    public AMathAttemptStatus Status { get; set; }
    /// <summary>The student's answers by part and input (JSON); a drawing is its list of objects in graph coordinates.</summary>
    public string   Answers      { get; set; } = "{}";
    /// <summary>Per part: correct / incorrect / blank / review, marks and the teacher's marks once reviewed (JSON).</summary>
    public string   Results      { get; set; } = "{}";
    public decimal  Score        { get; set; }
    public decimal  MaxScore     { get; set; }
    public bool     NeedsReview  { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ReviewedAt  { get; set; }
    public Guid?    ReviewedById { get; set; }
    public DateTime CreatedAt    { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt    { get; set; } = DateTime.UtcNow;

    public User Student { get; set; } = null!;
}
