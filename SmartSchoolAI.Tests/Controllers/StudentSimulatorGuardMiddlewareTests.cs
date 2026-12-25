using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSchoolAI.Middleware;
using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Controllers;

public class StudentSimulatorGuardMiddlewareTests
{
    private static readonly StudentSimulatorMode Mode = new(new EphemeralDataProtectionProvider());
    private const string Alice = "11111111-1111-1111-1111-111111111111";
    private const string Bob   = "22222222-2222-2222-2222-222222222222";

    private static ClaimsPrincipal Student(string id)
        => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id) }, "Cookies"));

    /// <summary>The demo cookie as <see cref="StudentSimulatorMode.Start"/> writes it for this student.</summary>
    private static string CookieFor(string id)
    {
        var start = new DefaultHttpContext { User = Student(id) };
        Mode.Start(start);
        var header = start.Response.Headers.SetCookie.ToString();
        return header[..header.IndexOf(';')];
    }

    private static async Task<(HttpContext Context, bool Reached)> Run(
        string method, string path, string? cookieOf, string user = Alice, string? fetchMode = null, string accept = "*/*")
    {
        var context = new DefaultHttpContext { User = Student(user) };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers.Accept = accept;
        if (fetchMode is not null) context.Request.Headers["Sec-Fetch-Mode"] = fetchMode;
        if (cookieOf is not null) context.Request.Headers.Cookie = CookieFor(cookieOf);
        var reached = false;
        var guard = new StudentSimulatorGuardMiddleware(_ => { reached = true; return Task.CompletedTask; }, Mode,
                                                        NullLogger<StudentSimulatorGuardMiddleware>.Instance);
        await guard.InvokeAsync(context);
        return (context, reached);
    }

    private static bool CookieRemoved(HttpContext c)
        => c.Response.Headers.SetCookie.ToString().Contains(StudentSimulatorMode.CookieName + "=;");

    [Theory]
    [InlineData("POST", "/Student/JoinClass", null)]
    [InlineData("POST", "/Student/SaveDraft", "navigate")]
    [InlineData("GET", "/Student/Chat", "cors")]
    [InlineData("GET", "/Student/Chat", null)]
    public async Task During_the_demo_requests_from_the_page_are_refused(string method, string path, string? mode)
    {
        var (c, reached) = await Run(method, path, Alice, fetchMode: mode);

        Assert.False(reached);
        Assert.Equal(403, c.Response.StatusCode);
    }

    [Fact]
    public async Task The_demo_pages_themselves_are_served()
    {
        Assert.True((await Run("GET", "/Student/Simulator", Alice)).Reached);
        Assert.True((await Run("GET", "/Student/ExitSimulator", Alice)).Reached);
    }

    [Theory]
    [InlineData("navigate", "*/*")]                    // Back, a typed address, another tab (HTTPS / localhost)
    [InlineData(null, "text/html,application/xhtml+xml")] // the same on plain HTTP, where Sec-Fetch-* is not sent
    public async Task Opening_any_other_page_ends_the_demo_instead_of_locking_the_student_out(string? mode, string accept)
    {
        var (c, reached) = await Run("GET", "/Student/Classes", Alice, fetchMode: mode, accept: accept);

        Assert.True(reached);
        Assert.True(CookieRemoved(c));
    }

    [Fact]
    public async Task Signing_out_always_works_and_ends_the_demo()
    {
        var (c, reached) = await Run("POST", "/Auth/Logout", Alice);

        Assert.True(reached);
        Assert.True(CookieRemoved(c));
    }

    [Fact]
    public async Task Another_student_on_the_same_computer_is_not_held_by_the_first_ones_demo()
    {
        var (c, reached) = await Run("POST", "/Student/JoinClass", Alice, user: Bob);

        Assert.True(reached);
        Assert.True(CookieRemoved(c));
    }

    [Fact]
    public async Task Without_the_demo_nothing_is_touched()
    {
        var (c, reached) = await Run("POST", "/Student/JoinClass", cookieOf: null);

        Assert.True(reached);
        Assert.Empty(c.Response.Headers.SetCookie.ToString());
    }

    [Fact]
    public void The_demo_cookie_expires_by_itself()
    {
        var start = new DefaultHttpContext { User = Student(Alice) };
        Mode.Start(start);

        Assert.Contains("max-age=1800", start.Response.Headers.SetCookie.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
