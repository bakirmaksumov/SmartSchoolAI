using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Services;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Every date is typed and shown on the school's clock, whatever time zone the server runs in.
SchoolTime.Configure(builder.Configuration["School:TimeZone"]);

// ── Services ──────────────────────────────────────────────────────────────────

builder.Services.AddControllersWithViews();
builder.Services.AddSingleton<StudentSimulatorMode>();

// Database — SQLite (swap UseSqlite for UseNpgsql to migrate to PostgreSQL later)
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Default")));

// Domain services
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<PdfImportService>();
builder.Services.AddScoped<SyllabusService>();
builder.Services.AddScoped<ICambridgeAiReader, OpenRouterCambridgeReader>();
builder.Services.AddScoped<CambridgeImportService>();
builder.Services.AddScoped<NotificationService>();
// Checking student work: photo reading (OpenRouter:Grading:RecognitionModel) and marking
// (OpenRouter:Grading:GradingModel). Every call is logged with its tokens and cost; finished stages are stored.
builder.Services.AddSingleton<GradingModels>();
builder.Services.AddSingleton(sp => new AiUsageRecorder(
    () => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
              .UseSqlite(builder.Configuration.GetConnectionString("Default")).Options),
    sp.GetRequiredService<ILogger<AiUsageRecorder>>()));
builder.Services.AddScoped<OpenRouterClient>();
builder.Services.AddScoped<AiMarkingService>();
builder.Services.AddScoped<HandwritingAnalysisService>();
builder.Services.AddScoped<AnswerGradingService>();
builder.Services.AddScoped<TranslationService>();
// Interface in English, Uzbek and Russian (Data/I18n/*.json); the language of a request comes from LanguageMiddleware.
builder.Services.AddSingleton<SmartSchoolAI.Services.I18n.UiText>();
// Content (questions, exercises, feedback) into Uzbek / Russian by the AI with the maths glossary; kept in the database.
builder.Services.AddSingleton<SmartSchoolAI.Services.I18n.MathGlossary>();
builder.Services.AddSingleton<SmartSchoolAI.Services.I18n.MaterialText>();
builder.Services.AddScoped<SmartSchoolAI.Services.I18n.ContentTranslator>();
builder.Services.AddScoped<GradingService>();
builder.Services.AddScoped<AnalyticsService>();
builder.Services.AddScoped<ClassStatisticsService>();
builder.Services.AddScoped<AssignmentDistributionService>();
builder.Services.AddScoped<SubmissionService>();
// The student's actions per attempt (copy / paste, hints, the AI tutor) for the teacher's Activity tab, and the daily
// clean-up of details past ActivityLog:DetailRetentionDays.
builder.Services.AddScoped<ActivityLogService>();
// The administrator's school-wide numbers, lists and activity feed.
builder.Services.AddScoped<AdminInsights>();
// A* Math: the chapters (content loaded once) and students' saved progress.
builder.Services.AddSingleton<SmartSchoolAI.Services.AMath.AMathCatalog>();
builder.Services.AddScoped<SmartSchoolAI.Services.AMath.AMathProgressService>();
builder.Services.AddScoped<SmartSchoolAI.Services.AMath.ExitTestService>();
builder.Services.AddScoped<SmartSchoolAI.Services.AMath.ExerciseProgressService>();
builder.Services.AddMemoryCache();
builder.Services.AddHostedService<ActivityRetentionSweep>();
// Marks submissions whose AI marking was cut short by a restart (GradingPending still set).
builder.Services.AddHostedService<PendingMarkingSweep>();
builder.Services.AddScoped<ReCaptchaService>();
builder.Services.AddSingleton<GenerationJobTracker>();
builder.Services.AddHttpClient();

// Cookie-based authentication
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath          = "/Auth/Login";
        options.LogoutPath         = "/Auth/Logout";
        options.AccessDeniedPath   = "/Auth/Login";
        options.ExpireTimeSpan     = TimeSpan.FromHours(8);
        options.Cookie.HttpOnly    = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        // A deactivated account is signed out on its next request, not when its cookie expires.
        options.Events.OnValidatePrincipal = AccountStatusGuard.ValidateAsync;
    });

builder.Services.AddAuthorization();

