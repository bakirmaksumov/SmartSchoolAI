using Microsoft.AspNetCore.Authorization;
using SmartSchoolAI.Services.I18n;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Models.Dtos;
using SmartSchoolAI.Services;
using SmartSchoolAI.ViewModels;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace SmartSchoolAI.Controllers;

[Authorize(Roles = "Student")]
public class StudentController : Controller
{
    private readonly AppDbContext               _db;
    private readonly AuthService                _authService;
    private readonly IConfiguration             _config;
    private readonly IHttpClientFactory         _httpFactory;
    private readonly AiMarkingService _marking;
    private readonly GradingService             _grader;
    private readonly GenerationJobTracker       _jobs;
    private readonly IServiceScopeFactory       _scopeFactory;
    private readonly IWebHostEnvironment        _env;
    private readonly ILogger<StudentController> _logger;
    private readonly TranslationService         _translator;
    private readonly SubmissionService          _submissions;
    private readonly StudentSimulatorMode       _simulatorMode;

    public StudentController(
        AppDbContext               db,
        AuthService                authService,
        IConfiguration             config,
        IHttpClientFactory         httpFactory,
        AiMarkingService marking,
        GradingService             grader,
        GenerationJobTracker       jobs,
        IServiceScopeFactory       scopeFactory,
        IWebHostEnvironment        env,
        ILogger<StudentController> logger,
        TranslationService         translator,
        SubmissionService          submissions,
        StudentSimulatorMode       simulatorMode)
    {
        _submissions  = submissions;
        _simulatorMode = simulatorMode;
        _db           = db;
        _authService  = authService;
        _config       = config;
        _httpFactory  = httpFactory;
        _marking      = marking;
        _grader       = grader;
        _jobs         = jobs;
        _scopeFactory = scopeFactory;
        _env          = env;
        _logger       = logger;
        _translator   = translator;
    }

    private Guid CurrentStudentId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // ── DASHBOARD ──────────────────────────────────────────────────────────────

    /// <summary>
    /// "My work": the next thing to do, then To do / Submitted / Feedback for all classes or one, with the one status
    /// rule of <see cref="StudentWork"/> (the class page uses the same). Reads only what is stored — opening it never
    /// calls the AI.
    /// </summary>
    public async Task<IActionResult> Index(Guid? classId = null, string? section = null, bool all = false)
    {
        var studentId = CurrentStudentId;
        var now = DateTime.UtcNow;

        var classes = await _db.Classes
            .Include(c => c.Teacher)
            .Where(c => !c.IsArchived && c.ClassStudents.Any(cs => cs.StudentId == studentId))
            .OrderBy(c => c.Name)
            .ToListAsync();
        if (classId is { } cid && !classes.Any(c => c.Id == cid)) classId = null;

        return View(new MyWorkViewModel
        {
            Now      = now,
            Classes  = classes,
            ClassId  = classId,
            Section  = section is "submitted" or "feedback" ? section : "todo",
            ShowAll  = all,
            Work     = await StudentWork.LoadAsync(_db, studentId, now, classId)
        });
    }

    [HttpGet]
    public IActionResult Simulator(string? page, string? returnUrl)
    {
        var now = DateTime.UtcNow;
        string viewName;
        object model;
        switch (page ?? "my-work")
        {
            case "my-work":
                viewName = "Index";
                model = StudentSimulatorSamples.CreateMyWork(now);
                break;
            case "classes":
                var classes = StudentSimulatorSamples.CreateClasses(now);
                ViewBag.SubmittedResults = classes.SubmittedResults;
                viewName = "Classes";
                model = classes.Classes;
                break;
            case "class-assignments":
                var assignments = StudentSimulatorSamples.CreateClassAssignments(now);
                ViewBag.Class = assignments.Class;
                viewName = "Assignments";
                model = assignments.Work;
                break;
            case "take-assignment":
                var take = StudentSimulatorSamples.CreateTakeAssignment(now);
                ViewBag.Assignment    = take.Assignment;
                ViewBag.AttemptNumber = 1;
                ViewBag.MyDue         = take.Assignment.Deadline;
                ViewBag.PersonalDue   = false;
                ViewBag.ServerDraft   = new Dictionary<string, string>();
                ViewBag.SavedPhotos   = new Dictionary<int, List<string>>();
                viewName = "TakeAssignment";
                model = take.Questions;
                break;
            default:
                return NotFound();
        }

        _simulatorMode.Start(HttpContext);
        ViewBag.IsSimulator = true;
        ViewBag.SimulatorPage = page ?? "my-work";
        ViewBag.SimulatorReturnUrl = SafeSimulatorReturnUrl(returnUrl);
        // On top of the app's own CSP: the page may load its libraries and fonts (the same files the real page
        // loads), but send nothing — no fetch, no form post, no frame.
        Response.Headers.Append(
            "Content-Security-Policy",
            "default-src 'self'; base-uri 'self'; object-src 'none'; form-action 'none'; " +
            "connect-src 'none'; frame-src 'none'; img-src 'self' data: blob:; " +
            "font-src 'self' data: https://cdn.jsdelivr.net https://fonts.gstatic.com; " +
            "style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net https://fonts.googleapis.com; " +
            "script-src 'self' 'unsafe-inline' 'unsafe-eval' https://cdn.jsdelivr.net; " +
            "worker-src 'self' blob:; media-src 'none'");

        return View(viewName, model);
    }

    [HttpGet]
    public IActionResult ExitSimulator(string? returnUrl)
    {
        _simulatorMode.Stop(HttpContext);
        return LocalRedirect(SafeSimulatorReturnUrl(returnUrl));
    }

    private string SafeSimulatorReturnUrl(string? returnUrl)
    {
        if (!Url.IsLocalUrl(returnUrl))
            return "/Student?reset=1";

        var path = returnUrl!.Split('?', '#')[0].TrimEnd('/');
        return new[] { "/Student", "/Student/Classes", "/Student/Assignments", "/Student/TakeAssignment" }
            .Any(allowedPath => path.Equals(allowedPath, StringComparison.OrdinalIgnoreCase))
            ? returnUrl
            : "/Student?reset=1";
    }

    /// <summary>Dedicated page for student's enrolled classes overview.</summary>
    public async Task<IActionResult> Classes()
    {
        var studentId = CurrentStudentId;

        var enrolledClassIds = await _db.ClassStudents
            .Where(cs => cs.StudentId == studentId)
            .Select(cs => cs.ClassId)
            .ToListAsync();

        var assignedAssignmentIds = await _db.AssignmentStudents
            .Where(asn => asn.StudentId == studentId)
            .Select(asn => asn.AssignmentId)
            .ToListAsync();

        var classes = await _db.Classes
            .Where(c => enrolledClassIds.Contains(c.Id) && !c.IsArchived)
            .Include(c => c.Teacher)
            .Include(c => c.Assignments.Where(a => a.Status == AssignmentStatus.Active
                                                && assignedAssignmentIds.Contains(a.Id)))
            .ToListAsync();

        var submittedResults = await _db.StudentResults
            .Where(r => r.StudentId == studentId && r.IsSubmitted)
            .ToListAsync();

        var latestResults = submittedResults
            .GroupBy(r => r.AssignmentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.AttemptNumber).First());

        ViewBag.SubmittedResults = latestResults;

