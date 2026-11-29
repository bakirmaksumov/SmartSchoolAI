using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>A first administrator from the server's settings: created once, new accounts only, password changed at first sign-in.</summary>
public class AdminBootstrapTests : IDisposable
{
    private readonly TestDbContextFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    private static IConfiguration Config(string? email, string? password, string? name = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Admin:BootstrapEmail"] = email, ["Admin:BootstrapPassword"] = password, ["Admin:BootstrapName"] = name,
        }).Build();

    [Fact]
    public async Task Creates_a_new_administrator_who_must_change_the_password()
    {
        var outcome = await AdminBootstrap.ApplyAsync(_factory.Context, Config(" New.Admin@School.Test ", "a-long-temporary-pass", "Head of Maths"));
        Assert.Equal(AdminBootstrap.Outcome.Created, outcome);
        var u = await _factory.Context.Users.Include(x => x.Role).SingleAsync(x => x.Email == "new.admin@school.test");
        Assert.Equal((Role.Admin, true, true, "Head of Maths"), (u.Role.Name, u.IsActive, u.MustChangePassword, u.FullName));
        Assert.True(PasswordHasher.Verify("a-long-temporary-pass", u.PasswordHash));

        // A restart with the settings still there changes nothing.
        Assert.Equal(AdminBootstrap.Outcome.AlreadyExists,
            await AdminBootstrap.ApplyAsync(_factory.Context, Config("new.admin@school.test", "another-long-password")));
        Assert.True(PasswordHasher.Verify("a-long-temporary-pass", (await _factory.Context.Users.SingleAsync(x => x.Email == "new.admin@school.test")).PasswordHash));
    }

    [Fact]
    public async Task An_existing_account_is_never_taken_over()
    {
        var teacherRole = await _factory.Context.Roles.FirstAsync(r => r.Name == Role.Teacher);
        _factory.Context.Users.Add(new User { Email = "teacher@school.test", PasswordHash = PasswordHasher.Hash("teachers-own-pass"), FullName = "T", RoleId = teacherRole.Id });
        await _factory.Context.SaveChangesAsync();

        Assert.Equal(AdminBootstrap.Outcome.AlreadyExists,
            await AdminBootstrap.ApplyAsync(_factory.Context, Config("Teacher@School.test", "a-long-temporary-pass")));
        var t = await _factory.Context.Users.Include(x => x.Role).SingleAsync(x => x.Email == "teacher@school.test");
        Assert.Equal(Role.Teacher, t.Role.Name);
        Assert.True(PasswordHasher.Verify("teachers-own-pass", t.PasswordHash));
    }

    [Theory]
    [InlineData(null, null, AdminBootstrap.Outcome.NotConfigured)]
    [InlineData("admin@school.test", "short", AdminBootstrap.Outcome.Invalid)]
    [InlineData("not-an-email", "a-long-temporary-pass", AdminBootstrap.Outcome.Invalid)]
    [InlineData("admin@school.test", null, AdminBootstrap.Outcome.Invalid)]
    public async Task Nothing_is_created_without_valid_settings(string? email, string? password, AdminBootstrap.Outcome expected)
    {
        var before = await _factory.Context.Users.CountAsync();
        Assert.Equal(expected, await AdminBootstrap.ApplyAsync(_factory.Context, Config(email, password)));
        Assert.Equal(before, await _factory.Context.Users.CountAsync());
    }
}
