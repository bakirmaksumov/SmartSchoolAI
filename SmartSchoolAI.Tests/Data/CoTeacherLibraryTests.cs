using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Data;

/// <summary>
/// Teachers who share a class (its owner and its co-teachers) see each other's Content Library; a teacher with no class
/// in common sees only what was shared with everyone, and leaving the class ends the access.
/// </summary>
public class CoTeacherLibraryTests : IDisposable
{
    private readonly TestDbContextFactory _factory = new();
    public void Dispose() => _factory.Dispose();
    private AppDbContext Db => _factory.Context;

    private async Task<User> TeacherAsync(string email)
    {
        var role = await Db.Roles.FirstAsync(r => r.Name == Role.Teacher);
        var u = new User { Email = email, PasswordHash = "x", FullName = email, RoleId = role.Id };
        Db.Users.Add(u);
        await Db.SaveChangesAsync();
        return u;
    }

    private async Task<Question> QuestionAsync(User author, string title, bool isPublic = false)
    {
        var q = new Question { Title = title, AnswerKey = "1", CreatedByEmail = author.Email, IsPublic = isPublic };
        Db.Questions.Add(q);
        await Db.SaveChangesAsync();
        return q;
    }

    private static ClaimsPrincipal As(User u) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim(ClaimTypes.Email, u.Email)
    }, "test"));

    private Task<List<string>> Visible(User u)
        => Db.Questions.UsableBy(Db, As(u)).OrderBy(q => q.Title).Select(q => q.Title).ToListAsync();

    [Fact]
    public async Task Owner_and_co_teacher_see_each_others_questions_a_stranger_does_not()
    {
        var owner = await TeacherAsync("owner@school.test");
        var co = await TeacherAsync("co@school.test");
        var stranger = await TeacherAsync("stranger@school.test");
        var cls = new Class { Name = "9A", Subject = "Math", AcademicYear = "2026", InviteCode = "ABC123", TeacherId = owner.Id };
        Db.Classes.Add(cls);
        Db.ClassTeachers.Add(new ClassTeacher { ClassId = cls.Id, TeacherId = co.Id });
        await Db.SaveChangesAsync();
        await QuestionAsync(owner, "Owner's");
        await QuestionAsync(co, "Co's");
        await QuestionAsync(stranger, "Stranger's");
        await QuestionAsync(stranger, "Stranger's shared", isPublic: true);

        Assert.Equal(new[] { "Co's", "Owner's", "Stranger's shared" }, await Visible(owner));
        Assert.Equal(new[] { "Co's", "Owner's", "Stranger's shared" }, await Visible(co));
        Assert.Equal(new[] { "Stranger's", "Stranger's shared" }, await Visible(stranger));

        // The co-teacher leaves the class: the libraries are private again.
        Db.ClassTeachers.RemoveRange(Db.ClassTeachers);
        await Db.SaveChangesAsync();
        Assert.Equal(new[] { "Owner's", "Stranger's shared" }, await Visible(owner));
        Assert.Equal(new[] { "Co's", "Stranger's shared" }, await Visible(co));
    }

    [Fact]
    public async Task Two_co_teachers_of_the_same_class_see_each_other()
    {
        var owner = await TeacherAsync("o2@school.test");
        var a = await TeacherAsync("a@school.test");
        var b = await TeacherAsync("b@school.test");
        var cls = new Class { Name = "10B", Subject = "Math", AcademicYear = "2026", InviteCode = "XYZ789", TeacherId = owner.Id };
        Db.Classes.Add(cls);
        Db.ClassTeachers.AddRange(new ClassTeacher { ClassId = cls.Id, TeacherId = a.Id }, new ClassTeacher { ClassId = cls.Id, TeacherId = b.Id });
        await Db.SaveChangesAsync();
        await QuestionAsync(b, "B's");
        Assert.Equal(new[] { "B's" }, await Visible(a));
    }
}
