using System.Globalization;
using SmartSchoolAI.Services.I18n;

namespace SmartSchoolAI.Middleware;

/// <summary>
/// Sets the language of each request from the "lang" cookie (written by the language switcher and at sign-in from
/// the user's saved choice); English when there is none. Only the UI culture changes: the formatting culture stays
/// invariant, so numbers, dates and everything parsed from forms behave the same in every language.
/// </summary>
public sealed class LanguageMiddleware
{
    private readonly RequestDelegate _next;
    public LanguageMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var code = context.Request.Cookies[UiText.CookieName];
        var language = UiText.IsSupported(code) ? code! : UiText.English;
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = UiText.Culture(language);
        try { await _next(context); }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    /// <summary>Writes the language cookie (one year, readable by the page scripts, same site only).</summary>
    public static void Remember(HttpResponse response, string language) =>
        response.Cookies.Append(UiText.CookieName, language, new CookieOptions
        {
            Expires = DateTimeOffset.UtcNow.AddYears(1),
            IsEssential = true,
            HttpOnly = false,
            SameSite = SameSiteMode.Lax,
            Secure = response.HttpContext.Request.IsHttps,
            Path = "/",
        });
}
