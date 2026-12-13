using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.I18n;

namespace SmartSchoolAI.Services;

/// <summary>
/// What the administrator's pages count and list — the whole school, not one teacher's classes. Every number has one
/// definition here, and the list a number links to is built from the same filter, so the two always agree.
///
///   Students         active student accounts (all classes), or the distinct students enrolled in the chosen class.
///                    Not limited by the period: it is the denominator of "Active students".
///   Active students  of those, the distinct students with a recorded learning action in the period: an attempt started
///                    or an answer saved, a hand-in, or an action in the attempt activity log. A sign-in alone is not one.
///   Submissions      handed-in attempts saved in the period (one row per attempt: a repeated request for the same
///                    "Submit" finds the same attempt, a new attempt is a new submission).
///   Needs review     handed-in attempts with an answer waiting for the teacher (<see cref="ReviewRules"/>), now — the
///                    review queue's own rule; not limited by the period.
/// Times are stored in UTC; days and labels are on the school's clock (<see cref="SchoolTime"/>).
/// </summary>
public class AdminInsights
{
    /// <summary>AI marking still running after this long is treated as failed (the sweep picks it up after a restart).</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(15);
    public const int PageSize = 25;
    public const int MaxPage = 400;

    private readonly AppDbContext _db;
    private readonly ActivityLogService _activity;

    public AdminInsights(AppDbContext db, ActivityLogService activity)
    {
        _db = db;
        _activity = activity;
    }

    // ── Scope: period and class ───────────────────────────────────────────────

    public static readonly (string Key, string Label, int Days)[] Periods =
    {
        ("today", "Today", 1), ("7d", "Last 7 days", 7), ("30d", "Last 30 days", 30), ("90d", "Last 90 days", 90), ("365d", "Last 12 months", 365)
    };

    public sealed record Scope(string Period, string PeriodLabel, Guid? ClassId, DateTime FromUtc, DateTime ToUtc, DateOnly FromDay, DateOnly ToDay)
    {
        /// <summary>e.g. "Last 7 days · 24 Nov – 30 Nov 2026 (Tashkent time)"</summary>
        public string Describe => $"{UiText.L(PeriodLabel)} · {FromDay.ToString("dd MMM", UiText.DateCulture)} – {ToDay.ToString("dd MMM yyyy", UiText.DateCulture)} ({SchoolTime.Label})";
    }

    /// <summary>The period as whole school days ending today (school clock), and the class, from the page's filters.</summary>
    public static Scope ResolveScope(string? period, Guid? classId, DateTime nowUtc)
    {
        var p = Periods.FirstOrDefault(x => x.Key == period);
        if (p.Key is null) p = Periods[1];
        var today = DateOnly.FromDateTime(SchoolTime.ToSchool(nowUtc));
        var from = today.AddDays(-(p.Days - 1));
        return new Scope(p.Key, p.Label, classId, DayStartUtc(from), nowUtc, from, today);
    }

    /// <summary>The start of a school day, in UTC.</summary>
    public static DateTime DayStartUtc(DateOnly day) => SchoolTime.ToUtc(day.ToDateTime(TimeOnly.MinValue))!.Value;

    /// <summary>From / to dates typed in a filter (school days, inclusive), as a UTC range.</summary>
    public static (DateTime? From, DateTime? To) DayRange(DateOnly? from, DateOnly? to)
        => (from is { } f ? DayStartUtc(f) : null, to is { } t ? DayStartUtc(t.AddDays(1)) : null);

    // ── Where an attempt stands ───────────────────────────────────────────────

    /// <summary>Mutually exclusive states of a handed-in attempt, checked in this order.</summary>
    public static class States
    {
        public const string Marking = "marking", Failed = "failed", Review = "review", Teacher = "teacher", Ai = "ai";
        public static readonly string[] All = { Marking, Failed, Review, Teacher, Ai };

        public static string Label(string s) => UiText.L(s switch
        {
            Marking => "Being marked by AI", Failed => "AI marking did not finish", Review => "Awaiting teacher review",
            Teacher => "Marked · reviewed by teacher", Ai => "Marked by AI", _ => s
        });
        public static string Tone(string s) => s switch
        {
            Marking => "info", Failed => "danger", Review => "warning", _ => "success"
        };
    }

