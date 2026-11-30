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

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var idText = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idText, out var id)) return;

        var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
        if (!cache.TryGetValue(Key(id), out bool active))
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            active = await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.IsActive);
            cache.Set(Key(id), active, CheckEvery);
        }
        if (active) return;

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
