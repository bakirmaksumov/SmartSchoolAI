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
    public List<AMathChapterCard> Chapters { get; init; } = new();
    public bool Preview { get; init; }
}

public class AMathChapterViewModel
{
    public AMathChapter Chapter { get; init; } = null!;
    public AMathProgressService.Snapshot Progress { get; init; } = null!;
    /// <summary>A teacher or administrator: the lesson works, nothing is saved.</summary>
    public bool Preview { get; init; }
    public Guid UserId { get; init; }
    public AMathSyllabusTopic? SyllabusTopic { get; init; }
}