// ChatStream posts a JSON body (not a form), so the antiforgery token has to
// travel as a header instead of the usual hidden form field — this just names
// which header [ValidateAntiForgeryToken] should look for.
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");

// Rate limiting — protects the login form from brute-forcing and the
// paid AI-calling endpoints (PDF/image import, grading, tutor chat) from abuse.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // A tutor request refused by the "ai" limit is still a request the student made: it goes to the attempt's
    // activity as "Limit reached". The page sends the request's id and context in headers for this.
    options.OnRejected = async (context, _) =>
    {
        var http = context.HttpContext;
        if (!http.Request.Path.StartsWithSegments("/Student/ChatStream") || !http.User.IsInRole("Student")) return;
        var h = http.Request.Headers;
        if (!Guid.TryParse(h["X-Activity-Id"], out var requestId) || !Guid.TryParse(h["X-Activity-Assignment"], out var assignmentId)) return;
        var studentId = Guid.Parse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var log = http.RequestServices.GetRequiredService<ActivityLogService>();
        var attempt = await log.CurrentAttemptAsync(assignmentId, studentId);
        int? question = int.TryParse(h["X-Activity-Question"], out var q) ? q : null;
        var kind = h["X-Activity-Kind"].ToString() switch
        {
            "hint" => SmartSchoolAI.Models.ActivityKind.HintRequested,
            "message" => SmartSchoolAI.Models.ActivityKind.TutorMessage,
            _ => SmartSchoolAI.Models.ActivityKind.TutorRequest
        };
        // Only for work the student was given (checked when the request is stored is the student's own attempt).
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        if (!await db.AssignmentStudents.AnyAsync(x => x.AssignmentId == assignmentId && x.StudentId == studentId)) return;
        var now = DateTime.UtcNow;
        if (h["X-Activity-Opened"] == "1")
            await log.RecordAsync(assignmentId, studentId, attempt, question, SmartSchoolAI.Models.ActivityKind.TutorOpened,
                                  SmartSchoolAI.Models.ActivityOutcome.Allowed, null, now.AddMilliseconds(-1));
        await log.RecordAsync(assignmentId, studentId, attempt, question, kind, SmartSchoolAI.Models.ActivityOutcome.LimitReached, requestId, now);
    };

    options.AddPolicy("login", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimit:LoginPermitLimit", 5),
            Window      = TimeSpan.FromMinutes(1),
            QueueLimit  = 0
        }));

    // Keyed by the account id (two students with the same name must not share a budget), else the IP.
    options.AddPolicy("ai", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimit:AiPermitLimit", 15),
            Window      = TimeSpan.FromMinutes(5),
            QueueLimit  = 0
        }));

    // The browser's activity batches (copy / paste / opening the tutor): small and frequent, per account.
    options.AddPolicy("activity", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    // Handing in work is never refused because the student used the answer checker a lot: it has its own budget,
    // generous enough for retries after a lost connection, per account.
    options.AddPolicy("submit", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("RateLimit:SubmitPermitLimit", 30),
            Window      = TimeSpan.FromMinutes(1),
            QueueLimit  = 0
        }));
});

// ── Pipeline ──────────────────────────────────────────────────────────────────

// Google's reCAPTCHA test keys pass every visitor: allowed for the browser tests, refused in Production.
SmartSchoolAI.Services.ReCaptchaGuard.EnsureProductionKeys(builder.Configuration, builder.Environment);

var app = builder.Build();

// The site runs behind a reverse proxy that terminates TLS and forwards plain
// HTTP to Kestrel. Without this, the app thinks every request is HTTP — so the
// login-challenge redirect (and anything else that builds an absolute URL) came
// back as http://…, silently downgrading users off HTTPS on every sign-in.
//
// ForwardedHeadersOptions only trusts X-Forwarded-* from KnownProxies/KnownNetworks,
// which default to loopback (127.0.0.1/::1) only — that's what still broke this in
// production, because the proxy isn't on loopback relative to this process. Clearing
// both lists makes the middleware trust whoever connects directly to Kestrel instead.
// That is only safe because Kestrel itself is never exposed to the internet — only
// the reverse proxy is; if that ever changes (Kestrel bound to a public interface,
// or reachable without going through the proxy), this must be scoped back down to
// the proxy's actual address, or a spoofed X-Forwarded-Proto could bypass HTTPS checks.
var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeadersOptions);