    // "An answer whose AI marking was cut short" below is GradingService.IsUnfinished, written so the database can run it.
    public static Expression<Func<StudentResult, bool>> InState(string state, DateTime nowUtc)
    {
        var stuck = nowUtc - StuckAfter;
        return state switch
        {
            States.Marking => r => r.IsSubmitted && r.GradingPending && r.SubmittedAt >= stuck,
            States.Failed  => r => r.IsSubmitted && ((r.GradingPending && r.SubmittedAt < stuck)
                                   || (!r.GradingPending && r.StudentAnswers.Any(a => !a.TeacherOverridden && a.GradingKey == null && a.GradingJson != null && a.GradingJson.Contains("\"unfinished\":true")))),
            States.Review  => r => r.IsSubmitted && !r.GradingPending
                                   && !r.StudentAnswers.Any(a => !a.TeacherOverridden && a.GradingKey == null && a.GradingJson != null && a.GradingJson.Contains("\"unfinished\":true"))
                                   && r.StudentAnswers.Any(a => a.NeedsReview),
            States.Teacher => r => r.IsSubmitted && !r.GradingPending && r.TeacherReviewedAt != null
                                   && !r.StudentAnswers.Any(a => a.NeedsReview || (!a.TeacherOverridden && a.GradingKey == null && a.GradingJson != null && a.GradingJson.Contains("\"unfinished\":true"))),
            States.Ai      => r => r.IsSubmitted && !r.GradingPending && r.TeacherReviewedAt == null
                                   && !r.StudentAnswers.Any(a => a.NeedsReview || (!a.TeacherOverridden && a.GradingKey == null && a.GradingJson != null && a.GradingJson.Contains("\"unfinished\":true"))),
            _ => r => r.IsSubmitted
        };
    }

    /// <summary>The same states for an attempt already loaded with its answers.</summary>
    public static string StateOf(StudentResult r, DateTime nowUtc)
    {
        var unfinished = r.StudentAnswers.Any(GradingService.IsUnfinished);
        if (r.GradingPending) return r.SubmittedAt >= nowUtc - StuckAfter ? States.Marking : States.Failed;
        if (unfinished) return States.Failed;
        if (r.StudentAnswers.Any(a => a.NeedsReview)) return States.Review;
        return r.TeacherReviewedAt is not null ? States.Teacher : States.Ai;
    }

    // ── Overview ──────────────────────────────────────────────────────────────

    public sealed record Metric(string Key, string Label, int Value, string Definition, string Url);
    public sealed record DayBar(DateOnly Day, int Count, string Url);
    public sealed record TeacherQueue(Guid TeacherId, string Name, string Email, int Count);

    public sealed class Overview
    {
        public Scope Scope { get; init; } = null!;
        public List<Metric> Metrics { get; init; } = new();
        public List<DayBar> Days { get; init; } = new();
        /// <summary>False when the scope has no handed-in work at all (any time): "no data", not "zero this period".</summary>
        public bool AnySubmissionsEver { get; init; }
        public List<TeacherQueue> ReviewByTeacher { get; init; } = new();
        public int ReviewTotal { get; init; }
        public int MarkingFailed { get; init; }
        public int MarkingRunning { get; init; }
        public int FailedImports { get; init; }
        public int AiFailures { get; init; }
        public List<FeedRow> Recent { get; init; } = new();
        public List<Class> Classes { get; init; } = new();
    }

    private IQueryable<StudentResult> ResultsIn(Guid? classId)
        => classId is { } c ? _db.StudentResults.Where(r => r.Assignment.ClassId == c) : _db.StudentResults;

    /// <summary>The students counted by "Students": active student accounts, or those enrolled in the class.</summary>
    public IQueryable<User> StudentsIn(Guid? classId)
    {
        var students = _db.Users.Where(u => u.Role.Name == Role.Student);
        return classId is { } c
            ? students.Where(u => _db.ClassStudents.Any(cs => cs.ClassId == c && cs.StudentId == u.Id))
            : students.Where(u => u.IsActive);
    }

