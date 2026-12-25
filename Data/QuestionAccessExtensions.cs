using System.Security.Claims;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Data;

/// <summary>
/// The Content Library's sharing rule in one place: a teacher may use their own questions, the ones another teacher
/// shared with everyone ("Make visible to other teachers", <see cref="Question.IsPublic"/>), and every question of a
/// colleague who teaches a class with them (the class's owner and its co-teachers see each other's libraries).
/// Anyone else's private question is invisible — listing it, opening it or adding it to an assignment all go through
/// here. Changing or deleting a question stays with its author.
/// </summary>
public static class QuestionAccessExtensions
{
    /// <summary>Who owns a library question: questions store their author's email.</summary>
    public static string LibraryOwnerKey(this ClaimsPrincipal user)
        => user.FindFirstValue(ClaimTypes.Email) ?? user.Identity?.Name ?? "guest";

    public static IQueryable<Question> UsableBy(this IQueryable<Question> questions, AppDbContext db, ClaimsPrincipal user)
    {
        var ownerKey = user.LibraryOwnerKey();
        var colleagues = ColleagueEmails(db, user);
        return questions.Where(q => q.CreatedByEmail == ownerKey || q.IsPublic || colleagues.Contains(q.CreatedByEmail));
    }

    /// <summary>The emails of the teachers who share at least one class with this one (owner or co-teacher).</summary>
    public static IQueryable<string> ColleagueEmails(AppDbContext db, ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var me))
            return db.Users.Where(u => false).Select(u => u.Email);
        var classIds = db.Classes.Where(c => c.TeacherId == me || c.CoTeachers.Any(ct => ct.TeacherId == me)).Select(c => c.Id);
        var teacherIds = db.Classes.Where(c => classIds.Contains(c.Id)).Select(c => c.TeacherId)
            .Concat(db.ClassTeachers.Where(ct => classIds.Contains(ct.ClassId)).Select(ct => ct.TeacherId));
        return db.Users.Where(u => u.Id != me && teacherIds.Contains(u.Id)).Select(u => u.Email);
    }
}
