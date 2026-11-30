using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSchoolAI.Controllers;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>
/// The administrator's numbers: what each one counts, that the states of a submission never overlap, that the
/// activity feed lists every action exactly once across its pages, and that the report counts each piece of work once —
/// on a real SQLite file built with the app's migrations.
/// </summary>
public class AdminInsightsTests : IDisposable
{
    private readonly FileDb _db = new();
    public void Dispose() => _db.Dispose();

    private static readonly DateTime Now = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);   // 14:00 in Tashkent

    private AdminInsights Insights(AppDbContext db)
        => new(db, new ActivityLogService(db, new ConfigurationBuilder().Build(), NullLogger<ActivityLogService>.Instance));

    private async Task<(User teacher, Class cls, List<User> students, Assignment work)> SchoolAsync(int students)
    {
        var t = await _db.UserAsync(Role.Teacher, "Teacher");
        var list = new List<User>();
        for (var i = 0; i < students; i++) list.Add(await _db.UserAsync(Role.Student, $"Pupil {i}"));
        var cls = await _db.ClassAsync(t.Id, list.Select(s => s.Id).ToArray());
        var a = await _db.AssignmentAsync(cls.Id, t.Id, AssignmentType.Homework, AssignmentStatus.Active, Now.AddDays(3));
        await using var db = _db.NewContext();
        foreach (var s in list) db.AssignmentStudents.Add(new AssignmentStudent { AssignmentId = a.Id, StudentId = s.Id, AssignedAt = Now.AddDays(-2) });
        await db.SaveChangesAsync();
        return (t, cls, list, a);
    }

    private async Task<StudentResult> AttemptAsync(Guid assignment, Guid student, int attempt, DateTime at, bool submitted = true,
        bool pending = false, bool review = false, bool unfinished = false, DateTime? teacherReviewed = null)
    {
        await using var db = _db.NewContext();
        var r = new StudentResult
        {
            AssignmentId = assignment, StudentId = student, AttemptNumber = attempt, IsSubmitted = submitted, SubmittedAt = at,
            CreatedAt = at.AddMinutes(-20), GradingPending = pending, TeacherReviewedAt = teacherReviewed
        };
        r.StudentAnswers.Add(new StudentAnswer
        {
            QuestionIndex = 0, QuestionId = "q1", AnswerValue = "4", PointsAwarded = 1, IsCorrect = true, NeedsReview = review,
            CreatedAt = at.AddMinutes(-10), GradingJson = unfinished ? "{\"unfinished\":true}" : null
        });
        db.StudentResults.Add(r);
        await db.SaveChangesAsync();
        return r;
    }

    [Fact]
    public async Task Overview_CountsEachNumberByItsDefinition()
    {
        var (_, cls, s, a) = await SchoolAsync(4);
        await _db.UserAsync(Role.Student, "Not in a class");                    // a school student outside the class
        await AttemptAsync(a.Id, s[0].Id, 1, Now.AddDays(-1));                  // handed in, in the period
        await AttemptAsync(a.Id, s[0].Id, 2, Now.AddHours(-2), review: true);   // a second attempt, waiting for review
        await AttemptAsync(a.Id, s[1].Id, 1, Now.AddDays(-20));                 // handed in before the period
        await AttemptAsync(a.Id, s[2].Id, 1, Now.AddHours(-1), submitted: false);   // a draft saved in the period
        await using (var db = _db.NewContext())
        {
            db.Users.First(u => u.Id == s[3].Id).LastLoginAt = Now.AddHours(-1);    // signed in only
            await db.SaveChangesAsync();
        }

        await using var ctx = _db.NewContext();
        var all = await Insights(ctx).OverviewAsync("7d", null, Now);
        int M(AdminInsights.Overview o, string key) => o.Metrics.Single(m => m.Key == key).Value;

        Assert.Equal(5, M(all, "students"));          // every active student account
        Assert.Equal(2, M(all, "active"));            // s0 (hand-ins) and s2 (draft); not the sign-in only, not the old one
        Assert.Equal(2, M(all, "submissions"));       // the two attempts of s0 in the last 7 days
        Assert.Equal(1, M(all, "review"));
        Assert.Equal(2, all.Days.Sum(d => d.Count));
        Assert.Equal(7, all.Days.Count);
        Assert.True(all.AnySubmissionsEver);

        var inClass = await Insights(ctx).OverviewAsync("7d", cls.Id, Now);
        Assert.Equal(4, M(inClass, "students"));      // enrolled in the class
        var today = await Insights(ctx).OverviewAsync("today", null, Now);
        Assert.Equal(1, M(today, "submissions"));
        Assert.Single(today.Days);
    }

    [Fact]
    public async Task Overview_NoWorkAtAll_IsNoData_NotZero()
    {
        await SchoolAsync(1);
        await using var ctx = _db.NewContext();
        var o = await Insights(ctx).OverviewAsync("7d", null, Now);
        Assert.False(o.AnySubmissionsEver);
        Assert.All(o.Metrics.Where(m => m.Key != "students"), m => Assert.Equal(0, m.Value));
    }

    [Fact]
    public async Task States_AreExclusive_AndTheDatabaseAgreesWithTheLoadedRule()
    {
        var (_, _, s, a) = await SchoolAsync(5);
        await AttemptAsync(a.Id, s[0].Id, 1, Now.AddMinutes(-5), pending: true);                  // marking
        await AttemptAsync(a.Id, s[1].Id, 1, Now.AddHours(-3), pending: true);                    // stuck → failed
        await AttemptAsync(a.Id, s[2].Id, 1, Now.AddHours(-3), unfinished: true, review: true);   // not finished → failed, not review
        await AttemptAsync(a.Id, s[3].Id, 1, Now.AddHours(-3), review: true);                     // review
        await AttemptAsync(a.Id, s[4].Id, 1, Now.AddHours(-3), teacherReviewed: Now.AddHours(-1)); // teacher

        await using var ctx = _db.NewContext();
        var loaded = await ctx.StudentResults.Include(r => r.StudentAnswers).ToListAsync();
        foreach (var state in AdminInsights.States.All)
        {
            var byDb = await ctx.StudentResults.Where(AdminInsights.InState(state, Now)).Select(r => r.Id).ToListAsync();
            var byRule = loaded.Where(r => AdminInsights.StateOf(r, Now) == state).Select(r => r.Id).ToList();
            Assert.Equal(byRule.OrderBy(x => x), byDb.OrderBy(x => x));
        }
        Assert.Equal(5, AdminInsights.States.All.Sum(st => loaded.Count(r => AdminInsights.StateOf(r, Now) == st)));
        Assert.Equal(new[] { "marking", "failed", "failed", "review", "teacher" },
                     loaded.OrderBy(r => s.FindIndex(x => x.Id == r.StudentId)).Select(r => AdminInsights.StateOf(r, Now)));
        // Only the marked ones are visible to the student.
        Assert.Equal(1, loaded.Count(StudentWork.FeedbackReady));
    }

    [Fact]
    public async Task Feed_ListsEveryActionOnce_AcrossPages_AndKeepsSourcesApart()
    {
        var (_, _, s, a) = await SchoolAsync(1);
        var r1 = await AttemptAsync(a.Id, s[0].Id, 1, Now.AddHours(-5));
        await AttemptAsync(a.Id, s[0].Id, 2, Now.AddHours(-1));                  // a resubmission is its own row
        await using (var db = _db.NewContext())
        {
            for (var i = 0; i < 30; i++)
                db.AttemptActivities.Add(new AttemptActivity
                {
                    AssignmentId = a.Id, StudentId = s[0].Id, AttemptNumber = 1, QuestionIndex = 0,
                    Kind = i % 3 == 0 ? ActivityKind.Paste : i % 3 == 1 ? ActivityKind.Copy : ActivityKind.HintRequested,
                    // Hints alternate given / error; pastes alternate blocked / allowed; a copy is always allowed.
                    Outcome = i % 3 == 2 ? (i % 2 == 0 ? ActivityOutcome.Received : ActivityOutcome.Error)
                            : i % 3 == 0 ? (i % 2 == 0 ? ActivityOutcome.Blocked : ActivityOutcome.Allowed) : ActivityOutcome.Allowed,
                    OccurredAt = Now.AddHours(-6).AddMinutes(i * 5), ReceivedAt = Now, ClientId = Guid.NewGuid(),
                    Flags = i % 3 == 2 ? (byte)0 : (byte)ActivityFlags.FromBrowser
                });
            db.ChatSessions.Add(new ChatSession { StudentResultId = r1.Id, Mode = "hint", CreatedAt = Now.AddHours(-4) });
            await db.SaveChangesAsync();
        }

        await using var ctx = _db.NewContext();
        var insights = Insights(ctx);
        var first = await insights.FeedAsync(new AdminInsights.FeedFilter(), 1);
        var second = await insights.FeedAsync(new AdminInsights.FeedFilter(), 2);
        Assert.Equal(33, first.Total);                                            // 30 actions + 2 hand-ins + 1 tutor opening
        Assert.Equal(2, first.TotalPages);
        var all = first.Rows.Concat(second.Rows).ToList();
        Assert.Equal(33, all.Count);
        Assert.Equal(all.OrderByDescending(r => r.At).Select(r => r.At), all.Select(r => r.At));   // newest first, no gap
        Assert.Equal(2, all.Count(r => r.Source == AdminInsights.Sources.Submission));
        Assert.Equal(20, all.Count(r => r.Source == AdminInsights.Sources.Browser));
        Assert.Equal(r1.Id, all.First(r => r.Action == "Copy").ResultId);           // linked to its attempt

        Assert.Equal(10, first.HintsRequested);
        Assert.Equal(5, first.HintsReceived);                                       // requested and given are separate facts
        Assert.Equal(10, first.Pastes);
        Assert.Equal(5, first.PastesBlocked);
        Assert.Equal(2, first.Submissions);

        // An outcome is about a browser or tutor action: hand-ins are not in it.
        var blocked = await insights.FeedAsync(new AdminInsights.FeedFilter { Outcome = "blocked" }, 1);
        Assert.Equal(5, blocked.Total);
        Assert.All(blocked.Rows, r => Assert.Equal("Blocked", r.Outcome));
        var hand = await insights.FeedAsync(new AdminInsights.FeedFilter { Action = "submission" }, 1);
        Assert.Equal(new[] { "Work submitted (attempt 2)", "Work submitted (attempt 1)" }, hand.Rows.Select(r => r.Action));
        var window = await insights.FeedAsync(new AdminInsights.FeedFilter { FromUtc = Now.AddHours(-2), ToUtc = Now }, 1);
        Assert.Single(window.Rows);
    }

    [Fact]
    public async Task Report_CountsEachPieceOfWorkOnce_ByItsNewestAttempt()
    {
        var (t, cls, s, a) = await SchoolAsync(4);
        await AttemptAsync(a.Id, s[0].Id, 1, Now.AddHours(-9), review: true);
        await AttemptAsync(a.Id, s[0].Id, 2, Now.AddHours(-2));                    // the newest attempt decides: marked
        await AttemptAsync(a.Id, s[1].Id, 1, Now.AddHours(-2), review: true);
        var past = await _db.AssignmentAsync(cls.Id, t.Id, AssignmentType.Homework, AssignmentStatus.Active, Now.AddDays(-1));
        await using (var db = _db.NewContext())
        {
            db.AssignmentStudents.Add(new AssignmentStudent { AssignmentId = past.Id, StudentId = s[3].Id, AssignedAt = Now.AddDays(-3) });
            await db.SaveChangesAsync();
        }

        await using var ctx = _db.NewContext();
        var scope = AdminInsights.ResolveScope("7d", null, Now);
        var report = Assert.Single(await Insights(ctx).ReportAsync(scope, Now));
        Assert.Equal(5, report.Given);
        Assert.Equal(5, report.ByState.Values.Sum());
        Assert.Equal(1, report.ByState["ai"]);
        Assert.Equal(1, report.ByState["review"]);
        Assert.Equal(2, report.ByState["open"]);
        Assert.Equal(1, report.ByState["overdue"]);
        Assert.Equal(2, report.Submitted);
    }

    [Fact]
    public void Scope_IsWholeSchoolDays_OnTheSchoolClock()
    {
        var scope = AdminInsights.ResolveScope("7d", null, Now);
        Assert.Equal(new DateOnly(2026, 11, 24), scope.FromDay);
        Assert.Equal(new DateOnly(2026, 11, 30), scope.ToDay);
        Assert.Equal(new DateTime(2026, 11, 23, 19, 0, 0, DateTimeKind.Utc), scope.FromUtc);   // 24 Nov 00:00 in Tashkent
        Assert.Equal("7d", AdminInsights.ResolveScope("nonsense", null, Now).Period);
    }

    [Theory]
    [InlineData("/Admin/Users?role=Student", "/Admin/Users?role=Student")]
    [InlineData("/Classes", "/Classes")]
    [InlineData("//evil.example/x", null)]
    [InlineData("https://evil.example/", null)]
    [InlineData("/\\evil.example", null)]
    [InlineData("/Auth/Logout", null)]
    [InlineData("/", null)]
    [InlineData("", null)]
    [InlineData("javascript:alert(1)", null)]
    public void ReturnUrl_OnlyAPageOfThisSite(string? asked, string? expected)
        => Assert.Equal(expected, AuthController.SafeReturnUrl(asked));

    [Fact]
    public void EveryAdminAction_RequiresTheAdminRole()
    {
        var attr = typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(Role.Admin, attr!.Roles);
        // No action opts out of it.
        Assert.DoesNotContain(typeof(AdminController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
                              m => m.GetCustomAttribute<AllowAnonymousAttribute>() is not null);
    }
}
