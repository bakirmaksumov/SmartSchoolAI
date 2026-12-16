using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SmartSchoolAI.Data;

namespace SmartSchoolAI.Services;

/// <summary>
/// Ends the sessions of an account that was deactivated (or removed) while it was signed in. The sign-in cookie lasts
/// hours; without this check a deactivated user would keep working until it expired. Each request looks the account up
/// at most every <see cref="CheckEvery"/>; deactivating an account forgets its cached answer, so it applies at once.
/// </summary>
public static class AccountStatusGuard
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);
    private static string Key(Guid id) => $"account-active:{id}";

    /// <summary>
    /// A short fingerprint of the password hash, carried in the sign-in cookie. A new password (changed by the user,
    /// reset by an administrator or a teacher) gives a new fingerprint, and every session signed in with the old
    /// password ends: a stolen or forgotten session does not outlive the password it was opened with.
    /// </summary>
    public const string PasswordStampClaim = "pwd_stamp";

    public static string PasswordStamp(string passwordHash) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(passwordHash)))[..16];

    private sealed record State(bool Active, string Stamp);

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var idText = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idText, out var id)) return;

        var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
        if (!cache.TryGetValue(Key(id), out State? state) || state is null)
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var row = await db.Users.AsNoTracking().Where(u => u.Id == id)
                .Select(u => new { u.IsActive, u.PasswordHash }).FirstOrDefaultAsync();
            state = new State(row?.IsActive == true, row is null ? "" : PasswordStamp(row.PasswordHash));
            cache.Set(Key(id), state, CheckEvery);
        }
        // Cookies issued before the fingerprint existed carry none; they expire on their own.
        var stamp = context.Principal!.FindFirstValue(PasswordStampClaim);
        if (state.Active && (stamp is null || stamp == state.Stamp)) return;

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    /// <summary>Call after an account's status changes, so the next request checks it again.</summary>
    public static void Forget(IMemoryCache cache, Guid userId) => cache.Remove(Key(userId));
}

/// <summary>Readiness: the app is serving and can reach its database. Used by /health/ready and the admin System page.</summary>
public static class Readiness
{
    public static async Task<bool> DatabaseReadyAsync(AppDbContext db, CancellationToken ct = default)
    {
        try { return await db.Database.CanConnectAsync(ct); }
        catch (Exception) { return false; }
    }
}