if (!app.Environment.IsDevelopment())
{
    // Belt and braces: production still saw http:// redirects even after trusting
    // ForwardedHeaders above, which means the proxy in front of this app isn't
    // sending X-Forwarded-Proto at all — so there is nothing for that middleware
    // to read. Since Kestrel is never reached except through that (always-HTTPS)
    // proxy, it's safe to just declare every request HTTPS outright instead of
    // depending on a header the proxy may or may not send.
    // Proxy:ForceHttpsScheme (default true) can be switched off for a test setup that reaches the app over plain
    // HTTP with no TLS proxy in front, such as the browser tests against the container in CI; otherwise sign-in
    // redirects point at https:// and a browser cannot follow them. Production keeps the default.
    if (builder.Configuration.GetValue("Proxy:ForceHttpsScheme", true))
    {
        app.Use((context, next) =>
        {
            context.Request.Scheme = "https";
            return next();
        });
    }

    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Baseline security headers — mitigate clickjacking, MIME-sniffing, and
// give a first line of defense against XSS even though views already encode output.
//
// connect-src additionally allows ws(s)://localhost in Development only — that's
// Visual Studio's Browser Link and dotnet-watch hot-reload channel, both of which
// open their own localhost websocket outside 'self' and are never present outside
// a local dev run.
//
// https://cdn.jsdelivr.net is required here too, not just in script-src: MathLive
// (the <math-field> editor) fetches its own sound effects and font-metrics data
// with `fetch()` at runtime rather than bundling them inline, and connect-src is
// the directive that governs fetch/XHR targets — script-src only covers the
// initial <script> tag load. Without it typing into a math-field silently does
// nothing (the keystroke handler depends on data it couldn't fetch).
//
// blob: is required for the same reason on a different library: Cropper.js
// (photo crop before OCR) re-reads the picked photo's own `blob:` object URL
// via fetch() to build its crop canvas. img-src already allows blob: — that
// only covers the <img> tag showing the photo, not Cropper's own internal
// fetch of that same URL, which connect-src governs.
// https://www.google.com/recaptcha/: reCAPTCHA v3 on the login page sends its own requests (api2/clr) from the page;
// blocked, Google sees less of the visit and the score is less reliable.
var connectSrc = app.Environment.IsDevelopment()
    ? "connect-src 'self' ws://localhost:* wss://localhost:* http://localhost:* https://cdn.jsdelivr.net https://www.google.com/recaptcha/ blob:; "
    : "connect-src 'self' https://cdn.jsdelivr.net https://www.google.com/recaptcha/ blob:; ";

var cspHeaderValue =
    "default-src 'self'; " +
    // 'unsafe-eval' is required by the Bootstrap/theme UMD bundles, which use
    // Function-based environment detection — without it their global objects
    // (e.g. window.bootstrap) never initialize and dependent UI silently breaks.
    "script-src 'self' 'unsafe-inline' 'unsafe-eval' https://cdn.jsdelivr.net https://www.google.com/recaptcha/ https://www.gstatic.com/recaptcha/; " +
    "style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net https://fonts.googleapis.com; " +
    "img-src 'self' data: blob:; " +
    "font-src 'self' data: https://cdn.jsdelivr.net https://fonts.gstatic.com; " +
    connectSrc +
    // 'self' is required alongside recaptcha.google.com: the "create question from
    // scratch" modal on /Assignments/Edit embeds /ContentLibrary/Create in an
    // <iframe> to reuse its existing form rather than duplicate it. frame-src is
    // stated explicitly here, so it does NOT fall back to default-src 'self' the
    // way an unset directive would — without listing 'self' too, the browser
    // refuses to let this page frame even its own same-origin content, and the
    // embed renders as a blocked/blank pane ("This content is blocked").
    "frame-src 'self' https://www.google.com/recaptcha/; " +
    // 'self', not 'none': this is the mirror rule, on the framed page's own
    // response — /ContentLibrary/Create must allow a same-origin parent to frame
    // IT, which 'none' would also refuse. 'self' still blocks every other site
    // from framing this app (the actual clickjacking defense) while allowing this
    // one legitimate same-origin use.
    "frame-ancestors 'self'; " +
    // MathLive starts its speech/compute helpers in a Web Worker built from a blob: URL; without
    // worker-src the browser falls back to script-src, which does not allow blob:, and logs a CSP error.
    "worker-src 'self' blob:";

app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    // SAMEORIGIN mirrors the CSP frame-ancestors 'self' above for browsers that
    // only understand the older header — see the comment on frame-ancestors.
    context.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    context.Response.Headers.Append("Content-Security-Policy", cspHeaderValue);
    await next();
});