        return View(classes);
    }

    /// <summary>Each assignment's due date for this student: their personal one if the teacher set it.</summary>
    private static Dictionary<Guid, DateTime?> MyDueDates(IEnumerable<Assignment> assignments, List<AssignmentStudent> mine)
    {
        var overrides = mine.ToDictionary(x => x.AssignmentId, x => x.DueDateOverride);
        return assignments.DistinctBy(a => a.Id).ToDictionary(
            a => a.Id,
            a => overrides.TryGetValue(a.Id, out var personal) && personal.HasValue ? personal : a.Deadline);
    }

    // ── JOIN CLASS ─────────────────────────────────────────────────────────────

    // Same abuse case as StudentRegister's invite-code check: an unthrottled guesser
    // could brute-force a 6-character code against every active class in the
    // database. "login" caps it to 5 tries/minute per IP, same as sign-in.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> JoinClass(string inviteCode)
    {
        var (success, error) = await _authService.JoinClassAsync(CurrentStudentId, inviteCode);

        if (!success)
            TempData["Error"] = UiText.L(error ?? "");
        else
            TempData["Success"] = UiText.L("You have successfully joined the class!");

        return RedirectToAction(nameof(Index));
    }

    // ── ASSIGNMENT LIST ────────────────────────────────────────────────────────

    /// <summary>Shows all Active assignments assigned to this student for a specific class.</summary>
    public async Task<IActionResult> Assignments(Guid classId)
    {
        var studentId = CurrentStudentId;

        // Verify enrollment
        var enrolled = await _db.ClassStudents
            .AnyAsync(cs => cs.ClassId == classId && cs.StudentId == studentId);

        if (!enrolled) return Forbid();

        var cls = await _db.Classes
            .Include(c => c.Teacher)
            .FirstOrDefaultAsync(c => c.Id == classId);

        if (cls is null) return NotFound();

        // The same rule as "My work": a draft is never shown as handed in (it used to be — the class page took
        // "any attempt" for "submitted" and offered View My Result for a draft the home page offered Start for).
        ViewBag.Class = cls;
        return View(await StudentWork.LoadAsync(_db, studentId, DateTime.UtcNow, classId));
    }

    // ── TAKE ASSIGNMENT ────────────────────────────────────────────────────────

    /// <summary>Renders the assignment question page for a student to answer.</summary>
    public async Task<IActionResult> TakeAssignment(Guid assignmentId)
    {
        var studentId  = CurrentStudentId;
        var assignment = await _db.Assignments
            .Include(a => a.Class)
            .FirstOrDefaultAsync(a => a.Id == assignmentId && a.Status == AssignmentStatus.Active);

        if (assignment is null) return NotFound();

        // Verify student is assigned to this specific assignment
        var enrollment = await _db.AssignmentStudents
            .FirstOrDefaultAsync(asn => asn.AssignmentId == assignmentId && asn.StudentId == studentId);

        if (enrollment is null) return Forbid();

        if (GradingService.IsBeforeStart(assignment, enrollment))
        {
            TempData["Error"] = UiText.L("This assignment isn't available to you yet.");
            return RedirectToAction(nameof(Assignments), new { classId = assignment.ClassId });
        }

        if (GradingService.IsPastDeadline(assignment, enrollment))
        {
            TempData["Error"] = UiText.L("This assignment deadline has passed.");
            return RedirectToAction(nameof(Assignments), new { classId = assignment.ClassId });
        }

        // Only *submitted* results count as used attempts — a student can keep
        // working (typed answers, per-question photos) until they finally submit.
        var submittedCount = await _db.StudentResults
            .CountAsync(r => r.AssignmentId == assignmentId && r.StudentId == studentId && r.IsSubmitted);

        if (!assignment.AllowsUnlimitedAttempts && submittedCount >= assignment.MaxAttempts)
        {
            TempData["Error"] = UiText.L("You have used all your attempts for this assignment.");
            return RedirectToAction(nameof(AssignmentResult),
                new { assignmentId, resultId = (await _db.StudentResults
                    .Where(r => r.AssignmentId == assignmentId && r.StudentId == studentId && r.IsSubmitted)
                    .OrderByDescending(r => r.AttemptNumber)
                    .Select(r => r.Id)
                    .FirstOrDefaultAsync()) });
        }

        // Parse questions from JSON
        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(assignment.Questions)
                        ?? new List<QuestionDto>();

        ViewBag.Assignment    = assignment;
        ViewBag.AttemptNumber = submittedCount + 1;
        ViewBag.MyDue         = enrollment.DueDateOverride ?? assignment.Deadline;
        ViewBag.PersonalDue   = enrollment.DueDateOverride.HasValue;

        // The attempt in progress, from any device: typed answers to restore, and photos already saved per question.
        var draft = await _db.StudentResults.Include(r => r.StudentAnswers)
            .Where(r => r.AssignmentId == assignmentId && r.StudentId == studentId && !r.IsSubmitted)
            .OrderByDescending(r => r.AttemptNumber).FirstOrDefaultAsync();
        var serverDraft = new Dictionary<string, string>();
        var photos = new Dictionary<int, List<string>>();
        if (draft is not null)
        {
            foreach (var a in draft.StudentAnswers)
            {
                if (!string.IsNullOrEmpty(a.ImagePath)) photos[a.QuestionIndex] = SubmissionMedia.Paths(a.ImagePath);
                // The typed answer, also beside a photo (the photo's reading is kept apart, never in AnswerValue).
                if (!string.IsNullOrEmpty(a.AnswerValue)) serverDraft[$"q_{a.QuestionIndex}"] = a.AnswerValue;
                if (!string.IsNullOrEmpty(a.WorkText) && string.IsNullOrEmpty(a.ImagePath)) serverDraft[$"work_{a.QuestionIndex}"] = a.WorkText;
            }
            var savedAt = draft.StudentAnswers.Select(a => a.UpdatedAt ?? a.CreatedAt).DefaultIfEmpty(draft.UpdatedAt ?? draft.CreatedAt).Max();
            serverDraft["__savedAt"] = new DateTimeOffset(DateTime.SpecifyKind(savedAt, DateTimeKind.Utc)).ToUnixTimeMilliseconds().ToString();
        }
        ViewBag.ServerDraft = serverDraft;
        ViewBag.SavedPhotos = photos;
        // The questions in the student's language (not past-paper questions); the English stays one click away.
        ViewBag.ShownText = await HttpContext.RequestServices.GetRequiredService<SmartSchoolAI.Services.I18n.ContentTranslator>()
            .ForQuestionsAsync(questions, SmartSchoolAI.Services.I18n.UiText.Current, HttpContext.RequestAborted);

        return View(questions);
    }

    // ── SAVE DRAFT ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Keeps the typed answers of the attempt in progress on the server, so the student can continue on another
    /// device. Nothing is marked (no AI, no score) — that happens on Submit. The page sends the attempt number it
    /// shows: a page left open after the work was handed in cannot start a new attempt by saving.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("submit")]
    public async Task<IActionResult> SaveDraft(Guid assignmentId, int attempt, [FromForm] Dictionary<string, string> formData)
    {
        var studentId = CurrentStudentId;
        var assignment = await _db.Assignments.FirstOrDefaultAsync(a => a.Id == assignmentId && a.Status == AssignmentStatus.Active);
        var enrollment = assignment is null ? null : await _db.AssignmentStudents
            .FirstOrDefaultAsync(x => x.AssignmentId == assignmentId && x.StudentId == studentId);
        if (assignment is null || enrollment is null) return NotFound(new { ok = false });
        if (GradingService.IsBeforeStart(assignment, enrollment) || GradingService.IsPastDeadline(assignment, enrollment))
            return Conflict(new { ok = false, error = UiText.L("This assignment is not open for changes.") });

        var submittedCount = await _db.StudentResults.CountAsync(r => r.AssignmentId == assignmentId && r.StudentId == studentId && r.IsSubmitted);
        if (attempt != submittedCount + 1 || (!assignment.AllowsUnlimitedAttempts && submittedCount >= assignment.MaxAttempts))
            return Conflict(new { ok = false, stale = true, error = UiText.L("This attempt was already handed in. Reload the page.") });

        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(assignment.Questions) ?? new();
        var result = await _grader.GetOrCreateSavedResultAsync(assignmentId, studentId);
        var now = DateTime.UtcNow;
        for (var i = 0; i < questions.Count; i++)
        {
            if (_grader.IsGroupHeader(questions, questions[i])) continue;
            var hasAnswer = formData.TryGetValue($"q_{i}", out var value);
            var hasWork   = formData.TryGetValue($"work_{i}", out var work);
            if (!hasAnswer && !hasWork) continue;

            var existing = result.StudentAnswers.FirstOrDefault(a => a.QuestionIndex == i);
            if (existing is not null && !string.IsNullOrEmpty(existing.ImagePath) && !GradingService.IsChoiceQuestion(questions[i]))
            {
                // A photographed solution keeps the marks of the photo; the typed answer beside it is still the student's.
                if (hasAnswer && existing.AnswerValue != (value ?? "")) { existing.AnswerValue = value ?? ""; existing.UpdatedAt = now; }
                continue;
            }
            if (existing is null)
            {
                if (string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(work)) continue;
                existing = new StudentAnswer { StudentResultId = result.Id, QuestionIndex = i, QuestionId = questions[i].Id ?? $"q{i}" };
                result.StudentAnswers.Add(existing);
                _db.StudentAnswers.Add(existing);
            }
            if (existing.TeacherOverridden) continue;
            if (hasAnswer && existing.AnswerValue != (value ?? ""))
            {
                existing.AnswerValue   = value ?? "";
                existing.IsCorrect     = null;               // marked on Submit, not while typing
                existing.PointsAwarded = null;
            }
            if (hasWork && string.IsNullOrEmpty(existing.ImagePath)) existing.WorkText = string.IsNullOrWhiteSpace(work) ? null : work;
            existing.UpdatedAt = now;
        }
        result.UpdatedAt = now;
        await _db.SaveChangesAsync();

        return Json(new { ok = true, attempt = result.AttemptNumber, savedAt = SchoolTime.Show(now, "HH:mm") });
    }

    // ── SUBMIT ASSIGNMENT ──────────────────────────────────────────────────────

    /// <summary>
    /// Hands in the student's work. The attempt is saved as submitted first (see <see cref="SubmissionService"/>);
    /// the AI marks what it needs to afterwards, in the background, so a slow or failing AI can never lose or delay
    /// the submission. The page sends a key per press of Submit: a retry with the same key gets the same attempt.
    /// The page posts with fetch and gets JSON; a plain form post (no script) is redirected as before.
    /// Not under the "ai" rate limit: handing in work must never be refused because the student used the
    /// answer checker a lot. It has its own, generous per-student limit.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("submit")]
    public async Task<IActionResult> SubmitAssignment([FromForm] Dictionary<string, string> formData)
    {
        var studentId = CurrentStudentId;
        var wantsJson = Request.Headers["X-Requested-With"] == "fetch";

        if (!formData.TryGetValue("assignmentId", out var assignmentIdStr) || !Guid.TryParse(assignmentIdStr, out var assignmentId))
            return wantsJson ? BadRequest(new { ok = false, error = UiText.L("Invalid assignment.") }) : BadRequest("Invalid assignment ID.");

        // A page from before the key existed (or without script) still submits, with a key made here.
        var key = formData.TryGetValue("submissionKey", out var k) && Guid.TryParse(k, out var parsed) ? parsed : Guid.NewGuid();

        ActivityLog.Record(_env, "SubmitStarted", "Student", studentId, $"assignment={assignmentId} key={key}");

        SubmissionService.SubmitOutcome outcome;
        try
        {
            outcome = await _submissions.SubmitAsync(studentId, assignmentId, key, formData);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Submission failed for assignment {AssignmentId}, student {StudentId}", assignmentId, studentId);
            ActivityLog.Record(_env, "SubmitFailed", "Student", studentId, $"assignment={assignmentId} key={key} error={ex.GetType().Name}");
            var message = UiText.L("Your work could not be saved. Nothing was handed in yet — your answers are still on this page. Please try again.");
            if (wantsJson) return StatusCode(StatusCodes.Status500InternalServerError, new { ok = false, retry = true, error = message });
            TempData["Error"] = message;
            return RedirectToAction(nameof(TakeAssignment), new { assignmentId });
        }

        if (!outcome.IsSaved)
        {
            ActivityLog.Record(_env, "SubmitRejected", "Student", studentId, $"assignment={assignmentId} key={key} reason={outcome.Status}");
            if (wantsJson) return StatusCode(StatusCodes.Status409Conflict, new { ok = false, retry = false, error = UiText.L(outcome.Message ?? "") });
            TempData["Error"] = UiText.L(outcome.Message ?? "");
            return outcome.Status == SubmissionService.SubmitStatus.NotFound
                ? RedirectToAction(nameof(Index))
                : RedirectToAction(nameof(Assignments), new { classId = outcome.ClassId });
        }

        ActivityLog.Record(_env, outcome.Status == SubmissionService.SubmitStatus.Saved ? "SubmitSaved" : "SubmitAlreadySaved",
            "Student", studentId, $"assignment={assignmentId} key={key} result={outcome.ResultId} gradingPending={outcome.GradingPending}");

        if (outcome.Status == SubmissionService.SubmitStatus.Saved && outcome.GradingPending)
            StartGradingAfterSubmit(outcome.ResultId);

        var resultUrl = Url.Action(nameof(AssignmentResult), new { assignmentId, resultId = outcome.ResultId, submitted = true })!;
        return wantsJson
            ? Ok(new { ok = true, status = outcome.Status.ToString(), resultUrl })
            : Redirect(resultUrl);
    }

    /// <summary>The AI's marking, on its own scope after the response: the submission is already saved.</summary>
    private void StartGradingAfterSubmit(Guid resultId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<SubmissionService>().GradeAfterSubmitAsync(resultId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background marking failed for result {ResultId}", resultId);
            }
        });
    }

    // ── INSTANT FEEDBACK ─────────────────────────────────────────────────────────

    /// <summary>
    /// Checks a single answer while the student is still working and returns only
    /// the verdict — the answer key never leaves the server. Nothing is persisted;
    /// the final submission is still what counts.
    ///
    /// An answer with a key is decided here and returned as <c>status:"completed"</c>
    /// straight away. An answer with no key needs the AI, so it runs as a background
    /// job (<c>status:"pending"</c> + a jobId) and the client polls <see cref="GradeProgress"/>
    /// — the wait can't time out the request, and the student plays a game meanwhile.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> CheckAnswer(Guid assignmentId, int questionIndex, string? answer)
    {
        var studentId = CurrentStudentId;
        var (assignment, question, accessError) = await _grader.LoadAssignedQuestionAsync(assignmentId, questionIndex, studentId);
        if (accessError is not null)
            return Json(new { success = false, error = accessError });

        if (!assignment!.ShowsInstantFeedback)
            return Json(new { success = false, error = UiText.L("Instant feedback is turned off for this assignment.") });

        if (string.IsNullOrWhiteSpace(answer))
            return Json(new { success = false, error = UiText.L("Answer this question first.") });

        var isCorrect = _grader.EvaluateTypedAnswer(question!, answer);

        // A choice is graded on its own; when the teacher requires working, the client says so
        // separately ("Your choice is correct. Add your working…") instead of passing or failing it.
        var requireWork = question!.RequireWork && _grader.IsChoice(question);

        // Has an answer key → decided instantly, no AI, no waiting.
        if (isCorrect is not null)
        {
            ActivityLog.Record(_env, "QuestionSolved", "Student", studentId,
                $"assignment={assignmentId} q={questionIndex} correct={isCorrect.Value}");
            return Json(new { success = true, status = "completed", correct = isCorrect.Value, feedback = (string?)null, requireWork });
        }

        // No key → judge with the AI in the background and let the client poll.
        var job = _jobs.Create(TimeSpan.FromSeconds(8));
        job.OwnerId = studentId;

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var grader = scope.ServiceProvider.GetRequiredService<GradingService>();

                var outcome = await grader.AiCheckTypedAnswerAsync(question!, questionIndex, answer);
                if (!outcome.Success)
                {
                    // A technical failure keeps the work (saved as "not marked yet"); the student can try again.
                    job.Error  = outcome.Error;
                    job.Status = "error";
                    return;
                }

                job.Result = new { correct = outcome.Correct, feedback = outcome.Feedback, requireWork };
                job.Status = "done";

                var jobEnv = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
                ActivityLog.Record(jobEnv, "QuestionSolved", "Student", studentId,
                    $"assignment={assignmentId} q={questionIndex} correct={outcome.Correct}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CheckAnswer AI grading failed for assignment {AssignmentId} q{QuestionIndex}", assignmentId, questionIndex);
                job.Error  = UiText.L("Couldn't check that right now. Please try again.");
                job.Status = "error";
            }
        });

        return Json(new { success = true, status = "pending", jobId = job.Id });
    }

    // ── TRANSLATION ASSISTANCE ────────────────────────────────────────────────

    /// <summary>
    /// Translates a piece of question/feedback text for a student whose class has
    /// translation assistance turned on. Never receives or returns an answer key —
    /// the caller only ever passes question text, explanations or AI feedback.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> Translate(Guid assignmentId, string text, string languageCode)
    {
        var studentId = CurrentStudentId;

        if (string.IsNullOrWhiteSpace(text))
            return Json(new { success = false, error = UiText.L("Nothing to translate.") });

        var assignment = await _db.Assignments
            .Include(a => a.Class)
            .FirstOrDefaultAsync(a => a.Id == assignmentId);
        if (assignment is null) return NotFound();

        var isAssigned = await _db.AssignmentStudents
            .AnyAsync(a => a.AssignmentId == assignmentId && a.StudentId == studentId);
        if (!isAssigned) return Forbid();

        if (!assignment.Class.TranslationEnabled)
            return Json(new { success = false, error = UiText.L("Translation isn't enabled for this class.") });

        if (!ClassesController.SupportedLanguages.TryGetValue(languageCode, out var languageName))
            return Json(new { success = false, error = UiText.L("Unsupported language.") });

        var enabledLanguages = JsonSerializer.Deserialize<List<string>>(
            string.IsNullOrWhiteSpace(assignment.Class.EnabledLanguages) ? "[]" : assignment.Class.EnabledLanguages)
            ?? new List<string>();
        if (!enabledLanguages.Contains(languageCode))
            return Json(new { success = false, error = UiText.L("That language isn't enabled for this class.") });

        try
        {
            var translated = await _translator.TranslateAsync(text, languageName);
            return Json(new { success = true, translated });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Translation failed for assignment {AssignmentId}", assignmentId);
            return Json(new { success = false, error = UiText.L("Couldn't translate that right now. Please try again.") });
        }
    }

    /// <summary>
    /// Poll target for a background grading job (typed-answer check or step
    /// evaluation). Returns a running percentage until the job finishes, then the
    /// job's result once — and only for the student the job belongs to.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GradeProgress(Guid id)
    {
        var job = _jobs.Get(id);
        if (job is null || job.OwnerId != CurrentStudentId)
            return Json(new { status = "error", error = UiText.L("This check has expired. Please try again.") });

        if (job.Status == "running")
            return Json(new { status = "running", percent = job.PercentComplete() });

        _jobs.Remove(id);

        if (job.Status == "error")
            return Json(new { status = "error", error = job.Error ?? UiText.L("Something went wrong.") });

        // The AI's words (feedback, the reason a step is wrong) in the student's language; the maths and marks stay.
        if (UiText.Current != UiText.English && job.Result is not null)
            return Json(new { status = "done", result = await InStudentLanguageAsync(job.Result) });
        return Json(new { status = "done", result = job.Result });
    }

    private static readonly HashSet<string> FeedbackFields = new(StringComparer.OrdinalIgnoreCase)
        { "feedback", "summary", "explanation", "firstError", "reason", "hint" };

    /// <summary>A check's result with its feedback texts translated (one batch, kept for next time).</summary>
    private async Task<System.Text.Json.Nodes.JsonNode?> InStudentLanguageAsync(object result)
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var node = JsonSerializer.SerializeToNode(result, result.GetType(), web);
        var found = new List<(System.Text.Json.Nodes.JsonObject Owner, string Key, string Text)>();
        void Walk(System.Text.Json.Nodes.JsonNode? n)
        {
            if (n is System.Text.Json.Nodes.JsonObject o)
                foreach (var (k, v) in o.ToList())
                {
                    if (FeedbackFields.Contains(k) && v is System.Text.Json.Nodes.JsonValue val && val.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                        found.Add((o, k, text));
                    else Walk(v);
                }
            else if (n is System.Text.Json.Nodes.JsonArray arr)
                foreach (var item in arr) Walk(item);
        }
        Walk(node);
        if (found.Count == 0) return node;
        var shown = await HttpContext.RequestServices.GetRequiredService<ContentTranslator>()
            .TranslateAsync(found.Select(f => f.Text), UiText.Current, HttpContext.RequestAborted);
        foreach (var (owner, key, text) in found)
            if (shown.TryGetValue(text, out var t)) owner[key] = t;
        return node;
    }

    /// <summary>
    /// "Report a problem" on one question — a wrong answer key, a typo, a diagram
    /// that didn't load. Just logs the note for a teacher to read; never auto-actioned,
    /// so this stays a plain insert with no grading or AI call involved.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReportQuestionProblem(Guid assignmentId, int questionIndex, string message)
    {
        var studentId = CurrentStudentId;
        var (_, _, accessError) = await _grader.LoadAssignedQuestionAsync(assignmentId, questionIndex, studentId);
        if (accessError is not null)
            return Json(new { success = false, error = accessError });

        if (string.IsNullOrWhiteSpace(message))
            return Json(new { success = false, error = UiText.L("Please describe the problem.") });

        // A double click, or reopening the modal to add more detail, shouldn't
        // pile up duplicate rows for the same still-open report — update it in
        // place instead. Once a teacher has resolved one, a fresh report on the
        // same question is a new issue and gets its own row.
        var existing = await _db.QuestionReports.FirstOrDefaultAsync(r =>
            r.AssignmentId == assignmentId && r.StudentId == studentId &&
            r.QuestionIndex == questionIndex && !r.Resolved);

        if (existing is not null)
        {
            existing.Message   = message.Trim();
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            _db.QuestionReports.Add(new QuestionReport
            {
                AssignmentId  = assignmentId,
                StudentId     = studentId,
                QuestionIndex = questionIndex,
                Message       = message.Trim()
            });
        }

        await _db.SaveChangesAsync();

        return Json(new { success = true });
    }

    // ── HANDWRITTEN SUBMISSION ───────────────────────────────────────────────────

    /// <summary>
    /// Step 1 of the handwritten flow: OCR only. Saves the uploaded photo and asks
    /// the vision model to transcribe each written step (no grading yet). The student
    /// reviews/corrects the transcription before submitting it for evaluation.
    /// </summary>
    private const int MaxHandwrittenPages = 5;

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> AnalyzeHandwritten(Guid assignmentId, int questionIndex, List<IFormFile>? images)
    {
        if (images is null || images.Count == 0)
            return Json(new { success = false, error = UiText.L("No image uploaded.") });

        if (images.Count > MaxHandwrittenPages)
            return Json(new { success = false, error = UiText.L("Please upload at most {0} photos.", MaxHandwrittenPages) });

        var studentId = CurrentStudentId;
        var (_, question, accessError) = await _grader.LoadAssignedQuestionAsync(assignmentId, questionIndex, studentId);
        if (accessError is not null)
            return Json(new { success = false, error = accessError });

        try
        {
            var pages = new List<(byte[] bytes, string mime)>();
            var paths = new List<string>();

            foreach (var image in images)
            {
                if (image.Length == 0) continue;

                if (!IsValidImage(image, out var mimeType, out var validationError))
                    return Json(new { success = false, error = validationError });

                byte[] bytes;
                await using (var stream = image.OpenReadStream())
                using (var ms = new MemoryStream())
                {
                    await stream.CopyToAsync(ms);
                    bytes = ms.ToArray();
                }

                if (!FileSignature.IsSupportedImage(bytes))
                    return Json(new { success = false, error = UiText.L("File is not a valid image.") });

                var ext = Path.GetExtension(image.FileName).ToLowerInvariant();
                paths.Add(await SaveImageBytesAsync(bytes, ext, studentId));
                pages.Add((bytes, mimeType));
            }

            if (pages.Count == 0)
                return Json(new { success = false, error = UiText.L("No valid images uploaded.") });

            // Read by the recognition model once per photo: the same photo again (a second click, a reload, a retry)
            // reuses the stored reading at no cost; a new photo is read anew.
            var reading = await _marking.RecognizeAsync(
                pages.Select(p => new AiMarkingService.Page(p.bytes, p.mime)).ToList(), question!.Title,
                new AiCallContext("recognition", null, studentId, assignmentId, null, questionIndex.ToString()));

            return Json(new
            {
                success         = true,
                imagePaths      = paths,
                detectedProblem = reading.DetectedProblem,
                steps           = reading.Steps.Select(s => new
                {
                    number  = s.Number,
                    text    = s.Text,
                    unclear = s.Unclear.Count > 0
                })
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("AnalyzeHandwritten failed for assignment {AssignmentId} q{QuestionIndex}: {Kind}", assignmentId, questionIndex,
                               (ex as AiCallException)?.Kind ?? ex.GetType().Name);
            return Json(new { success = false, retry = true, error = UiText.L("Reading the photo did not finish. Your photo is saved — please try again.") });
        }
    }

    /// <summary>
    /// Step 2 of the handwritten flow: evaluation. Grades the student's corrected
    /// steps against the question and persists the result. The grading is several
    /// AI calls (grade + a second-opinion pass), so it runs as a background job and
    /// the client polls <see cref="GradeProgress"/> while the student plays a game.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> SubmitHandwritten(
        Guid assignmentId, int questionIndex, string imagePathsJson, [FromForm] string stepsJson, string? selectedAnswer = null)
    {
        var studentId = CurrentStudentId;
        var (_, _, accessError) = await _grader.LoadAssignedQuestionAsync(assignmentId, questionIndex, studentId);
        if (accessError is not null)
            return Json(new { success = false, error = accessError });

        // Guard against path traversal: every image must belong to this student.
        var imagePaths     = JsonSerializer.Deserialize<List<string>>(imagePathsJson ?? "[]") ?? new();
        var expectedPrefix = $"{SubmissionStorage.WebPrefix}/{studentId}/";
        // The prefix alone is not enough: ".../{me}/../{someone}/photo.jpg" starts with it. After the prefix comes a bare
        // file name, and that file is one of this student's stored photos.
        if (imagePaths.Count == 0 || imagePaths.Count > 20 ||
            imagePaths.Any(p => string.IsNullOrEmpty(p) || !p.StartsWith(expectedPrefix, StringComparison.Ordinal)
                                || SubmissionStorage.FindFile(_env, studentId, p[expectedPrefix.Length..]) is null))
            return Json(new { success = false, error = UiText.L("Invalid image reference.") });

        return EnqueueStepGrading(assignmentId, questionIndex, studentId, stepsJson, JsonSerializer.Serialize(imagePaths), selectedAnswer);
    }

    /// <summary>
    /// Typed equivalent of <see cref="SubmitHandwritten"/>: the student writes the
    /// solution as numbered steps directly (the "Type solution" tab) instead of
    /// photographing it, so there is no OCR pass and no photo to record — the typed
    /// steps go straight to the same background grading used for the handwritten path.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> SubmitTypedSteps(
        Guid assignmentId, int questionIndex, [FromForm] string stepsJson, string? selectedAnswer = null)
    {
        var studentId = CurrentStudentId;
        var (_, _, accessError) = await _grader.LoadAssignedQuestionAsync(assignmentId, questionIndex, studentId);
        if (accessError is not null)
            return Json(new { success = false, error = accessError });

        return EnqueueStepGrading(assignmentId, questionIndex, studentId, stepsJson, imagePath: string.Empty, selectedAnswer: selectedAnswer);
    }

    /// <summary>
    /// Queues step grading to run in the background on its own DI scope and returns a
    /// jobId for the client to poll. Access is already validated by the caller; the
    /// grading service re-loads and re-checks in its own scope. Shared by the
    /// handwritten (with photo path) and typed (empty path) submission actions.
    /// </summary>
    private IActionResult EnqueueStepGrading(
        Guid assignmentId, int questionIndex, Guid studentId, string? stepsJson, string imagePath, string? selectedAnswer = null)
    {
        var job = _jobs.Create(TimeSpan.FromSeconds(25));
        job.OwnerId = studentId;

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var grader = scope.ServiceProvider.GetRequiredService<GradingService>();

                var outcome = await grader.EvaluateStepsAsync(assignmentId, questionIndex, studentId, stepsJson, imagePath, selectedAnswer);
                if (!outcome.Success)
                {
                    // A technical failure keeps the work (saved as "not marked yet"); the student can try again.
                    job.Error  = outcome.Error;
                    job.Status = "error";
                    return;
                }

                job.Result = new
                {
                    resultId       = outcome.ResultId,
                    overall        = outcome.Overall,
                    summary        = outcome.Summary,
                    expectedAnswer = outcome.ExpectedAnswer,
                    score          = outcome.Score,
                    marks          = outcome.Marks,
                    maxMarks       = outcome.MaxMarks,
                    steps          = outcome.Steps,
                    option         = outcome.Option is null ? null : new { correct = outcome.Option.Correct, feedback = outcome.Option.Feedback }
                };
                job.Status = "done";

                var jobEnv = scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
                ActivityLog.Record(jobEnv, "QuestionSolved", "Student", studentId,
                    $"assignment={assignmentId} q={questionIndex} correct={string.Equals(outcome.Overall, "correct", StringComparison.OrdinalIgnoreCase)}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Step grading failed for assignment {AssignmentId} q{QuestionIndex}", assignmentId, questionIndex);
                job.Error  = UiText.L("Evaluation failed. Please try again.");
                job.Status = "error";
            }
        });

        return Json(new { success = true, status = "pending", jobId = job.Id });
    }

    // ── RESULT ─────────────────────────────────────────────────────────────────

    /// <summary>Shows the AI-evaluated result for a submission.</summary>
    public async Task<IActionResult> AssignmentResult(Guid assignmentId, Guid resultId, bool submitted = false)
    {
        var studentId = CurrentStudentId;

        var result = await _db.StudentResults
            .Include(r => r.Assignment)
                .ThenInclude(a => a.Class)
            .Include(r => r.StepResults)
            .Include(r => r.StudentAnswers)
            .FirstOrDefaultAsync(r => r.Id == resultId && r.StudentId == studentId);

        if (result is null) return NotFound();

        // An attempt still in progress has no result yet: never show it as if it were handed in.
        if (!result.IsSubmitted)
        {
            TempData["Error"] = UiText.L("This attempt has not been submitted yet. Finish it and press Submit.");
            return RedirectToAction(nameof(TakeAssignment), new { assignmentId = result.AssignmentId });
        }

        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(result.Assignment.Questions)
                        ?? new List<QuestionDto>();

        ViewBag.Questions = questions;
        // The questions in the student's language (past-paper questions stay as they are).
        ViewBag.ShownText = await HttpContext.RequestServices.GetRequiredService<SmartSchoolAI.Services.I18n.ContentTranslator>()
            .ForQuestionsAsync(questions, SmartSchoolAI.Services.I18n.UiText.Current, HttpContext.RequestAborted);

        // Handing in and marking are two events. Right after Submit (and whenever the result is not available yet —
        // still being marked, or an answer waits for the teacher) the student sees "Work submitted" with their own
        // work only; marks, keys and comments appear once the result is available. Nothing here calls the AI.
        var ready = StudentWork.FeedbackReady(result);
        if (submitted || !ready)
        {
            ViewBag.FeedbackReady = ready;
            return View("WorkSubmitted", result);
        }
        // The AI's feedback in the student's language (kept in English for the teacher; translated once, then stored).
        ViewBag.AiText = await HttpContext.RequestServices.GetRequiredService<ContentTranslator>().TranslateAsync(
            new[] { result.AiSummary }
                .Concat(result.StudentAnswers.Select(a => a.AiSummary))
                .Concat(result.StepResults.Where(s => s.Status != ResultStatus.Correct).Select(s => s.Explanation)),
            UiText.Current, HttpContext.RequestAborted);
        return View(result);
    }

    // ── AI TUTOR CHAT ──────────────────────────────────────────────────────────

    /// <summary>Starts or continues an AI chat session for a given result.</summary>
    public async Task<IActionResult> Chat(Guid resultId, string mode = "hint")
    {
        var studentId = CurrentStudentId;

        var result = await _db.StudentResults
            .Include(r => r.Assignment)
            .Include(r => r.ChatSessions)
            .FirstOrDefaultAsync(r => r.Id == resultId && r.StudentId == studentId);

        if (result is null) return NotFound();
        if (!result.Assignment.AllowAiTutor)
        {
            TempData["Error"] = UiText.L("The AI Tutor is switched off for this assignment.");
            return RedirectToAction(nameof(AssignmentResult), new { assignmentId = result.AssignmentId, resultId });
        }

        var session = result.ChatSessions
            .FirstOrDefault(c => c.Mode == mode);

        if (session is null)
        {
            session = new ChatSession
            {
                StudentResultId = resultId,
                Mode            = mode,
                Messages        = "[]"
            };
            _db.ChatSessions.Add(session);
            await _db.SaveChangesAsync();
        }

        ViewBag.Result = result;
        ViewBag.Mode   = mode;

        return View(session);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task<IActionResult> SendChatMessage(Guid sessionId, string userMessage)
    {
        var studentId = CurrentStudentId;

        var session = await _db.ChatSessions
            .Include(c => c.StudentResult)
                .ThenInclude(r => r.Assignment)
            .Include(c => c.StudentResult)
                .ThenInclude(r => r.StudentAnswers)
            .FirstOrDefaultAsync(c => c.Id == sessionId && c.StudentResult.StudentId == studentId);

        if (session is null) return NotFound();
        if (!session.StudentResult.Assignment.AllowAiTutor)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = UiText.L("The AI Tutor is switched off for this assignment.") });

        var messages = JsonSerializer.Deserialize<List<ChatMessageDto>>(session.Messages)
                       ?? new List<ChatMessageDto>();

        // Escalate hints based on how many replies the tutor has already given.
        var priorAssistantTurns = messages.Count(m => m.Role == "assistant");

        messages.Add(new ChatMessageDto { Role = "user", Content = userMessage });

        var assignment    = session.StudentResult.Assignment;
        var systemPrompt  = BuildTutorSystemPrompt(session.Mode, priorAssistantTurns, assignment.AllowSolutionReveal);
        var context       = BuildMistakeContext(session.StudentResult, assignment);

        var chatMessages = new List<object> { new { role = "system", content = systemPrompt } };
        if (!string.IsNullOrEmpty(context))
            chatMessages.Add(new { role = "system", content = context });
        // In the student's language, with the textbooks' terms.
        if (AiLanguage.Instruction(UiText.Current, HttpContext.RequestServices.GetRequiredService<MathGlossary>(),
                messages.Select(m => m.Content).Append(context)) is { } languageNote)
            chatMessages.Add(new { role = "system", content = languageNote });
        // The full conversation is kept in session.Messages for the student to scroll
        // back through — only what's sent to the model is capped.
        foreach (var m in TrimHistory(messages))
            chatMessages.Add(new { role = m.Role, content = m.Content });

        string reply;
        var tutorFailed = false;
        try
        {
            reply = await CallTutorAsync(chatMessages);
        }
        catch (Exception ex)
        {
            tutorFailed = true;
            _logger.LogError(ex, "SendChatMessage failed for session {SessionId}", sessionId);
            reply = "Sorry, I couldn't reach the tutor right now. Please try again.";
        }

        messages.Add(new ChatMessageDto { Role = "assistant", Content = reply });

        session.Messages  = JsonSerializer.Serialize(messages);
        session.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // A message sent while studying the result: one request, its outcome as the server saw it.
        await HttpContext.RequestServices.GetRequiredService<ActivityLogService>().RecordAsync(
            session.StudentResult.AssignmentId, studentId, session.StudentResult.AttemptNumber, null,
            ActivityKind.TutorMessage, tutorFailed ? ActivityOutcome.Error : ActivityOutcome.Received);

        return RedirectToAction(nameof(Chat),
            new { resultId = session.StudentResultId, mode = session.Mode });
    }

    // ── TUTOR HELPERS (shared by SendChatMessage + ChatStream) ──────────────────

    /// <summary>
    /// How many of the most recent exchanges (one exchange = one user + one
    /// assistant message) get replayed to the AI. The fixed system prompt and
    /// mistake/question context are resent every turn regardless — those are
    /// small and constant-sized — but the growing back-and-forth is the part that
    /// scales with conversation length. A hint/explain tutor rarely needs more
    /// than the last few turns to stay coherent, so capping it here keeps token
    /// cost roughly flat instead of growing with every reply in a long chat.
    /// </summary>
    private const int MaxHistoryExchanges = 4;

    /// <summary>Caps the model's reply length — the prompts already ask for 2-5 sentences; this enforces it.</summary>
    private const int TutorMaxReplyTokens = 500;

    /// <summary>Keeps only the most recent messages, trimmed to whole exchanges where possible.</summary>
    private static List<ChatMessageDto> TrimHistory(List<ChatMessageDto> messages)
    {
        var limit = MaxHistoryExchanges * 2;
        return messages.Count <= limit ? messages : messages.Skip(messages.Count - limit).ToList();
    }

    /// <summary>
    /// Resolves the tutor's model. Hints and mistake explanations are a lighter task
    /// than rigorous answer grading, so the tutor gets its own — cheaper — default
    /// (the same model already trusted elsewhere in the app for PDF import) rather
    /// than sharing the pricier grading model. Still overridable via config.
    /// </summary>
    private string TutorModel()
        => _config["OpenRouter:TutorModel"] ?? "google/gemini-3.1-flash-lite";

    /// <summary>
    /// Builds the tutor's system prompt for a mode. Hint mode escalates with the
    /// number of replies already given, and full answers are only revealed when
    /// the teacher enabled <see cref="Assignment.AllowSolutionReveal"/>.
    /// </summary>
    private static string BuildTutorSystemPrompt(string mode, int priorAssistantTurns, bool allowReveal)
    {
        const string latex = "Write in plain sentences with normal spacing and line breaks. Use LaTeX with $ delimiters " +
                             "only for an expression that needs it (a fraction, a power, a formula), never for ordinary words.";

        return mode switch
        {
            "hint" => priorAssistantTurns switch
            {
                0 => "You are an encouraging AI tutor for school students. Look at the student's actual answer and " +
                     "working in the context below and give ONE actionable next move in one or two sentences, for " +
                     "example \"Expand the bracket and compare the coefficient of x.\" If they have not started, name " +
                     "the first thing to do. Do NOT reveal the answer or do the final calculation. " + latex,
                1 => "You are an AI tutor. The student needs more help. Point to the specific step or method they " +
                     "should use on THEIR working, still WITHOUT giving the final answer, and ask one focused question. " + latex,
                _ => "You are an AI tutor. The student is stuck after several hints. Walk through the reasoning " +
                     "step by step" + (allowReveal
                         ? ", and you may state the final answer if it helps. "
                         : ", but stop before the final step so the student finishes it themselves. Do NOT state the final answer. ") + latex
            },
            // The context message (BuildMistakeContext) lists exactly which questions the
            // student got wrong, what they answered, and the AI feedback already given —
            // this must be about THAT, not a generic concept refresher with invented
            // numbers the student never saw.
            "explain" or "concept" => "You are an AI teacher helping a student understand a mistake. The system messages " +
                         "below describe the question and the student's actual answer and working (or, after grading, list " +
                         "which questions they got wrong, what they answered and why). Describe the error in THEIR work: " +
                         "quote the step or answer, say what is wrong and why, and what to check instead. If they have " +
                         "written nothing yet, explain the key idea they need. Do not invent an unrelated example. Do not " +
                         "state the correct final answer unless the context explicitly allows revealing it. Keep it to " +
                         "3-5 sentences. " + latex,
            "solution" => allowReveal
                ? "You are an AI tutor. Show the complete step-by-step solution, numbering each step. Be structured " +
                  "and thorough. " + latex
                : "You are an AI tutor. Full solutions are turned off for this assignment by the teacher. Give the " +
                  "most detailed guidance you can WITHOUT stating the final answer, and encourage the student to " +
                  "finish the last step. " + latex,
            _ => "You are a helpful AI tutor for school students. Answer in 2-4 sentences without giving the final " +
                 "answer directly. " + latex
        };
    }

    private const int MaxContextAnswerChars = 600;
    private const int MaxContextSteps = 15;

    /// <summary>
    /// What the tutor needs to help with THIS question: the question (and its choices), the student's
    /// latest answer and working, the step help was opened from with the checker's feedback, the
    /// teacher's reference answer (private, to judge the work) and whether it may be revealed.
    /// </summary>
    private static string BuildActiveQuestionContext(Assignment assignment, TutorChatRequest request, bool allowReveal)
    {
        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(assignment.Questions) ?? new();
        var index = request.QuestionIndex ?? -1;
        if (index < 0 || index >= questions.Count) return "";

        var q = questions[index];
        var sb = new StringBuilder();
        // The numbers the student sees ("8b"), not the position in the list, where shared texts take places too
        // (the tutor used to say "move on to Q22" for 8(b)). A part comes with its question's shared text.
        var layout = QuestionLayout.Compute(questions);
        var parent = layout.ParentOf[index];
        if (parent >= 0 && !string.IsNullOrWhiteSpace(questions[parent].Title))
            sb.AppendLine($"Question {layout.Labels[parent]} (shared text): {questions[parent].Title}");
        sb.AppendLine($"The student is working on question {layout.Labels[index]}: {q.Title}");

        if (!string.IsNullOrWhiteSpace(q.Options))
        {
            try
            {
                var options = JsonSerializer.Deserialize<List<string>>(q.Options) ?? new();
                for (var i = 0; i < options.Count; i++) sb.AppendLine($"  {(char)('A' + i)}. {options[i]}");
            }
            catch (JsonException) { /* options unreadable: the stem is enough */ }
        }

        sb.AppendLine("Student's latest answer: " +
            (string.IsNullOrWhiteSpace(request.Answer) ? "(none yet)" : Truncate(request.Answer.Trim(), MaxContextAnswerChars)));

        var work = (request.Work ?? new()).Where(w => !string.IsNullOrWhiteSpace(w)).Take(MaxContextSteps).ToList();
        if (work.Count == 0)
        {
            sb.AppendLine("Student's working: (none yet)");
        }
        else
        {
            sb.AppendLine("Student's working:");
            for (var i = 0; i < work.Count; i++) sb.AppendLine($"  {i + 1}. {Truncate(work[i].Trim(), MaxContextAnswerChars)}");
        }

        if (request.StepNumber is int step && !string.IsNullOrWhiteSpace(request.StepText))
        {
            sb.AppendLine($"The student asked for help with step {step}: \"{Truncate(request.StepText.Trim(), MaxContextAnswerChars)}\".");
            if (!string.IsNullOrWhiteSpace(request.StepFeedback))
                sb.AppendLine($"The checker said about that step: {Truncate(request.StepFeedback.Trim(), MaxFeedbackChars)}");
        }

        var key = ResolveAnswerKeyText(q);
        if (!string.IsNullOrWhiteSpace(key))
            sb.AppendLine($"Teacher's reference answer (private, only for judging the student's work): {Truncate(key, MaxContextAnswerChars)}");

        sb.AppendLine(allowReveal
            ? "Solution reveal: allowed by the teacher."
            : "Solution reveal: NOT allowed by the teacher — never state the final answer or the reference answer.");

        return sb.ToString().TrimEnd();
    }

    /// <summary>Builds a short context string describing the assignment's questions.</summary>
    private static string BuildQuestionContext(Assignment assignment)
    {
        var context = $"Assignment: {assignment.Title}. ";
        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(assignment.Questions) ?? new();
        if (questions.Count > 0)
        {
            var labels = QuestionLayout.Compute(questions).Labels;   // as the student sees them
            context += "Questions available: " +
                string.Join("; ", questions.Select((q, i) => $"Q{labels[i]}: {q.Title}"));
        }
        return context;
    }

    /// <summary>
    /// Builds context for the post-submission tutor (<see cref="Chat"/>/<see cref="SendChatMessage"/>):
    /// exactly which questions the student got wrong, what they answered, the
    /// correct answer when the question has one, and the feedback already given
    /// during grading. Without this, "explain my mistake" has nothing to point
    /// at — the tutor sees the assignment's topic list but not the student's own
    /// work, which is why it fell back to inventing an unrelated example instead.
    /// </summary>
    /// <summary>Caps how many wrong questions go into the tutor's context — a handful is plenty to work from.</summary>
    private const int MaxMistakesInContext = 6;

    /// <summary>Caps one question's grading-feedback text so a verbose AI summary can't dominate the context.</summary>
    private const int MaxFeedbackChars = 200;

    private static string BuildMistakeContext(StudentResult result, Assignment assignment)
    {
        var questions = JsonSerializer.Deserialize<List<QuestionDto>>(assignment.Questions) ?? new();
        var labels = QuestionLayout.Compute(questions).Labels;   // as the student sees them

        var wrongAnswers = result.StudentAnswers
            .Where(a => a.IsCorrect == false && a.QuestionIndex >= 0 && a.QuestionIndex < questions.Count)
            .OrderBy(a => a.QuestionIndex)
            .ToList();

        var wrong = wrongAnswers
            .Take(MaxMistakesInContext)
            .Select(a =>
            {
                var q = questions[a.QuestionIndex];
                var line = $"Q{labels[a.QuestionIndex]}: \"{q.Title}\". Student answered: \"{a.AnswerValue}\".";
                var correctText = ResolveAnswerKeyText(q);
                if (!string.IsNullOrWhiteSpace(correctText))
                    line += $" Correct answer: \"{correctText}\".";
                if (!string.IsNullOrWhiteSpace(a.AiSummary))
                    line += $" Grading feedback: {Truncate(a.AiSummary, MaxFeedbackChars)}";
                return line;
            })
            .ToList();

        var header = $"Assignment: {assignment.Title}. Score: {result.Score}%.";

        if (wrong.Count == 0)
            return header + " The student answered every graded question correctly — there is no mistake to " +
                   "explain here. If asked to explain a mistake, say there wasn't one and offer to explain a " +
                   "concept from the assignment instead.";

        var extra = wrongAnswers.Count - wrong.Count;
        var footer = extra > 0 ? $"\n(and {extra} more wrong answer(s) not shown here)" : "";

        return header + " Questions the student got wrong:\n" + string.Join("\n", wrong) + footer;
    }

    private static string Truncate(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars] + "…";

    /// <summary>
    /// A choice question's AnswerKey is a bare option letter ("B"), meaningless to
    /// the tutor without the option list — this resolves it to the option's actual
    /// text. Any other question type's key is already human-readable as-is.
    /// </summary>
    private static string ResolveAnswerKeyText(QuestionDto q)
    {
        if (string.IsNullOrWhiteSpace(q.AnswerKey)) return "";

        if (q.AnswerKey.Length == 1 && char.IsLetter(q.AnswerKey[0]) && !string.IsNullOrWhiteSpace(q.Options))
        {
            try
            {
                var options = JsonSerializer.Deserialize<List<string>>(q.Options) ?? new();
                var index   = char.ToUpperInvariant(q.AnswerKey[0]) - 'A';
                if (index >= 0 && index < options.Count)
                    return options[index];
            }
            catch (JsonException) { /* fall through to the raw key */ }
        }

        return q.AnswerKey;
    }

    /// <summary>Calls OpenRouter for a non-streaming tutor completion and returns the reply text.</summary>
    private async Task<string> CallTutorAsync(List<object> chatMessages)
    {
        var apiKey  = _config["OpenRouter:ApiKey"]  ?? "";
        var baseUrl = _config["OpenRouter:BaseUrl"] ?? "https://openrouter.ai/api/v1";
        var model   = TutorModel();

        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("OpenRouter API key is not configured.");

        using var http = _httpFactory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var payload = new { model, temperature = 0.5, max_tokens = TutorMaxReplyTokens, messages = chatMessages };
        var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        var response = await http.PostAsync($"{baseUrl.TrimEnd('/')}/chat/completions", content);
        var body     = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new Exception($"AI service returned {(int)response.StatusCode}.");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
                  .GetProperty("choices")[0]
                  .GetProperty("message")
                  .GetProperty("content")
                  .GetString() ?? "";
    }

    // ── CHAT STREAM (SSE) ──────────────────────────────────────────────────────

    /// <summary>
    /// Server-Sent Events endpoint for real-time AI tutor streaming.
    /// Proxies to OpenRouter API using config from appsettings.json.
    ///
    /// The controller is Student-only, but a teacher previewing their own
    /// assignment needs to be able to try the tutor too — [AllowAnonymous] opts
    /// this one action out of that class-level restriction, and the role +
    /// ownership check below stands in for it manually.
    /// </summary>
    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("ai")]
    public async Task ChatStream([FromBody] TutorChatRequest request)
    {
        if (User.Identity?.IsAuthenticated != true ||
            !(User.IsInRole(Role.Student) || User.IsInRole(Role.Teacher)))
        {
            Response.StatusCode = 401;
            return;
        }

        Response.ContentType                  = "text/event-stream";
        Response.Headers["Cache-Control"]     = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var apiKey  = _config["OpenRouter:ApiKey"]  ?? "";
        var baseUrl = _config["OpenRouter:BaseUrl"] ?? "https://openrouter.ai/api/v1";
        var model   = TutorModel();

        // Load the assignment for context ONLY if the caller is allowed to see it:
        // a student assigned to it, or the teacher who owns it (Preview mode) —
        // so a student can't pull another assignment's questions into the tutor.
        Assignment? assignment = null;
        if (!string.IsNullOrEmpty(request.AssignmentId) && Guid.TryParse(request.AssignmentId, out var aId))
        {
            var currentUserId = CurrentStudentId;
            var isAuthorized = User.IsInRole(Role.Teacher)
                ? await _db.Assignments.AnyAsync(a => a.Id == aId
                    && (a.TeacherId == currentUserId
                        || a.Class.TeacherId == currentUserId
                        || a.Class.CoTeachers.Any(ct => ct.TeacherId == currentUserId)))
                : await _db.AssignmentStudents.AnyAsync(x => x.AssignmentId == aId && x.StudentId == currentUserId);

            if (isAuthorized)
                assignment = await _db.Assignments.FindAsync(aId);
        }

        // The teacher switched the AI Tutor off for this assignment: no tutor, even when asked for directly.
        if (assignment is { AllowAiTutor: false })
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            await WriteSseAsync(UiText.L("The AI Tutor is switched off for this assignment."));
            return;
        }

        var priorAssistantTurns = request.History?.Count(h => h.Role == "assistant") ?? 0;
        var allowReveal         = assignment?.AllowSolutionReveal ?? false;
        var systemPrompt        = BuildTutorSystemPrompt(request.Mode ?? "hint", priorAssistantTurns, allowReveal);
        var questionContext     = assignment is null ? "" : BuildQuestionContext(assignment);
        var activeContext       = assignment is null ? "" : BuildActiveQuestionContext(assignment, request, allowReveal);

        // Assemble messages
        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };

        if (!string.IsNullOrEmpty(questionContext))
            messages.Add(new { role = "system", content = questionContext });

        if (!string.IsNullOrEmpty(activeContext))
            messages.Add(new { role = "system", content = activeContext });

        // In the student's language, with the textbooks' terms.
        if (AiLanguage.Instruction(UiText.Current, HttpContext.RequestServices.GetRequiredService<MathGlossary>(),
                new[] { questionContext, activeContext, request.Message }.Concat(request.History?.Select(h => h.Content) ?? Enumerable.Empty<string?>())) is { } languageNote)
            messages.Add(new { role = "system", content = languageNote });

        if (request.History != null)
        {
            foreach (var h in TrimHistory(request.History))
                messages.Add(new { role = h.Role, content = h.Content });
        }

        messages.Add(new { role = "user", content = request.Message });

        var body = new
        {
            model,
            stream     = true,
            max_tokens = TutorMaxReplyTokens,
            messages
        };

        // What became of this request, for the attempt's activity (the server decides; the stream's parts are one request).
        // Its time is when it arrived, so it sorts right after the click that opened the tutor.
        var requestedAt = DateTime.UtcNow;
        var delivered = false;
        var failed    = false;
        try
        {
            using var httpClient  = _httpFactory.CreateClient();
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions");
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            httpRequest.Content = new StringContent(
                JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var httpResponse = await httpClient.SendAsync(
                httpRequest, HttpCompletionOption.ResponseHeadersRead);

            if (!httpResponse.IsSuccessStatusCode)
            {
                var errorBody = await httpResponse.Content.ReadAsStringAsync();
                _logger.LogError(
                    "ChatStream: OpenRouter returned {Status}: {Body}", httpResponse.StatusCode, errorBody);

                await WriteSseAsync("⚠️ Sorry, I couldn't reach the tutor right now. Please try again.");
                failed = true;
                return;
            }

            using var stream = await httpResponse.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream);

            while (!reader.EndOfStream)
            {
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;

                var data = line["data: ".Length..];
                if (data == "[DONE]") break;

                try
                {
                    using var doc = JsonDocument.Parse(data);
                    var deltaContent = doc.RootElement
                        .GetProperty("choices")[0]
                        .GetProperty("delta")
                        .GetProperty("content")
                        .GetString();

                    if (!string.IsNullOrEmpty(deltaContent))
                    {
                        await WriteSseAsync(deltaContent);
                        delivered = true;
                    }
                }
                catch { /* skip malformed chunk */ }
            }
        }
        catch (Exception ex)
        {
            failed = true;
            if (HttpContext.RequestAborted.IsCancellationRequested) return;   // the student left: recorded as interrupted below
            _logger.LogError(ex, "ChatStream failed");
            await WriteSseAsync("⚠️ Sorry, I couldn't reach the tutor right now. Please try again.");
        }
        finally
        {
            // A student's own request while working (a teacher previewing is not logged). Counted once per request id,
            // however many parts the answer streamed in.
            if (assignment is not null && request.Kind is not null && User.IsInRole(Role.Student))
            {
                var outcome = HttpContext.RequestAborted.IsCancellationRequested ? ActivityOutcome.Interrupted
                            : delivered && !failed ? ActivityOutcome.Received
                            : ActivityOutcome.Error;
                var kind = request.Kind switch
                {
                    "hint"    => ActivityKind.HintRequested,
                    "message" => ActivityKind.TutorMessage,
                    _         => ActivityKind.TutorRequest
                };
                var log = HttpContext.RequestServices.GetRequiredService<ActivityLogService>();
                var attemptNo = await log.CurrentAttemptAsync(assignment.Id, CurrentStudentId);
                if (request.Opened)   // the click that opened the tutor, on the server's clock, just before its first request
                    await log.RecordAsync(assignment.Id, CurrentStudentId, attemptNo, request.QuestionIndex,
                                          ActivityKind.TutorOpened, ActivityOutcome.Allowed, null, requestedAt.AddMilliseconds(-1));
                await log.RecordAsync(assignment.Id, CurrentStudentId, attemptNo, request.QuestionIndex, kind, outcome, request.RequestId, requestedAt);
            }
        }
    }

    // ── ACTIVITY (browser actions) ─────────────────────────────────────────────

    /// <summary>
    /// Copy / cut / paste inside the assignment and opening the AI tutor, reported by the page in small batches. Only
    /// these actions, only for the student's own attempt; a batch sent twice is stored once. A failure here never
    /// affects the work: the page just keeps the batch for later.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("activity")]
    public async Task<IActionResult> LogActivity([FromBody] ActivityLogService.BrowserBatch batch)
    {
        var result = await HttpContext.RequestServices.GetRequiredService<ActivityLogService>()
            .RecordBrowserBatchAsync(CurrentStudentId, batch);
        return result.Ok ? Json(new { ok = true, stored = result.Stored, duplicates = result.Duplicates })
                         : StatusCode(result.Error == "Not stored." ? 503 : 400, new { ok = false, error = result.Error });
    }

    /// <summary>
    /// Writes one text chunk as an SSE event. The chunk is JSON-encoded so it travels as a
    /// single line: a raw chunk containing a newline would break the "data: " framing (the
    /// lines after the first are dropped by the client, losing text and paragraph breaks),
    /// and leading or trailing whitespace reaches the browser exactly as the model produced it.
    /// </summary>
    private async Task WriteSseAsync(string chunk)
    {
        await Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n");
        await Response.Body.FlushAsync();
    }

    // ── HANDWRITTEN HELPERS ──────────────────────────────────────────────────────

    private static readonly HashSet<string> AllowedImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".bmp", ".gif"
    };

    /// <summary>Validates the uploaded image and resolves a usable MIME type.</summary>
    private static bool IsValidImage(IFormFile image, out string mimeType, out string error)
    {
        error    = string.Empty;
        mimeType = image.ContentType?.ToLowerInvariant() ?? "image/jpeg";

        var ext = Path.GetExtension(image.FileName).ToLowerInvariant();
        if (!AllowedImageExt.Contains(ext))
        {
            error = UiText.L("Only image files are supported (JPG, PNG, WEBP, HEIC, etc.).");
            return false;
        }

        const long maxBytes = 20 * 1024 * 1024; // 20 MB
        if (image.Length > maxBytes)
        {
            error = UiText.L("File is too large (max 20 MB).");
            return false;
        }

        // Normalise MIME if the browser sent something generic.
        if (!mimeType.StartsWith("image/", StringComparison.Ordinal))
            mimeType = ext switch
            {
                ".png"             => "image/png",
                ".webp"            => "image/webp",
                ".heic" or ".heif" => "image/heic",
                ".bmp"             => "image/bmp",
                ".gif"             => "image/gif",
                _                  => "image/jpeg"
            };

        return true;
    }

    /// <summary>Saves submission image bytes to protected storage and returns its web path.</summary>
    private Task<string> SaveImageBytesAsync(byte[] bytes, string ext, Guid studentId)
        => SubmissionStorage.SaveAsync(_env, bytes, ext, studentId);

}
