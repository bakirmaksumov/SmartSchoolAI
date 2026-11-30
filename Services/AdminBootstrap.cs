using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services;

/// <summary>
/// Creates an administrator on start from the server's own settings, for an installation where nobody can sign in as
/// admin: <c>Admin:BootstrapEmail</c> and <c>Admin:BootstrapPassword</c> (environment variables
/// <c>Admin__BootstrapEmail</c>, <c>Admin__BootstrapPassword</c>; optional <c>Admin__BootstrapName</c>).
/// <list type="bullet">
/// <item>Only a new account is created. An email that already exists is never changed — no other account can be
/// taken over or have its password replaced this way.</item>
/// <item>The account must change its password at the first sign-in, so the bootstrap password stops working at once.</item>
/// <item>Nothing happens while the settings are absent; they should be removed after the first sign-in.</item>
/// </list>
/// The password is never logged.
/// </summary>
public static class AdminBootstrap
{
    public const int MinPasswordLength = 12;

    public enum Outcome { NotConfigured, Invalid, AlreadyExists, Created }

    public static async Task<Outcome> ApplyAsync(AppDbContext db, IConfiguration config, ILogger? logger = null)
    {
        var email = config["Admin:BootstrapEmail"]?.Trim().ToLowerInvariant();
        var password = config["Admin:BootstrapPassword"];
        if (string.IsNullOrEmpty(email) && string.IsNullOrEmpty(password)) return Outcome.NotConfigured;

        if (string.IsNullOrEmpty(email) || !MailAddress.TryCreate(email, out _) || string.IsNullOrEmpty(password)
            || password.Length < MinPasswordLength)
        {
            logger?.LogWarning("Admin bootstrap skipped: Admin:BootstrapEmail must be an email address and " +
                               "Admin:BootstrapPassword at least {Min} characters.", MinPasswordLength);
            return Outcome.Invalid;
        }

        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email))
        {
            logger?.LogWarning("Admin bootstrap: an account {Email} already exists and was not changed. " +
                               "Use a new email, and remove the Admin:Bootstrap settings once you can sign in.", email);
            return Outcome.AlreadyExists;
        }

        var role = await db.Roles.FirstAsync(r => r.Name == Role.Admin);
        db.Users.Add(new User
        {
            Email = email,
            PasswordHash = PasswordHasher.Hash(password),
            FullName = string.IsNullOrWhiteSpace(config["Admin:BootstrapName"]) ? "Administrator" : config["Admin:BootstrapName"]!.Trim(),
            RoleId = role.Id,
            IsActive = true,
            MustChangePassword = true,
        });
        await db.SaveChangesAsync();
        logger?.LogWarning("Admin bootstrap: administrator {Email} created. They must change the password at the first " +
                           "sign-in. Remove the Admin:Bootstrap settings from the server now.", email);
        return Outcome.Created;
    }
}