app.UseHttpsRedirection();
app.UseStaticFiles();
// The interface language of the request (cookie "lang"; English by default). UI culture only.
app.UseMiddleware<SmartSchoolAI.Middleware.LanguageMiddleware>();
app.UseRouting();
app.UseAuthentication();   // must come before UseAuthorization and the rate limiter
// Pages for a signed-in user are never kept by the browser, so Back after logout or after another person
// signs in on the same computer does not show the previous user's page from memory.
app.UseMiddleware<SmartSchoolAI.Middleware.NoStoreForSignedInMiddleware>();
app.UseMiddleware<SmartSchoolAI.Middleware.StudentSimulatorGuardMiddleware>();
// After authentication so the "ai" policy sees the signed-in user and limits each person
// separately; before it, every request looked anonymous and the whole school shared one IP bucket.
app.UseRateLimiter();
app.UseAuthorization();

// Hold users flagged for a password reset on the change-password page. Runs after
// auth so it can read the "must change password" claim from the signed-in user.
app.UseMiddleware<SmartSchoolAI.Middleware.ForcePasswordChangeMiddleware>();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Readiness probe for containers and CI: 200 once the app is serving (startup migrations
// below finish before Kestrel starts listening) and can reach its database, 503 otherwise.
// Anonymous, returns no data, and does no heavy work.
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken cancellationToken) =>
{
    var canConnect = await Readiness.DatabaseReadyAsync(db, cancellationToken);

    return canConnect
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

// ── Auto-migrate on startup ───────────────────────────────────────────────────
// A bad migration or a crash mid-Migrate() would otherwise leave no way back —
// take a timestamped copy of the SQLite file first, but only when there's
// actually a schema change about to run (not on every ordinary restart).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    if ((await db.Database.GetPendingMigrationsAsync()).Any())
        BackupSqliteDatabase(db, app.Environment);

    db.Database.Migrate();

    // A first administrator from the server's settings (Admin__BootstrapEmail / Admin__BootstrapPassword), new accounts only.
    await AdminBootstrap.ApplyAsync(db, app.Configuration,
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AdminBootstrap"));

    // Cambridge syllabus editions bundled with the app, added only where the database has none for those years.
    // Syllabus:SeedOnStart=false turns it off (the browser tests start from an empty syllabus library).
    if (app.Configuration.GetValue("Syllabus:SeedOnStart", true))
        await SyllabusSeed.ApplyAsync(db, Path.Combine(app.Environment.ContentRootPath, "Data", "Seed"),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SyllabusSeed"));
}

static void BackupSqliteDatabase(AppDbContext db, IWebHostEnvironment env)
{
    var connectionString = db.Database.GetConnectionString();
    var dataSource = connectionString?
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => part.Split('=', 2))
        .FirstOrDefault(kv => kv.Length == 2 && kv[0].Equals("Data Source", StringComparison.OrdinalIgnoreCase))
        ?[1];

    if (string.IsNullOrEmpty(dataSource))
        return;

    var dbPath = Path.IsPathRooted(dataSource) ? dataSource : Path.Combine(env.ContentRootPath, dataSource);
    if (!File.Exists(dbPath))
        return;

    var backupDir = Path.Combine(env.ContentRootPath, "App_Data", "backups");
    Directory.CreateDirectory(backupDir);

    var backupPath = Path.Combine(backupDir, $"{Path.GetFileNameWithoutExtension(dbPath)}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.db");
    File.Copy(dbPath, backupPath);
}

// Submission photos and avatars written before they were protected still sit under
// the web root, where anyone could open them by URL. Move them into protected storage.
SubmissionStorage.MigratePubliclyStoredFiles(app.Environment);
AvatarStorage.MigratePubliclyStoredFiles(app.Environment);

app.Run();
