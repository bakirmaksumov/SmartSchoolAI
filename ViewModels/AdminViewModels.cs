using SmartSchoolAI.Models;
using SmartSchoolAI.Services;

namespace SmartSchoolAI.ViewModels;

/// <summary>The administrator's list of submissions (what the Overview cards and chart open).</summary>
public class AdminSubmissionsViewModel
{
    public List<AdminInsights.SubmissionRow> Rows { get; init; } = new();
    public PageInfo Page { get; init; } = new();
    public List<Class> Classes { get; init; } = new();
    public string? From { get; init; }
    public string? To { get; init; }
    public Guid? ClassId { get; init; }
    public Guid? AssignmentId { get; init; }
    public Guid? StudentId { get; init; }
    public Guid? TeacherId { get; init; }
    public string? State { get; init; }
    /// <summary>What the filters mean, in words ("Awaiting teacher review · 9A · from 24 Nov").</summary>
    public string Describe { get; init; } = "";
}

public sealed record AdminUserRow(Guid Id, string Name, string Email, string Role, bool IsActive, bool MustChangePassword,
    DateTime? LastLoginAt, DateTime CreatedAt, List<string> Classes);

public class AdminUsersViewModel
{
    public List<AdminUserRow> Rows { get; init; } = new();
    public PageInfo Page { get; init; } = new();
    public List<Class> Classes { get; init; } = new();
    public string? Q { get; init; }
    public string? Role { get; init; }
    public Guid? ClassId { get; init; }
    public string? Status { get; init; }
    public string? ActiveIn { get; init; }
    public string? ActiveInLabel { get; init; }
    public Dictionary<string, int> RoleCounts { get; init; } = new();
}

public sealed record AdminClassLink(Guid Id, string Name, string Teacher, bool Archived, string Role);

public sealed record AdminAttemptRow(Guid ResultId, int Attempt, bool Submitted, DateTime? SubmittedAt, DateTime StartedAt, int Score,
    string? State, bool VisibleToStudent);

public sealed record AdminWorkRow(Guid AssignmentId, string Title, string ClassName, AssignmentStatus Status, DateTime? Due, bool PersonalDue,
    DateTime AssignedAt, List<AdminAttemptRow> Attempts);

public sealed record AdminAuditRow(DateTime At, string Action, string Actor, string? Detail);

public class AdminAccountViewModel
{
    public User Account { get; init; } = null!;
    public string Tab { get; init; } = "overview";
    public bool IsSelf { get; init; }
    public bool IsLastActiveAdmin { get; init; }
    public List<AdminClassLink> Classes { get; init; } = new();
    public List<AdminWorkRow> Work { get; init; } = new();
    public AdminInsights.Feed? Activity { get; init; }
    public PageInfo? ActivityPage { get; init; }
    public List<AdminAuditRow> Audit { get; init; } = new();
    public int AssignmentsGiven { get; init; }
    public int Submitted { get; init; }
    public int AwaitingReview { get; init; }
    public int TeacherReviewQueue { get; init; }
    public int TeacherAssignments { get; init; }
}

public sealed record AdminClassRow(Guid Id, string Name, string Subject, string AcademicYear, bool Archived, Guid TeacherId, string Teacher,
    List<(Guid Id, string Name)> CoTeachers, int Students, int Assignments, int Submissions30d, int AwaitingReview);

public class AdminClassesViewModel
{
    public List<AdminClassRow> Rows { get; init; } = new();
    public PageInfo Page { get; init; } = new();
    public string? Q { get; init; }
    public string Status { get; init; } = "active";
}

public class AdminActivityViewModel
{
    public AdminInsights.Feed Feed { get; init; } = null!;
    public PageInfo Page { get; init; } = new();
    public List<Class> Classes { get; init; } = new();
    public List<(Guid Id, string Title)> Assignments { get; init; } = new();
    public Guid? StudentId { get; init; }
    public string? StudentName { get; init; }
    public Guid? ClassId { get; init; }
    public Guid? AssignmentId { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Action { get; init; }
    public string? Outcome { get; init; }
}

public class AdminReportsViewModel
{
    public AdminInsights.Scope Scope { get; init; } = null!;
    public List<AdminInsights.ClassReport> Classes { get; init; } = new();
    public List<Class> ClassOptions { get; init; } = new();
    public Dictionary<string, int> Totals { get; init; } = new();
    public int Given => Totals.Values.Sum();
}

public sealed record AdminAiStage(string Stage, int Calls, int Failed, decimal Cost, int AvgMs);
public sealed record AdminAiFailure(DateTime At, string Stage, string Model, string Failure, Guid Reference, string? GenerationId);
public sealed record AdminImportRow(Guid Id, string Label, string Owner, string Stage, string State, string? Error, DateTime At);

public class AdminSystemViewModel
{
    public AdminInsights.Scope Scope { get; init; } = null!;
    public bool DatabaseReady { get; init; }
    public int PendingMigrations { get; init; }
    public string? LastMigration { get; init; }
    public string AppVersion { get; init; } = "";
    public DateTime? BuiltAt { get; init; }
    public string TimeZone { get; init; } = "";
    public int MarkingRunning { get; init; }
    public List<AdminInsights.SubmissionRow> MarkingFailed { get; init; } = new();
    public int MarkingFailedTotal { get; init; }
    public List<ActivityLog.Entry> LoggedFailures { get; init; } = new();
    public int AiCalls { get; init; }
    public int AiFailed { get; init; }
    public decimal AiCost { get; init; }
    public List<AdminAiStage> AiStages { get; init; } = new();
    public List<AdminAiFailure> AiFailures { get; init; } = new();
    public Dictionary<string, int> ImportCounts { get; init; } = new();
    public List<AdminImportRow> Imports { get; init; } = new();
    public int SyllabusVersions { get; init; }
    public int SyllabusPublished { get; init; }
}