    /// <summary>The students with a learning action between the two times (see the class summary for what counts).</summary>
    public async Task<HashSet<Guid>> ActiveStudentIdsAsync(Guid? classId, DateTime fromUtc, DateTime toUtc)
    {
        var results = ResultsIn(classId);
        var fromResults = await results
            .Where(r => (r.CreatedAt >= fromUtc && r.CreatedAt <= toUtc)
                     || (r.IsSubmitted && r.SubmittedAt >= fromUtc && r.SubmittedAt <= toUtc)
                     || r.StudentAnswers.Any(a => (a.CreatedAt >= fromUtc && a.CreatedAt <= toUtc) || (a.UpdatedAt >= fromUtc && a.UpdatedAt <= toUtc)))
            .Select(r => r.StudentId).Distinct().ToListAsync();
        var activity = _db.AttemptActivities.Where(a => a.OccurredAt >= fromUtc && a.OccurredAt <= toUtc);
        if (classId is { } c)
        {
            // The activity log keeps ids as 16-byte values: filter by the class's assignment ids, not a SQL join.
            var classWork = await _db.Assignments.Where(x => x.ClassId == c).Select(x => x.Id).ToListAsync();
            activity = activity.Where(a => classWork.Contains(a.AssignmentId));
        }
        var fromActivity = await activity.Select(a => a.StudentId).Distinct().ToListAsync();

        var ids = fromResults.Concat(fromActivity).ToHashSet();
        // Only the students "Students" counts, so the active number is always a part of it.
        var inScope = (await StudentsIn(classId).Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync()).ToHashSet();
        return inScope;
    }

