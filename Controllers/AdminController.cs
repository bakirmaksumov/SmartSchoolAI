using System.Globalization;
using SmartSchoolAI.Services.I18n;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services;
using SmartSchoolAI.ViewModels;

namespace SmartSchoolAI.Controllers;

/// <summary>
/// The administrator's workspace: the whole school's numbers and lists, separate from any teacher's own classes.
/// Every action here requires the Admin role on the server (teachers and students get the sign-in page's "no access"
/// redirect, as for any other page they may not open). Everything is read-only except the account actions on a user's
/// card — reset password, deactivate, restore — and each of those is written to the audit log.
/// The admin pages never open a teacher's own pages or files: a submission or an import is described here, and its
/// content stays with the teacher who owns it.
/// </summary>
[Authorize(Roles = Role.Admin)]
public class AdminController : Controller
{
    private readonly AppDbContext _db;
    private readonly AdminInsights _insights;
    private readonly IWebHostEnvironment _env;
    private readonly IMemoryCache _cache;

    public AdminController(AppDbContext db, AdminInsights insights, IWebHostEnvironment env, IMemoryCache cache)
    {
        _db = db;
        _insights = insights;
        _env = env;
        _cache = cache;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static DateTime Now => DateTime.UtcNow;

    private static DateOnly? ParseDay(string? s)
        => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ── Overview ──────────────────────────────────────────────────────────────

    // GET /Admin
    public async Task<IActionResult> Index(string? period, Guid? classId)
        => View(await _insights.OverviewAsync(period, classId, Now));

    // GET /Admin/Submissions — the list behind the Overview's cards and chart.
    public async Task<IActionResult> Submissions(string? from, string? to, string? period, Guid? classId, Guid? assignmentId,
                                                 Guid? studentId, Guid? teacherId, string? state, int page = 1)
    {
        var fromDay = ParseDay(from);
        var toDay = ParseDay(to);
        if (fromDay is null && toDay is null && period is not null && period != "all")
        {
            var scope = AdminInsights.ResolveScope(period, classId, Now);
            (fromDay, toDay) = (scope.FromDay, scope.ToDay);
        }
        var (fromUtc, toUtc) = AdminInsights.DayRange(fromDay, toDay);
        var filter = new AdminInsights.SubmissionFilter
        {
            FromUtc = fromUtc, ToUtc = toUtc, ClassId = classId, AssignmentId = assignmentId, StudentId = studentId,
            TeacherId = teacherId, State = AdminInsights.States.All.Contains(state) ? state : null
        };
        var result = await _insights.SubmissionsAsync(filter, page, Now);
        var classes = await _insights.ClassOptionsAsync();

        var words = new List<string>();
        if (filter.State is { } st) words.Add(AdminInsights.States.Label(st));
        if (classId is { } c) words.Add(classes.FirstOrDefault(x => x.Id == c)?.Name ?? UiText.L("one class"));
        if (teacherId is { } t) words.Add(UiText.L("classes of {0}", await _db.Users.Where(u => u.Id == t).Select(u => u.FullName).FirstOrDefaultAsync() ?? UiText.L("one teacher")));
        if (studentId is { } s) words.Add(await _db.Users.Where(u => u.Id == s).Select(u => u.FullName).FirstOrDefaultAsync() ?? UiText.L("one student"));
        if (assignmentId is { } a) words.Add(await _db.Assignments.Where(x => x.Id == a).Select(x => x.Title).FirstOrDefaultAsync() ?? UiText.L("one assignment"));
        words.Add(fromDay is null && toDay is null ? UiText.L("all dates")
                  : fromDay == toDay ? UiText.L("on {0}", fromDay!.Value.ToString("dd MMM yyyy", UiText.DateCulture))
                  : $"{(fromDay is { } f ? f.ToString("dd MMM yyyy", UiText.DateCulture) : "…")} – {(toDay is { } e ? e.ToString("dd MMM yyyy", UiText.DateCulture) : UiText.L("today"))}");

        return View(new AdminSubmissionsViewModel
        {
            Rows = result.Rows, Classes = classes,
            Page = PageInfo.For(result.PageNumber, result.Total, AdminInsights.PageSize),
            From = fromDay is { } fd ? Day(fd) : null, To = toDay is { } td ? Day(td) : null,
            ClassId = classId, AssignmentId = assignmentId, StudentId = studentId, TeacherId = teacherId, State = filter.State,
            Describe = string.Join(" · ", words)
        });
    }

    // ── Users ─────────────────────────────────────────────────────────────────

    // GET /Admin/Users
    public async Task<IActionResult> Users(string? q, string? role, Guid? classId, string? status, string? activeIn, int page = 1)
    {
        var users = _db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var like = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            users = users.Where(u => EF.Functions.Like(u.FullName, like, "\\") || EF.Functions.Like(u.Email, like, "\\"));
        }
        if (role is Role.Admin or Role.Teacher or Role.Student) users = users.Where(u => u.Role.Name == role);
        else role = null;
        if (classId is { } c)
            users = users.Where(u => _db.ClassStudents.Any(cs => cs.ClassId == c && cs.StudentId == u.Id)
                                  || _db.Classes.Any(x => x.Id == c && (x.TeacherId == u.Id || x.CoTeachers.Any(ct => ct.TeacherId == u.Id))));
        users = status switch
        {
            "active" => users.Where(u => u.IsActive),
            "inactive" => users.Where(u => !u.IsActive),
            "must-change" => users.Where(u => u.MustChangePassword),
            _ => users
        };
        string? activeLabel = null;
        if (AdminInsights.Periods.Any(p => p.Key == activeIn))
        {
            var scope = AdminInsights.ResolveScope(activeIn, classId, Now);
            var ids = (await _insights.ActiveStudentIdsAsync(classId, scope.FromUtc, scope.ToUtc)).ToList();
            users = users.Where(u => ids.Contains(u.Id));
            activeLabel = $"{UiText.L("Active students")} · {scope.Describe}";
        }
        else activeIn = null;

        var total = await users.CountAsync();
        var info = PageInfo.For(page, total, AdminInsights.PageSize);
        var rows = await users.OrderBy(u => u.FullName).ThenBy(u => u.Email)
            .Skip((info.Page - 1) * info.PageSize).Take(info.PageSize)
            .Select(u => new { u.Id, u.FullName, u.Email, Role = u.Role.Name, u.IsActive, u.MustChangePassword, u.LastLoginAt, u.CreatedAt })
            .ToListAsync();

        var ids2 = rows.Select(r => r.Id).ToList();
        var asStudent = await _db.ClassStudents.Where(cs => ids2.Contains(cs.StudentId)).Select(cs => new { Id = cs.StudentId, cs.Class.Name }).ToListAsync();
        var asOwner = await _db.Classes.Where(x => ids2.Contains(x.TeacherId)).Select(x => new { Id = x.TeacherId, x.Name }).ToListAsync();
        var asCo = await _db.ClassTeachers.Where(ct => ids2.Contains(ct.TeacherId)).Select(ct => new { Id = ct.TeacherId, ct.Class.Name }).ToListAsync();
        var classNames = asStudent.Concat(asOwner).Concat(asCo).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Select(x => x.Name).Distinct().OrderBy(n => n).ToList());

