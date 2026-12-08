using System.Text.Json.Nodes;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.AMath;

namespace SmartSchoolAI.ViewModels;

/// <summary>The chapter's place in the Cambridge syllabus library (topic id, not a slide).</summary>
public sealed record AMathSyllabusTopic(Guid TopicId, string Code, string Component, string Number, string Title, string Years);

public sealed record AMathChapterCard(AMathChapter Chapter, int Completed, int Total, AMathSlide? LastSlide, AMathSyllabusTopic? Syllabus)
{
    public bool Started => LastSlide is not null || Completed > 0;
}

public class AMathIndexViewModel
{
    public AMathCatalog Catalog { get; init; } = null!;
    public Dictionary<string, AMathChapterCard> Cards { get; init; } = new();
    public bool Preview { get; init; }
    /// <summary>Set when the page shows one book only (/AMath?book=pm1).</summary>
    public AMathBook? Book { get; init; }
}

public class AMathChapterViewModel
{
    public AMathChapter Chapter { get; init; } = null!;
    public AMathProgressService.Snapshot Progress { get; init; } = null!;
    /// <summary>A teacher or administrator: the lesson works, nothing is saved.</summary>
    public bool Preview { get; init; }
    public Guid UserId { get; init; }
    public AMathSyllabusTopic? SyllabusTopic { get; init; }
    /// <summary>The exit test for the page: questions without keys, the draft, the attempts (what may be shown of each).</summary>
    public JsonObject? Exit { get; init; }
}

/// <summary>A coursebook exercise for practice (no keys in it), with the chapter's other exercises for the tabs.</summary>
public class AMathExerciseViewModel
{
    public AMathChapter Chapter { get; init; } = null!;
    public AMathExercise Exercise { get; init; } = null!;
    public bool Preview { get; init; }
    /// <summary>The teacher's classes, for "Set as homework"; empty for students and administrators.</summary>
    public IReadOnlyList<AMathClassOption> Classes { get; init; } = Array.Empty<AMathClassOption>();
    /// <summary>The student's practice on each exercise of the chapter, by exercise id; empty for teachers.</summary>
    public IReadOnlyDictionary<string, ExercisePractice> Practice { get; init; } = new Dictionary<string, ExercisePractice>();
}

public sealed record AMathClassOption(Guid Id, string Name);

public sealed record AMathReviewRow(Guid Id, string Chapter, string Book, int Number, bool NeedsReview, AMathAttemptStatus Status,
    decimal Score, decimal MaxScore, DateTime? SubmittedAt, string Student, string Email);

public class AMathReviewListViewModel
{
    public List<AMathReviewRow> Rows { get; init; } = new();
    public string Show { get; init; } = "waiting";
}

public class AMathReviewViewModel
{
    public AMathExitAttempt Attempt { get; init; } = null!;
    public AMathChapter Chapter { get; init; } = null!;
    public bool SameVersion { get; init; }
    public string TestJson { get; init; } = "{}";
    public string ResultsJson { get; init; } = "{}";
    public string AnswersJson { get; init; } = "{}";
}

public sealed record AMathProgressStudent(Guid Id, string Name, string Email);

/// <summary>The teacher's class progress page: the class's practice on the coursebook exercises of one book.</summary>
public class AMathClassProgressViewModel
{
    public IReadOnlyList<AMathClassOption> Classes { get; init; } = Array.Empty<AMathClassOption>();
    public AMathClassOption? Class { get; init; }
    public IReadOnlyList<AMathBook> Books { get; init; } = Array.Empty<AMathBook>();
    public AMathBook? Book { get; init; }
    public IReadOnlyList<AMathProgressStudent> Students { get; init; } = Array.Empty<AMathProgressStudent>();
    /// <summary>Student → "chapterKey/exerciseId" → practice.</summary>
    public IReadOnlyDictionary<Guid, Dictionary<string, ExercisePractice>> Practice { get; init; } = new Dictionary<Guid, Dictionary<string, ExercisePractice>>();

    public ExercisePractice Of(Guid student, AMathChapter chapter, AMathExercise exercise) =>
        Practice.GetValueOrDefault(student)?.GetValueOrDefault($"{chapter.Key}/{exercise.Id}") ?? ExercisePractice.None;
}
