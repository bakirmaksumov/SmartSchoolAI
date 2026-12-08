using SmartSchoolAI.Services;

namespace SmartSchoolAI.Middleware;

/// <summary>
/// While the "Show me how" demo is on, nothing the demo page sends can change data: every request except the demo's
/// own pages is refused. Opening any other page in the browser (Back, a typed address, another tab, signing out)
/// ends the demo instead of being refused, so a student is never locked out of the app.
/// </summary>
public sealed class StudentSimulatorGuardMiddleware
{
    private readonly RequestDelegate _next;
    private readonly StudentSimulatorMode _simulatorMode;
    private readonly ILogger<StudentSimulatorGuardMiddleware> _logger;

    public StudentSimulatorGuardMiddleware(
        RequestDelegate next,
        StudentSimulatorMode simulatorMode,
        ILogger<StudentSimulatorGuardMiddleware> logger)
    {
        _next = next;
        _simulatorMode = simulatorMode;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_simulatorMode.HasCookie(context) || IsSimulatorPageRequest(context.Request))
        {
            await _next(context);
            return;
        }

        // A cookie left by someone else, or expired: it means nothing, remove it.
        if (!_simulatorMode.IsActive(context) || IsSignOut(context.Request) || IsPageNavigation(context.Request))
        {
            _simulatorMode.Stop(context);
            await _next(context);
            return;
        }

        _logger.LogWarning(
            "Blocked {Method} {Path} while the student page simulator is active",
            context.Request.Method,
            context.Request.Path);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync("This request is blocked while the student simulator is active.");
    }

    private static bool IsSimulatorPageRequest(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method))
            return false;

        var path = request.Path.Value;
        return string.Equals(path, "/Student/Simulator", StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, "/Student/ExitSimulator", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSignOut(HttpRequest request)
        => string.Equals(request.Path.Value?.TrimEnd('/'), "/Auth/Logout", StringComparison.OrdinalIgnoreCase);

    /// <summary>The browser opening a page (not a script or a form on the demo page). Browsers send
    /// Sec-Fetch-Mode only over HTTPS and to localhost; on plain HTTP a GET that asks for HTML is a page.</summary>
    private static bool IsPageNavigation(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method))
            return false;

        var mode = request.Headers["Sec-Fetch-Mode"].ToString();
        if (mode.Length > 0)
            return string.Equals(mode, "navigate", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(request.Headers["Sec-Fetch-Dest"].ToString(), "iframe", StringComparison.OrdinalIgnoreCase);

        return request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }
}