        var counts = await _db.Users.GroupBy(u => u.Role.Name).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
        return View(new AdminUsersViewModel
        {
            Rows = rows.Select(r => new AdminUserRow(r.Id, r.FullName, r.Email, r.Role, r.IsActive, r.MustChangePassword, r.LastLoginAt, r.CreatedAt,
                                                     classNames.GetValueOrDefault(r.Id) ?? new())).ToList(),
            Page = info, Classes = await _insights.ClassOptionsAsync(), Q = q, Role = role, ClassId = classId, Status = status,
            ActiveIn = activeIn, ActiveInLabel = activeLabel, RoleCounts = counts.ToDictionary(x => x.Key, x => x.N)
        });
    }

    // GET /Admin/Account/{id}?tab=overview|work|activity — one user's card.
    public async Task<IActionResult> Account(Guid id, string? tab, int page = 1)
    {
        var user = await _db.Users.AsNoTracking().Include(u => u.Role).FirstOrDefaultAsync(u => u.Id == id);
        if (user is null) return NotFound();
        var isStudent = user.Role.Name == Role.Student;
        tab = tab is "work" or "activity" && isStudent ? tab : "overview";

        var classes = isStudent
            ? await _db.ClassStudents.Where(cs => cs.StudentId == id)
                .Select(cs => new AdminClassLink(cs.ClassId, cs.Class.Name, cs.Class.Teacher.FullName, cs.Class.IsArchived, "Student")).ToListAsync()
            : (await _db.Classes.Where(c => c.TeacherId == id)
                    .Select(c => new AdminClassLink(c.Id, c.Name, c.Teacher.FullName, c.IsArchived, "Owner")).ToListAsync())
              .Concat(await _db.ClassTeachers.Where(ct => ct.TeacherId == id)
                    .Select(ct => new AdminClassLink(ct.ClassId, ct.Class.Name, ct.Class.Teacher.FullName, ct.Class.IsArchived, "Co-teacher")).ToListAsync())
              .ToList();

        var audit = await _db.AuditLogs.AsNoTracking().Where(a => a.EntityType == "User" && a.EntityId == id)
            .OrderByDescending(a => a.CreatedAt).Take(20)
            .Select(a => new AdminAuditRow(a.CreatedAt, a.Action, a.User.FullName, a.NewValue)).ToListAsync();

        var activeAdmins = await _db.Users.CountAsync(u => u.IsActive && u.Role.Name == Role.Admin);
        var model = new AdminAccountViewModel
        {
            Account = user, Tab = tab, IsSelf = id == CurrentUserId, Classes = classes, Audit = audit,
            IsLastActiveAdmin = user.Role.Name == Role.Admin && user.IsActive && activeAdmins <= 1
        };

        if (isStudent)
        {
            var results = await _db.StudentResults.AsNoTracking().Where(r => r.StudentId == id)
                .Include(r => r.StudentAnswers).AsSplitQuery().ToListAsync();
            var given = await _db.AssignmentStudents.AsNoTracking().Where(x => x.StudentId == id && x.Assignment.Status != AssignmentStatus.Draft)
                .Select(x => new { x.AssignmentId, x.Assignment.Title, Class = x.Assignment.Class.Name, x.Assignment.Status, x.Assignment.Deadline,
                                   x.DueDateOverride, x.AssignedAt })
                .OrderByDescending(x => x.AssignedAt).ToListAsync();
            var now = Now;
            var work = given.Select(g => new AdminWorkRow(g.AssignmentId, g.Title, g.Class, g.Status, g.DueDateOverride ?? g.Deadline, g.DueDateOverride is not null,
                g.AssignedAt,
                results.Where(r => r.AssignmentId == g.AssignmentId).OrderBy(r => r.AttemptNumber)
                       .Select(r => new AdminAttemptRow(r.Id, r.AttemptNumber, r.IsSubmitted, r.IsSubmitted ? r.SubmittedAt : null, r.CreatedAt, r.Score,
                                                        r.IsSubmitted ? AdminInsights.StateOf(r, now) : null, StudentWork.FeedbackReady(r)))
                       .ToList())).ToList();

            AdminInsights.Feed? feed = null;
            PageInfo? feedPage = null;
            if (tab == "activity")
            {
                feed = await _insights.FeedAsync(new AdminInsights.FeedFilter { StudentId = id }, page);
                feedPage = PageInfo.For(feed.PageNumber, feed.Total, AdminInsights.PageSize);
            }
            return View(new AdminAccountViewModel
            {
                Account = user, Tab = tab, IsSelf = model.IsSelf, Classes = classes, Audit = audit, IsLastActiveAdmin = false,
                Work = work, Activity = feed, ActivityPage = feedPage,
                AssignmentsGiven = given.Count,
                Submitted = results.Count(r => r.IsSubmitted),
                AwaitingReview = results.Count(r => r.IsSubmitted && AdminInsights.StateOf(r, now) == AdminInsights.States.Review)
            });
        }

        if (user.Role.Name == Role.Teacher || user.Role.Name == Role.Admin)
        {
            var classIds = classes.Select(c => c.Id).ToList();
            return View(new AdminAccountViewModel
            {
                Account = user, Tab = tab, IsSelf = model.IsSelf, Classes = classes, Audit = audit, IsLastActiveAdmin = model.IsLastActiveAdmin,
                TeacherAssignments = await _db.Assignments.CountAsync(a => classIds.Contains(a.ClassId)),
                TeacherReviewQueue = await _db.StudentResults.Where(r => classIds.Contains(r.Assignment.ClassId))
                                              .Where(AdminInsights.InState(AdminInsights.States.Review, Now)).CountAsync()
            });
        }
        return View(model);
    }

    // POST /Admin/ResetPassword — a new temporary password; the user must change it at the next sign-in.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(Guid userId, string newPassword)
    {
        var user = await _db.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return NotFound();
        if (userId == CurrentUserId)
        {
            TempData["Error"] = UiText.L("Change your own password on My Profile.");
            return RedirectToAction(nameof(Account), new { id = userId });
        }
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            TempData["Error"] = UiText.L("The new password must be at least 8 characters.");
            return RedirectToAction(nameof(Account), new { id = userId });
        }

        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = true;
        user.UpdatedAt = DateTime.UtcNow;
        await AuditAsync("RESET_PASSWORD", user, null, new { mustChangePassword = true });
        await _db.SaveChangesAsync();
        AccountStatusGuard.Forget(_cache, userId);   // the user's open sessions end now (their password fingerprint changed)

        // Shown once by _Layout.cshtml, never stored.
        TempData["ResetPasswordFor"] = user.FullName;
        TempData["ResetPasswordPlain"] = newPassword;
        return RedirectToAction(nameof(Account), new { id = userId });
    }

    // POST /Admin/CreateTeacher — teachers are added by an administrator (the live site has no open sign-up). The new
    // teacher gets a random temporary password, shown here once, and chooses their own at the first sign-in.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateTeacher(string fullName, string email)
    {
        var name = fullName?.Trim() ?? "";
        var address = email?.Trim().ToLowerInvariant() ?? "";
        if (name.Length == 0 || name.Length > 200 || !global::System.Net.Mail.MailAddress.TryCreate(address, out _) || address.Length > 200)
        {
            TempData["Error"] = UiText.L("Enter the teacher's full name and a valid email.");
            return RedirectToAction(nameof(Users), new { role = Role.Teacher });
        }
        if (await _db.Users.AnyAsync(u => u.Email == address))
        {
            TempData["Error"] = UiText.L("An account with this email already exists.");
            return RedirectToAction(nameof(Users), new { role = Role.Teacher });
        }
        var role = await _db.Roles.FirstAsync(r => r.Name == Role.Teacher);
        var password = TemporaryPassword();
        var user = new User
        {
            Email = address, FullName = name, PasswordHash = PasswordHasher.Hash(password),
            RoleId = role.Id, IsActive = true, MustChangePassword = true
        };
        _db.Users.Add(user);
        await AuditAsync("CREATE_TEACHER", user, null, new { user.Email, user.FullName });
        await _db.SaveChangesAsync();

        // Shown once by _Layout.cshtml, never stored.
        TempData["NewAccountFor"] = $"{user.FullName} ({user.Email})";
        TempData["NewAccountPlain"] = password;
        return RedirectToAction(nameof(Account), new { id = user.Id });
    }

    /// <summary>12 characters without look-alikes (0/O, 1/l/I), from a cryptographic random source.</summary>
    private static string TemporaryPassword()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Concat(Enumerable.Range(0, 12).Select(_ => alphabet[global::System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)]));
    }

    // POST /Admin/ResetTeacherPassword — the earlier address of the same action (kept for existing links and forms).
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetTeacherPassword(Guid teacherId, string newPassword)
    {
        if (!await _db.Users.AnyAsync(u => u.Id == teacherId && u.Role.Name == Role.Teacher)) return NotFound();
        return await ResetPassword(teacherId, newPassword);
    }

    // POST /Admin/Deactivate — the account can no longer sign in, and its open sessions end at their next request.
    // Classes, work, results and logs are kept.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Deactivate(Guid userId)
    {
        var user = await _db.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return NotFound();
        if (userId == CurrentUserId)
        {
            TempData["Error"] = UiText.L("You cannot deactivate your own account.");
            return RedirectToAction(nameof(Account), new { id = userId });
        }
        if (user.Role.Name == Role.Admin && await _db.Users.CountAsync(u => u.IsActive && u.Role.Name == Role.Admin) <= 1)
        {
            TempData["Error"] = UiText.L("This is the last active administrator.");
            return RedirectToAction(nameof(Account), new { id = userId });
        }
        if (user.IsActive)
        {
            user.IsActive = false;
            user.UpdatedAt = DateTime.UtcNow;
            await AuditAsync("DEACTIVATE", user, new { isActive = true }, new { isActive = false });
            await _db.SaveChangesAsync();
            AccountStatusGuard.Forget(_cache, userId);
            ActivityLog.Record(_env, "AccountDeactivated", Role.Admin, CurrentUserId, $"user={userId}");
        }
        TempData["Success"] = UiText.L("{0}'s account is deactivated. Their open sessions end at their next request; their records are kept.", user.FullName);
        return RedirectToAction(nameof(Account), new { id = userId });
    }

    // POST /Admin/Restore
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(Guid userId)
    {
        var user = await _db.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return NotFound();
        if (!user.IsActive)
        {
            user.IsActive = true;
            user.UpdatedAt = DateTime.UtcNow;
            await AuditAsync("RESTORE", user, new { isActive = false }, new { isActive = true });
            await _db.SaveChangesAsync();
            AccountStatusGuard.Forget(_cache, userId);
            ActivityLog.Record(_env, "AccountRestored", Role.Admin, CurrentUserId, $"user={userId}");
        }
        TempData["Success"] = UiText.L("{0}'s account is active again.", user.FullName);
        return RedirectToAction(nameof(Account), new { id = userId });
    }

    /// <summary>One row in the audit log for an administrator's change to an account (no password, ever).</summary>
    private Task AuditAsync(string action, User user, object? before, object? after)
    {
        var agent = Request.Headers.UserAgent.ToString();
        _db.AuditLogs.Add(new AuditLog
        {
            Action = action, EntityType = "User", EntityId = user.Id, UserId = CurrentUserId,
            OldValue = before is null ? null : JsonSerializer.Serialize(before),
            NewValue = after is null ? null : JsonSerializer.Serialize(after),
            IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = agent.Length > 200 ? agent[..200] : agent
        });
        return Task.CompletedTask;
    }

    // ── Classes ───────────────────────────────────────────────────────────────

    // GET /Admin/Classes
    public async Task<IActionResult> Classes(string? q, string? status, int page = 1)
    {
        status = status is "archived" or "all" ? status : "active";
        var classes = _db.Classes.AsNoTracking();
        if (status == "active") classes = classes.Where(c => !c.IsArchived);
        if (status == "archived") classes = classes.Where(c => c.IsArchived);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var like = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            classes = classes.Where(c => EF.Functions.Like(c.Name, like, "\\") || EF.Functions.Like(c.Subject, like, "\\")
                                      || EF.Functions.Like(c.Teacher.FullName, like, "\\"));
        }
        var total = await classes.CountAsync();
        var info = PageInfo.For(page, total, AdminInsights.PageSize);
        var since = Now.AddDays(-30);
        var rows = await classes.OrderBy(c => c.Name)
            .Skip((info.Page - 1) * info.PageSize).Take(info.PageSize)
            .Select(c => new
            {
                c.Id, c.Name, c.Subject, c.AcademicYear, c.IsArchived, c.TeacherId, Teacher = c.Teacher.FullName,
                Co = c.CoTeachers.Select(ct => new { ct.TeacherId, ct.Teacher.FullName }).ToList(),
                Students = c.ClassStudents.Count,
                Assignments = c.Assignments.Count(a => a.DeletedAt == null),
                Recent = _db.StudentResults.Count(r => r.IsSubmitted && r.Assignment.ClassId == c.Id && r.SubmittedAt >= since)
            })
            .ToListAsync();
        var ids = rows.Select(r => r.Id).ToList();
        var review = await _db.StudentResults.Where(r => ids.Contains(r.Assignment.ClassId))
            .Where(AdminInsights.InState(AdminInsights.States.Review, Now))
            .GroupBy(r => r.Assignment.ClassId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);

        return View(new AdminClassesViewModel
        {
            Rows = rows.Select(r => new AdminClassRow(r.Id, r.Name, r.Subject, r.AcademicYear, r.IsArchived, r.TeacherId, r.Teacher,
                                                      r.Co.Select(x => (x.TeacherId, x.FullName)).ToList(), r.Students, r.Assignments, r.Recent,
                                                      review.GetValueOrDefault(r.Id))).ToList(),
            Page = info, Q = q, Status = status
        });
    }

    // ── Student activity ──────────────────────────────────────────────────────

    // GET /Admin/Activity
    public async Task<IActionResult> Activity(Guid? studentId, Guid? classId, Guid? assignmentId, string? from, string? to,
                                              string? kind, string? outcome, int page = 1)
    {
        var (fromUtc, toUtc) = AdminInsights.DayRange(ParseDay(from), ParseDay(to));
        kind = AdminInsights.Actions.Any(a => a.Key == kind) ? kind : null;
        outcome = AdminInsights.Outcomes.Any(o => o.Key == outcome) ? outcome : null;
        var feed = await _insights.FeedAsync(new AdminInsights.FeedFilter
        {
            StudentId = studentId, ClassId = classId, AssignmentId = assignmentId, FromUtc = fromUtc, ToUtc = toUtc,
            Action = kind, Outcome = outcome
        }, page);

        var assignments = _db.Assignments.AsNoTracking().Where(a => a.Status != AssignmentStatus.Draft);
        if (classId is { } c) assignments = assignments.Where(a => a.ClassId == c);
        return View(new AdminActivityViewModel
        {
            Feed = feed, Page = PageInfo.For(feed.PageNumber, feed.Total, AdminInsights.PageSize),
            Classes = await _insights.ClassOptionsAsync(),
            Assignments = (await assignments.OrderBy(a => a.Title).Take(300).Select(a => new { a.Id, a.Title }).ToListAsync())
                          .Select(a => (a.Id, a.Title)).ToList(),
            StudentId = studentId,
            StudentName = studentId is { } s ? await _db.Users.Where(u => u.Id == s).Select(u => u.FullName).FirstOrDefaultAsync() : null,
            ClassId = classId, AssignmentId = assignmentId, From = ParseDay(from) is { } f ? Day(f) : null, To = ParseDay(to) is { } t ? Day(t) : null,
            Action = kind, Outcome = outcome
        });
    }

    // ── Reports ───────────────────────────────────────────────────────────────

    // GET /Admin/Reports
    public async Task<IActionResult> Reports(string? period, Guid? classId)
    {
        var scope = AdminInsights.ResolveScope(period, classId, Now);
        var classes = await _insights.ReportAsync(scope, Now);
        var totals = AdminInsights.PairStates.Order.ToDictionary(s => s, s => classes.Sum(c => c.ByState.GetValueOrDefault(s)));
        return View(new AdminReportsViewModel { Scope = scope, Classes = classes, ClassOptions = await _insights.ClassOptionsAsync(), Totals = totals });
    }

    // ── System ────────────────────────────────────────────────────────────────

    // GET /Admin/System
    public async Task<IActionResult> System(string? period)
    {
        var scope = AdminInsights.ResolveScope(period ?? "7d", null, Now);
        var assembly = typeof(AdminController).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString() ?? "";
        DateTime? built = null;
        try { built = global::System.IO.File.GetLastWriteTimeUtc(assembly.Location); } catch (Exception) { /* unknown */ }

        var ready = await Readiness.DatabaseReadyAsync(_db);
        var pending = ready ? (await _db.Database.GetPendingMigrationsAsync()).Count() : 0;
        var applied = ready ? (await _db.Database.GetAppliedMigrationsAsync()).LastOrDefault() : null;

        var failed = await _insights.SubmissionsAsync(new AdminInsights.SubmissionFilter { State = AdminInsights.States.Failed }, 1, Now);

        var calls = await _db.AiCallLogs.AsNoTracking().Where(l => l.CreatedAt >= scope.FromUtc && l.CreatedAt <= scope.ToUtc)
            .Select(l => new { l.Id, l.Stage, l.Model, l.Succeeded, l.Failure, l.Cost, l.DurationMs, l.CreatedAt, l.GenerationId })
            .ToListAsync();
        var stages = calls.GroupBy(c => c.Stage).Select(g => new AdminAiStage(g.Key, g.Count(), g.Count(x => !x.Succeeded),
                                                                               g.Sum(x => x.Cost ?? 0m), (int)g.Average(x => x.DurationMs)))
                          .OrderByDescending(s => s.Calls).ToList();
        var aiFailures = calls.Where(c => !c.Succeeded).OrderByDescending(c => c.CreatedAt).Take(10)
            .Select(c => new AdminAiFailure(c.CreatedAt, c.Stage, c.Model, c.Failure ?? "unknown", c.Id, c.GenerationId)).ToList();

        var imports = await _db.CambridgeImports.AsNoTracking()
            .Select(i => new { i.Id, i.SyllabusCode, i.Component, i.Variant, i.Session, i.Year, i.OwnerId, i.PaperStage, i.MarkSchemeStage, i.TopicStage,
                               i.PaperError, i.MarkSchemeError, i.TopicError, i.CreatedAt, i.UpdatedAt })
            .ToListAsync();
        string StateOf(ImportStage p, ImportStage m, ImportStage t)
            => p == ImportStage.Failed || m == ImportStage.Failed || t == ImportStage.Failed ? "failed"
             : p == ImportStage.Running || m == ImportStage.Running || t == ImportStage.Running ? "running" : "ok";
        var owners = await _db.Users.Where(u => imports.Select(i => i.OwnerId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);
        static string? Safe(string? e) => string.IsNullOrWhiteSpace(e) ? null : (e.Length > 160 ? e[..160] + "…" : e);
        var importRows = imports
            .Select(i =>
            {
                var state = StateOf(i.PaperStage, i.MarkSchemeStage, i.TopicStage);
                var stage = i.PaperStage == ImportStage.Failed || i.PaperStage == ImportStage.Running ? "Question Paper"
                          : i.MarkSchemeStage == ImportStage.Failed || i.MarkSchemeStage == ImportStage.Running ? "Mark Scheme"
                          : i.TopicStage == ImportStage.Failed || i.TopicStage == ImportStage.Running ? "Topics" : "—";
                var label = i.Component is null ? i.SyllabusCode : $"{i.SyllabusCode}/{i.Component}{i.Variant}";
                if (i.Session is not null || i.Year is not null) label += $" · {i.Session} {i.Year}".TrimEnd();
                return new AdminImportRow(i.Id, label, owners.GetValueOrDefault(i.OwnerId) ?? "—", stage, state,
                                          Safe(i.PaperError ?? i.MarkSchemeError ?? i.TopicError), i.UpdatedAt ?? i.CreatedAt);
            }).ToList();

        return View(new AdminSystemViewModel
        {
            Scope = scope, DatabaseReady = ready, PendingMigrations = pending, LastMigration = applied,
            AppVersion = version.Split('+')[0], BuiltAt = built, TimeZone = SchoolTime.Label,
            MarkingRunning = await _db.StudentResults.Where(AdminInsights.InState(AdminInsights.States.Marking, Now)).CountAsync(),
            MarkingFailed = failed.Rows.Take(10).ToList(), MarkingFailedTotal = failed.Total,
            LoggedFailures = ActivityLog.ReadRecent(_env, a => a is "SubmitFailed" or "SubmitRejected" or "SubmitGradingFailed", 15),
            AiCalls = calls.Count, AiFailed = calls.Count(c => !c.Succeeded), AiCost = calls.Sum(c => c.Cost ?? 0m),
            AiStages = stages, AiFailures = aiFailures,
            ImportCounts = importRows.GroupBy(r => r.State).ToDictionary(g => g.Key, g => g.Count()),
            Imports = importRows.Where(r => r.State != "ok").OrderByDescending(r => r.At).Take(10).ToList(),
            SyllabusVersions = await _db.SyllabusVersions.CountAsync(),
            SyllabusPublished = await _db.SyllabusVersions.CountAsync(v => v.Status == SyllabusVersionStatus.Published)
        });
    }
}
