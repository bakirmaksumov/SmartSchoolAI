using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace SmartSchoolAI.Services;

/// <summary>
/// The "Show me how" demo is on for one signed-in student, for a short time. The cookie names the student and
/// expires by itself, so it can never lock anyone out: another person signing in on the same computer, a closed
/// tab or a forgotten Exit all end the demo.
/// </summary>
public sealed class StudentSimulatorMode
{
    public const string CookieName = "SmartSchoolAI.StudentSimulator";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private readonly ITimeLimitedDataProtector _protector;

    public StudentSimulatorMode(IDataProtectionProvider dataProtection)
    {
        _protector = dataProtection.CreateProtector("SmartSchoolAI.StudentSimulatorMode.v2").ToTimeLimitedDataProtector();
    }

    public void Start(HttpContext context)
    {
        var userId = UserId(context);
        if (userId is null) return;
        context.Response.Cookies.Append(CookieName, _protector.Protect(userId, Lifetime), new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            Path = "/",
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            MaxAge = Lifetime
        });
    }

    public void Stop(HttpContext context)
    {
        context.Response.Cookies.Delete(CookieName, new CookieOptions
        {
            Path = "/",
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps
        });
    }

    /// <summary>The demo is on only for the student who started it, and only until it expires.</summary>
    public bool IsActive(HttpContext context)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var value))
            return false;

        var userId = UserId(context);
        if (userId is null) return false;
        try
        {
            return _protector.Unprotect(value) == userId;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public bool HasCookie(HttpContext context) => context.Request.Cookies.ContainsKey(CookieName);

    private static string? UserId(HttpContext context)
        => context.User.Identity?.IsAuthenticated == true ? context.User.FindFirstValue(ClaimTypes.NameIdentifier) : null;
}