    public async Task<Overview> OverviewAsync(string? period, Guid? classId, DateTime nowUtc)
    {
        var scope = ResolveScope(period, classId, nowUtc);
        string Q(string path, params (string K, string? V)[] extra)
        {
            var parts = new List<string> { $"period={scope.Period}" };
            if (classId is { } c) parts.Add($"classId={c}");
            parts.AddRange(extra.Where(e => !string.IsNullOrEmpty(e.V)).Select(e => $"{e.K}={Uri.EscapeDataString(e.V!)}"));
            return $"{path}?{string.Join("&", parts)}";
        }
        string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var students = await StudentsIn(classId).CountAsync();
        var active = (await ActiveStudentIdsAsync(classId, scope.FromUtc, scope.ToUtc)).Count;
        var submittedTimes = await ResultsIn(classId)
            .Where(r => r.IsSubmitted && r.SubmittedAt >= scope.FromUtc && r.SubmittedAt <= scope.ToUtc)
            .Select(r => r.SubmittedAt).ToListAsync();
        var needsReview = await ResultsIn(classId).Where(InState(States.Review, nowUtc)).CountAsync();

        var classScope = UiText.L(classId is null ? "all classes" : "this class");
        var metrics = new List<Metric>
        {
            new("students", UiText.L("Students"), students,
                UiText.L(classId is null ? "Active student accounts in the school. Not limited by the period." : "Distinct students enrolled in this class. Not limited by the period."),
                Q("/Admin/Users", ("role", "Student"))),
            new("active", UiText.L("Active students"), active,
                UiText.L("Of the students counted, those with a recorded learning action in the period ({0}): an attempt started or an answer saved, a hand-in, or an action in the activity log. A sign-in alone does not count.", classScope),
                Q("/Admin/Users", ("role", "Student"), ("activeIn", scope.Period))),
            new("submissions", UiText.L("Submissions"), submittedTimes.Count,
                UiText.L("Handed-in attempts saved in the period ({0}). Each attempt counts once.", classScope),
                Q("/Admin/Submissions", ("from", Day(scope.FromDay)), ("to", Day(scope.ToDay)))),
            new("review", UiText.L("Needs review"), needsReview,
                UiText.L("Handed-in attempts waiting for a teacher's review now ({0}), whatever the period.", classScope),
                Q("/Admin/Submissions", ("state", States.Review), ("period", "all")))
        };

        var byDay = submittedTimes.GroupBy(t => DateOnly.FromDateTime(SchoolTime.ToSchool(t))).ToDictionary(g => g.Key, g => g.Count());
        var days = new List<DayBar>();
        for (var d = scope.FromDay; d <= scope.ToDay; d = d.AddDays(1))
            days.Add(new DayBar(d, byDay.GetValueOrDefault(d), Q("/Admin/Submissions", ("from", Day(d)), ("to", Day(d)))));

        var reviewRows = await ResultsIn(classId).Where(InState(States.Review, nowUtc))
            .Select(r => new { r.Assignment.Class.TeacherId, r.Assignment.Class.Teacher.FullName, r.Assignment.Class.Teacher.Email })
            .ToListAsync();
        var byTeacher = reviewRows.GroupBy(r => (r.TeacherId, r.FullName, r.Email))
            .Select(g => new TeacherQueue(g.Key.TeacherId, g.Key.FullName, g.Key.Email, g.Count()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Name).ToList();

        var imports = await _db.CambridgeImports.CountAsync(i => i.PaperStage == ImportStage.Failed || i.MarkSchemeStage == ImportStage.Failed || i.TopicStage == ImportStage.Failed);
        var aiFailures = await _db.AiCallLogs.CountAsync(l => !l.Succeeded && l.CreatedAt >= scope.FromUtc && l.CreatedAt <= scope.ToUtc);

        return new Overview
        {
            Scope = scope, Metrics = metrics, Days = days,
            AnySubmissionsEver = await ResultsIn(classId).AnyAsync(r => r.IsSubmitted),
            ReviewByTeacher = byTeacher, ReviewTotal = needsReview,
            MarkingFailed = await ResultsIn(classId).Where(InState(States.Failed, nowUtc)).CountAsync(),
            MarkingRunning = await ResultsIn(classId).Where(InState(States.Marking, nowUtc)).CountAsync(),
            FailedImports = imports, AiFailures = aiFailures,
            Recent = (await FeedAsync(new FeedFilter { ClassId = classId }, 1, 8)).Rows,
            Classes = await ClassOptionsAsync()
        };
    }

    public Task<List<Class>> ClassOptionsAsync()
        => _db.Classes.AsNoTracking().OrderBy(c => c.IsArchived).ThenBy(c => c.Name).ToListAsync();

    // ── Submissions list (what the cards and the chart open) ──────────────────

    public sealed record SubmissionRow(Guid ResultId, DateTime SubmittedAt, Guid StudentId, string StudentName, string StudentEmail,
        Guid AssignmentId, string AssignmentTitle, Guid ClassId, string ClassName, Guid TeacherId, string TeacherName,
        int Attempt, int Score, string State, bool VisibleToStudent);

    public sealed class SubmissionFilter
    {
        public DateTime? FromUtc { get; init; }
        public DateTime? ToUtc { get; init; }
        public Guid? ClassId { get; init; }
        public Guid? AssignmentId { get; init; }
        public Guid? StudentId { get; init; }
        public Guid? TeacherId { get; init; }
        public string? State { get; init; }
    }

    public sealed record Page<T>(List<T> Rows, int Total, int PageNumber, int TotalPages);

    public IQueryable<StudentResult> SubmissionsQuery(SubmissionFilter f, DateTime nowUtc)
    {
        var q = _db.StudentResults.Where(r => r.IsSubmitted);
        if (f.FromUtc is { } from) q = q.Where(r => r.SubmittedAt >= from);
        if (f.ToUtc is { } to) q = q.Where(r => r.SubmittedAt < to);
        if (f.ClassId is { } c) q = q.Where(r => r.Assignment.ClassId == c);
        if (f.AssignmentId is { } a) q = q.Where(r => r.AssignmentId == a);
        if (f.StudentId is { } s) q = q.Where(r => r.StudentId == s);
        if (f.TeacherId is { } t) q = q.Where(r => r.Assignment.Class.TeacherId == t);
        if (!string.IsNullOrEmpty(f.State) && States.All.Contains(f.State)) q = q.Where(InState(f.State, nowUtc));
        return q;
    }

    public async Task<Page<SubmissionRow>> SubmissionsAsync(SubmissionFilter f, int page, DateTime nowUtc)
    {
        var q = SubmissionsQuery(f, nowUtc);
        var total = await q.CountAsync();
        var pages = Math.Max(1, (total + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, Math.Min(pages, MaxPage));
        var rows = await q.OrderByDescending(r => r.SubmittedAt).ThenBy(r => r.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Include(r => r.StudentAnswers).Include(r => r.Student).Include(r => r.Assignment).ThenInclude(a => a.Class).ThenInclude(c => c.Teacher)
            .AsNoTracking().AsSplitQuery().ToListAsync();
        return new Page<SubmissionRow>(rows.Select(r => ToRow(r, nowUtc)).ToList(), total, page, pages);
    }

    public static SubmissionRow ToRow(StudentResult r, DateTime nowUtc)
        => new(r.Id, r.SubmittedAt, r.StudentId, r.Student?.FullName ?? "—", r.Student?.Email ?? "", r.AssignmentId, r.Assignment.Title,
               r.Assignment.ClassId, r.Assignment.Class?.Name ?? "—", r.Assignment.Class?.TeacherId ?? Guid.Empty, r.Assignment.Class?.Teacher?.FullName ?? "—",
               r.AttemptNumber, r.Score, StateOf(r, nowUtc), StudentWork.FeedbackReady(r));

    // ── Student activity feed ─────────────────────────────────────────────────

    public static class Sources
    {
        public const string Browser = "browser", Server = "server", Submission = "submission";
        public static string Label(string s) => UiText.L(s switch
        {
            Browser => "Browser (observed in the page)", Submission => "Server · saved attempt", _ => "Server"
        });
    }

    public sealed record FeedRow(DateTime At, string Action, string Icon, int? Question, int Attempt,
        Guid StudentId, string StudentName, Guid AssignmentId, string AssignmentTitle, string ClassName,
        string Source, string Outcome, string Tone, Guid? ResultId);

    public sealed class FeedFilter
    {
        public Guid? StudentId { get; init; }
        public Guid? ClassId { get; init; }
        public Guid? AssignmentId { get; init; }
        public DateTime? FromUtc { get; init; }
        public DateTime? ToUtc { get; init; }
        /// <summary>copy | paste | hint | tutor | submission</summary>
        public string? Action { get; init; }
        /// <summary>allowed | blocked | received | error | limit | refused | interrupted | pending — browser and tutor actions only.</summary>
        public string? Outcome { get; init; }
    }

    public sealed class Feed
    {
        public List<FeedRow> Rows { get; init; } = new();
        public int Total { get; init; }
        public int PageNumber { get; init; }
        public int TotalPages { get; init; }
        public int Copies { get; init; }
        public int Pastes { get; init; }
        public int PastesBlocked { get; init; }
        public int HintsRequested { get; init; }
        public int HintsReceived { get; init; }
        public int TutorRequests { get; init; }
        public int Submissions { get; init; }
        public DateTime CollectingSince { get; init; }
        public int RetentionDays { get; init; }
        public int PurgedAttempts { get; init; }
    }

    public static readonly (string Key, string Label)[] Actions =
        { ("copy", "Copy / cut"), ("paste", "Paste"), ("hint", "Hint requested"), ("tutor", "AI Tutor"), ("submission", "Work submitted") };
    public static readonly (string Key, string Label, byte Code)[] Outcomes =
    {
        ("allowed", "Allowed", ActivityOutcome.Allowed), ("blocked", "Blocked", ActivityOutcome.Blocked),
        ("received", "Hint given / answered", ActivityOutcome.Received), ("error", "Error", ActivityOutcome.Error),
        ("limit", "Limit reached", ActivityOutcome.LimitReached), ("refused", "Refused", ActivityOutcome.Refused),
        ("interrupted", "Interrupted", ActivityOutcome.Interrupted), ("pending", "No result yet", ActivityOutcome.Pending)
    };

    // Rows as the database returns them (property initialisers, so the database can sort and group by them).
    private class RawRow
    {
        public DateTime At { get; init; }
        public int Attempt { get; init; }
        public Guid StudentId { get; init; }
        public string StudentName { get; init; } = "";
        public Guid AssignmentId { get; init; }
        public string AssignmentTitle { get; init; } = "";
        public string ClassName { get; init; } = "";
    }
    private sealed class ActivityRaw : RawRow
    {
        public long Id { get; init; }
        public byte Kind { get; init; }
        public byte Outcome { get; init; }
        public byte Flags { get; init; }
        public short? Question { get; init; }
    }
    private sealed class ResultRaw : RawRow { public Guid Id { get; init; } }
    private sealed class ChatRaw : RawRow
    {
        public Guid Id { get; init; }
        public string Mode { get; init; } = "";
        public Guid ResultId { get; init; }
    }

    /// <summary>
    /// The attempt activity log, filtered by the database. Its ids are stored as 16-byte values (unlike the other tables),
    /// so it is never joined to them in SQL: a class becomes the list of its assignment ids, and names are looked up for
    /// the rows of the page only.
    /// </summary>
    private async Task<IQueryable<AttemptActivity>> ActivityQueryAsync(FeedFilter f)
    {
        IQueryable<AttemptActivity> q = _db.AttemptActivities.AsNoTracking();
        if (f.StudentId is { } s) q = q.Where(a => a.StudentId == s);
        if (f.ClassId is { } c)
        {
            var ids = await _db.Assignments.Where(a => a.ClassId == c).Select(a => a.Id).ToListAsync();
            q = q.Where(a => ids.Contains(a.AssignmentId));
        }
        if (f.AssignmentId is { } aid) q = q.Where(a => a.AssignmentId == aid);
        if (f.FromUtc is { } from) q = q.Where(a => a.OccurredAt >= from);
        if (f.ToUtc is { } to) q = q.Where(a => a.OccurredAt < to);
        q = f.Action switch
        {
            "copy" => q.Where(a => a.Kind == ActivityKind.Copy || a.Kind == ActivityKind.Cut),
            "paste" => q.Where(a => a.Kind == ActivityKind.Paste),
            "hint" => q.Where(a => a.Kind == ActivityKind.HintRequested),
            "tutor" => q.Where(a => a.Kind == ActivityKind.TutorOpened || a.Kind == ActivityKind.TutorMessage || a.Kind == ActivityKind.TutorRequest),
            "submission" => q.Where(a => false),
            _ => q
        };
        var outcome = Outcomes.FirstOrDefault(o => o.Key == f.Outcome);
        if (outcome.Key is not null)
        {
            var code = outcome.Code;
            q = q.Where(a => a.Outcome == code && a.Kind != ActivityKind.TutorOpened);
        }
        return q;
    }

    private IQueryable<ResultRaw> SubmissionFeedQuery(FeedFilter f)
    {
        var q = _db.StudentResults.Where(r => r.IsSubmitted);
        if (f.StudentId is { } s) q = q.Where(r => r.StudentId == s);
        if (f.ClassId is { } c) q = q.Where(r => r.Assignment.ClassId == c);
        if (f.AssignmentId is { } aid) q = q.Where(r => r.AssignmentId == aid);
        if (f.FromUtc is { } from) q = q.Where(r => r.SubmittedAt >= from);
        if (f.ToUtc is { } to) q = q.Where(r => r.SubmittedAt < to);
        if ((f.Action is not null && f.Action != "submission") || f.Outcome is not null) q = q.Where(r => false);
        return q.Select(r => new ResultRaw
        {
            Id = r.Id, At = r.SubmittedAt, Attempt = r.AttemptNumber, StudentId = r.StudentId, StudentName = r.Student.FullName,
            AssignmentId = r.AssignmentId, AssignmentTitle = r.Assignment.Title, ClassName = r.Assignment.Class.Name
        });
    }

    /// <summary>Opening the tutor after the hand-in: one chat session per mode (as in the teacher's attempt timeline).</summary>
    private IQueryable<ChatRaw> ChatQuery(FeedFilter f)
    {
        var q = _db.ChatSessions.Where(c => c.StudentResult.IsSubmitted);
        if (f.StudentId is { } s) q = q.Where(c => c.StudentResult.StudentId == s);
        if (f.ClassId is { } cl) q = q.Where(c => c.StudentResult.Assignment.ClassId == cl);
        if (f.AssignmentId is { } aid) q = q.Where(c => c.StudentResult.AssignmentId == aid);
        if (f.FromUtc is { } from) q = q.Where(c => c.CreatedAt >= from);
        if (f.ToUtc is { } to) q = q.Where(c => c.CreatedAt < to);
        if ((f.Action is not null && f.Action != "tutor") || f.Outcome is not null) q = q.Where(c => false);
        return q.Select(c => new ChatRaw
        {
            Id = c.Id, At = c.CreatedAt, Mode = c.Mode, ResultId = c.StudentResultId, Attempt = c.StudentResult.AttemptNumber,
            StudentId = c.StudentResult.StudentId, StudentName = c.StudentResult.Student.FullName, AssignmentId = c.StudentResult.AssignmentId,
            AssignmentTitle = c.StudentResult.Assignment.Title, ClassName = c.StudentResult.Assignment.Class.Name
        });
    }

    /// <summary>
    /// The actions of students, newest first, from three records: the attempt activity log (browser observations and
    /// tutor requests the server saw), the saved hand-ins, and tutor openings after the hand-in. Each source is filtered
    /// and counted by the database; a page takes the newest rows of each source up to that page and merges them, so a
    /// row is never shown twice and never skipped.
    /// </summary>
    public async Task<Feed> FeedAsync(FeedFilter f, int page, int pageSize = PageSize)
    {
        var activity = await ActivityQueryAsync(f);
        var submissions = SubmissionFeedQuery(f);
        var chats = ChatQuery(f);

        var total = await activity.CountAsync() + await submissions.CountAsync() + await chats.CountAsync();
        var pages = Math.Max(1, (total + pageSize - 1) / pageSize);
        page = Math.Clamp(page, 1, Math.Min(pages, MaxPage));
        var take = page * pageSize;

        var raw = await activity.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id).Take(take).ToListAsync();
        var studentIds = raw.Select(x => x.StudentId).Distinct().ToList();
        var assignmentIds = raw.Select(x => x.AssignmentId).Distinct().ToList();
        var names = await _db.Users.IgnoreQueryFilters().Where(u => studentIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);
        var works = await _db.Assignments.IgnoreQueryFilters().Where(x => assignmentIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Title, Class = x.Class.Name }).ToDictionaryAsync(x => x.Id);
        var a = raw.Select(x => new ActivityRaw
        {
            Id = x.Id, At = x.OccurredAt, Kind = x.Kind, Outcome = x.Outcome, Flags = x.Flags, Question = x.QuestionIndex, Attempt = x.AttemptNumber,
            StudentId = x.StudentId, StudentName = names.GetValueOrDefault(x.StudentId) ?? "—", AssignmentId = x.AssignmentId,
            AssignmentTitle = works.TryGetValue(x.AssignmentId, out var w) ? w.Title : "—", ClassName = works.TryGetValue(x.AssignmentId, out var w2) ? w2.Class : "—"
        }).ToList();
        var s = await submissions.OrderByDescending(x => x.At).ThenBy(x => x.Id).Take(take).ToListAsync();
        var c = await chats.OrderByDescending(x => x.At).ThenBy(x => x.Id).Take(take).ToListAsync();

        var resultIds = a.Select(x => (x.AssignmentId, x.StudentId, x.Attempt)).Distinct().ToList();
        var attemptResults = new Dictionary<(Guid, Guid, int), Guid>();
        if (resultIds.Count > 0)
        {
            var assignments = resultIds.Select(x => x.AssignmentId).Distinct().ToList();
            var studentsIds = resultIds.Select(x => x.StudentId).Distinct().ToList();
            foreach (var r in await _db.StudentResults.Where(r => assignments.Contains(r.AssignmentId) && studentsIds.Contains(r.StudentId))
                                                      .Select(r => new { r.Id, r.AssignmentId, r.StudentId, r.AttemptNumber }).ToListAsync())
                attemptResults[(r.AssignmentId, r.StudentId, r.AttemptNumber)] = r.Id;
        }

        var rows = new List<FeedRow>();
        rows.AddRange(a.Select(x =>
        {
            var (label, icon) = KindLabel(x.Kind);
            var (outcome, tone) = ActivityLogService.OutcomeText(x.Kind, x.Outcome);
            var browser = (x.Flags & (byte)ActivityFlags.FromBrowser) != 0;
            return new FeedRow(x.At, UiText.L(label), icon, x.Question, x.Attempt, x.StudentId, x.StudentName, x.AssignmentId, x.AssignmentTitle, x.ClassName,
                               browser ? Sources.Browser : Sources.Server, UiText.L(outcome), tone,
                               attemptResults.TryGetValue((x.AssignmentId, x.StudentId, x.Attempt), out var rid) ? rid : null);
        }));
        rows.AddRange(s.Select(x => new FeedRow(x.At, UiText.L("Work submitted (attempt {0})", x.Attempt), "bx-file", null, x.Attempt, x.StudentId, x.StudentName,
                                                x.AssignmentId, x.AssignmentTitle, x.ClassName, Sources.Submission, UiText.L("Saved"), "success", x.Id)));
        rows.AddRange(c.Select(x => new FeedRow(x.At, UiText.L("AI Tutor opened (after hand-in)"), "bx-message-rounded", null, x.Attempt, x.StudentId, x.StudentName,
                                                x.AssignmentId, x.AssignmentTitle, x.ClassName, Sources.Server,
                                                UiText.L(x.Mode == "hint" ? "Opened (Get a hint)" : "Opened (Explain)"), "secondary", x.ResultId)));
        var pageRows = rows.OrderByDescending(r => r.At).Skip((page - 1) * pageSize).Take(pageSize).ToList();

        // Totals over the whole filtered set, by the database.
        var kinds = await activity.GroupBy(x => new { x.Kind, x.Outcome }).Select(g => new { g.Key.Kind, g.Key.Outcome, N = g.Count() }).ToListAsync();
        int Sum(Func<byte, byte, bool> p) => kinds.Where(k => p(k.Kind, k.Outcome)).Sum(k => k.N);

        return new Feed
        {
            Rows = pageRows, Total = total, PageNumber = page, TotalPages = pages,
            Copies = Sum((k, _) => k is ActivityKind.Copy or ActivityKind.Cut),
            Pastes = Sum((k, _) => k == ActivityKind.Paste),
            PastesBlocked = Sum((k, o) => k == ActivityKind.Paste && o == ActivityOutcome.Blocked),
            HintsRequested = Sum((k, _) => k == ActivityKind.HintRequested),
            HintsReceived = Sum((k, o) => k == ActivityKind.HintRequested && o == ActivityOutcome.Received),
            TutorRequests = Sum((k, _) => k is ActivityKind.TutorMessage or ActivityKind.TutorRequest),
            Submissions = await submissions.CountAsync(),
            CollectingSince = _activity.CollectingSince, RetentionDays = _activity.RetentionDays,
            PurgedAttempts = await _db.AttemptActivitySummaries.CountAsync(x => f.StudentId == null || x.StudentId == f.StudentId)
        };
    }

    public static (string Label, string Icon) KindLabel(byte kind) => kind switch
    {
        ActivityKind.Copy => ("Copy", "bx-copy"), ActivityKind.Cut => ("Cut", "bx-cut"), ActivityKind.Paste => ("Paste", "bx-paste"),
        ActivityKind.HintRequested => ("Hint requested", "bx-bulb"), ActivityKind.TutorOpened => ("AI Tutor opened", "bx-message-rounded"),
        ActivityKind.TutorMessage => ("AI Tutor message", "bx-message-rounded-dots"), _ => ("AI Tutor request", "bx-message-rounded-dots")
    };

    // ── Reports ───────────────────────────────────────────────────────────────

    /// <summary>Where one piece of work given to one student stands — exactly one of these.</summary>
    public static class PairStates
    {
        public const string Open = "open", Overdue = "overdue";
        public static readonly string[] Order = { Open, Overdue, States.Marking, States.Failed, States.Review, States.Teacher, States.Ai };
        public static string Label(string s) => s switch
        {
            Open => UiText.L("Not submitted · still open"), Overdue => UiText.L("Not submitted · due date passed"), _ => States.Label(s)
        };
    }

    public sealed record ClassReport(Guid ClassId, string ClassName, string TeacherName, bool Archived, int Students, int Given,
        Dictionary<string, int> ByState)
    {
        public int Submitted => Given - ByState.GetValueOrDefault(PairStates.Open) - ByState.GetValueOrDefault(PairStates.Overdue);
    }

    /// <summary>
    /// Each assignment given to a student in the period (AssignmentStudents.AssignedAt) counted once, by the state of
    /// the student's newest handed-in attempt, or — with none — whether the student's due date has passed.
    /// </summary>
    public async Task<List<ClassReport>> ReportAsync(Scope scope, DateTime nowUtc)
    {
        var pairs = _db.AssignmentStudents.Where(x => x.AssignedAt >= scope.FromUtc && x.AssignedAt <= scope.ToUtc
                                                   && x.Assignment.Status != AssignmentStatus.Draft);
        if (scope.ClassId is { } c) pairs = pairs.Where(x => x.Assignment.ClassId == c);
        var given = await pairs.Select(x => new { x.AssignmentId, x.StudentId, x.Assignment.ClassId, Due = x.DueDateOverride ?? x.Assignment.Deadline })
                               .ToListAsync();

        var assignmentIds = given.Select(g => g.AssignmentId).Distinct().ToList();
        var attempts = await _db.StudentResults.Where(r => r.IsSubmitted && assignmentIds.Contains(r.AssignmentId))
            .Include(r => r.StudentAnswers).AsNoTracking().AsSplitQuery().ToListAsync();
        var latest = attempts.GroupBy(r => (r.AssignmentId, r.StudentId))
                             .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.AttemptNumber).First());

        var classes = await _db.Classes.AsNoTracking()
            .Where(x => scope.ClassId == null || x.Id == scope.ClassId)
            .Select(x => new { x.Id, x.Name, Teacher = x.Teacher.FullName, x.IsArchived, Students = x.ClassStudents.Count })
            .ToListAsync();

        return classes.Select(cl =>
        {
            var mine = given.Where(g => g.ClassId == cl.Id).ToList();
            var byState = PairStates.Order.ToDictionary(s => s, _ => 0);
            foreach (var g in mine)
            {
                var state = latest.TryGetValue((g.AssignmentId, g.StudentId), out var r) ? StateOf(r, nowUtc)
                          : g.Due is { } d && d < nowUtc ? PairStates.Overdue : PairStates.Open;
                byState[state]++;
            }
            return new ClassReport(cl.Id, cl.Name, cl.Teacher, cl.IsArchived, cl.Students, mine.Count, byState);
        })
        .Where(r => r.Given > 0 || scope.ClassId is not null || !r.Archived)
        .OrderByDescending(r => r.Given).ThenBy(r => r.ClassName).ToList();
    }
}
