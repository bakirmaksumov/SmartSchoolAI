using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using SmartSchoolAI.Data;
using SmartSchoolAI.Middleware;
using SmartSchoolAI.Services.I18n;

namespace SmartSchoolAI.Controllers;

/// <summary>The language switcher (EN / UZ / RU in the top bar and on the sign-in page).</summary>
public class LanguageController : Controller
{
    private readonly AppDbContext _db;
    public LanguageController(AppDbContext db) => _db = db;

    // POST /Language/Set — remembers the choice in a cookie and, for a signed-in user, in their profile so it follows
    // them to another computer. Returns to the page it was chosen on (a local address only).
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Set(string lang, string? returnUrl)
    {
        if (!UiText.IsSupported(lang)) lang = UiText.English;
        LanguageMiddleware.Remember(Response, lang);

        if (User.Identity?.IsAuthenticated == true
            && Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            && await _db.Users.FindAsync(id) is { } user)
        {
            user.Language = lang;
            user.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        return LocalRedirect(!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }

    // GET /Language/Choose — the EN / UZ / RU links of the sign-in pages, before anyone has signed in: only the
    // browser's cookie changes (nothing is saved to an account here); signing in keeps it in a new user's profile.
    [HttpGet]
    public IActionResult Choose(string lang, string? returnUrl)
    {
        LanguageMiddleware.Remember(Response, UiText.IsSupported(lang) ? lang : UiText.English);
        return LocalRedirect(!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }
}
