using System.Security.Claims;
using SmartSchoolAI.Services.I18n;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.AMath;
using SmartSchoolAI.ViewModels;

namespace SmartSchoolAI.Controllers;

/// <summary>
/// Cambridge Mathematics 9709 (A* Math): the course page (/AMath), its chapters (/AMath/Quadratics,
/// /AMath/{book}/{chapter}), progress, exit tests, and the teacher's review of answers marked by hand.
/// Students learn and their progress and attempts are saved. Teachers and administrators preview: every page works —
/// the drawing tool too — but nothing is saved and no attempt is made.
/// An exit test is a self-check: nothing here writes a grade (StudentResults, the gradebook).
/// </summary>
[Authorize(Roles = "Student,Teacher,Admin")]
public class AMathController : Controller
{
    private readonly AppDbContext _db;
    private readonly AMathCatalog _catalog;
    private readonly AMathProgressService _progress;
    private readonly ExitTestService _exits;
    private readonly ExerciseProgressService _practice;
    private readonly MaterialText _text;

    public AMathController(AppDbContext db, AMathCatalog catalog, AMathProgressService progress, ExitTestService exits,
        ExerciseProgressService practice, MaterialText text)
    {
        _db = db;
        _text = text;
        _practice = practice;
        _catalog = catalog;
        _progress = progress;
        _exits = exits;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool IsStudent => User.IsInRole(Role.Student);

    // ── The course ─────────────────────────────────────────────────────────

    // GET /AMath — books and chapters, with Start lesson / Continue lesson and the student's progress.
    // GET /AMath?book=pm1 (or ps1, …) — the same page for one book only (the menu has one item per book).
    public async Task<IActionResult> Index(string? book = null)
    {
        var cards = new Dictionary<string, AMathChapterCard>();
        var attempted = IsStudent
            ? (await _db.AMathExitAttempts.Where(a => a.StudentId == CurrentUserId && a.Status != AMathAttemptStatus.Draft)
                    .Select(a => a.ChapterKey).Distinct().ToListAsync()).ToHashSet()
            : new HashSet<string>();
        foreach (var chapter in _catalog.Chapters)
        {
            if (!chapter.Available) { cards[chapter.Key] = new AMathChapterCard(chapter, 0, 0, null, null); continue; }
            var (done, total, last) = IsStudent ? await _progress.SummaryAsync(CurrentUserId, chapter) : (0, chapter.Activities.Count, null);
            if (attempted.Contains(chapter.Key)) done++;
            cards[chapter.Key] = new AMathChapterCard(chapter, done, total, chapter.SlideByKey(last), await SyllabusTopicAsync(chapter));
        }
        var only = _catalog.Groups.SelectMany(g => g.Books).FirstOrDefault(b => b.Key == book);
        return View(new AMathIndexViewModel { Catalog = _catalog, Cards = cards, Preview = !IsStudent, Book = only });
    }

    // GET /AMath/Quadratics — the first chapter, at its original address (links to its slides keep working).
    public async Task<IActionResult> Quadratics() => await ChapterView(_catalog.Quadratics);

    // GET /AMath/{book}/{chapter} — any other chapter, on the shared lesson engine.
    [HttpGet("/AMath/{book}/{slug}")]
    public async Task<IActionResult> Lesson(string book, string slug)
    {
        var chapter = _catalog.ByBookAndSlug(book, slug);
        if (chapter is null) return NotFound();
        if (chapter.Engine == "quadratics") return Redirect(chapter.Path);
        if (!chapter.Available) return RedirectToAction(nameof(Index));
        return await ChapterView(chapter);
    }

    // ── Coursebook exercises (practice) ────────────────────────────────────

    // GET /AMath/{book}/{chapter}/Exercise/{id} — one exercise of the coursebook ("3A"), every question as printed. The
    // student checks a part and may open the book's answer. Practice only: nothing is saved, for students or teachers.
    [HttpGet("/AMath/{book}/{slug}/Exercise/{id}")]
    public async Task<IActionResult> Exercise(string book, string slug, string id)
    {
        var chapter = _catalog.ByBookAndSlug(book, slug);
        if (chapter?.Exercise(id) is not { } exercise) return NotFound();
        var classes = User.IsInRole(Role.Teacher)
            ? await _db.Classes.AccessibleBy(CurrentUserId).OrderBy(c => c.Name).Select(c => new AMathClassOption(c.Id, c.Name)).ToListAsync()
            : new List<AMathClassOption>();
        var practice = IsStudent ? await _practice.ForStudentAsync(CurrentUserId, new[] { chapter.Key }) : new();
        return View("Exercise", new AMathExerciseViewModel
        {
            Chapter = chapter, Exercise = exercise, Preview = !IsStudent, Classes = classes,
            Practice = chapter.Exercises.ToDictionary(e => e.Id, e => practice.GetValueOrDefault($"{chapter.Key}/{e.Id}") ?? ExercisePractice.None)
        });
    }

    // POST /AMath/{book}/{chapter}/Exercise/{id}/Assign — a teacher sets the exercise as homework for one of their classes:
    // a draft Homework assignment with every question of the exercise, opened in the assignment editor, where the
    // teacher picks the deadline and the students and publishes it as with any other assignment.
    [HttpPost("/AMath/{book}/{slug}/Exercise/{id}/Assign")]
    [Authorize(Roles = Role.Teacher)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignExercise(string book, string slug, string id, Guid classId,
        [FromServices] IWebHostEnvironment env)
    {
        var chapter = _catalog.ByBookAndSlug(book, slug);
        if (chapter?.Exercise(id) is not { } exercise) return NotFound();
        if (!await _db.Classes.AccessibleBy(CurrentUserId).AnyAsync(c => c.Id == classId))
        {
            TempData["Error"] = UiText.L("Choose one of your classes.");
            return Redirect(exercise.Path);
        }

        var assignment = new Assignment
        {
            Title       = ExerciseToAssignment.Title(chapter, exercise),
            Description = ExerciseToAssignment.Description(chapter, exercise),
            ClassId     = classId,
            TeacherId   = CurrentUserId,
            Type        = AssignmentType.Homework,
            Status      = AssignmentStatus.Draft,
            Questions   = "[]"
        };
        assignment.Questions = ExerciseToAssignment.Serialize(await ExerciseToAssignment.BuildAsync(env, exercise, assignment.Id));
        _db.Assignments.Add(assignment);
        await _db.SaveChangesAsync();
        Services.ActivityLog.Record(env, "AssignmentCreated", "Teacher", CurrentUserId,
            $"assignment={assignment.Id} class={classId} exercise={chapter.BookKey}/{exercise.Id}");

        TempData["Success"] = UiText.L("Exercise {0} is ready as a draft homework. Set the deadline and the students, then publish it.", exercise.Id);
        return Redirect($"/Assignments/Edit/{assignment.Id}");
    }

    public sealed record ExerciseCheckBody(string? Part, JsonObject? Answers, bool Reveal);

    // POST /AMath/{book}/{chapter}/Exercise/{id}/Check — one part: which boxes are right; with reveal, the book's answer
    // (also for "show that" parts, which have no boxes). The keys never leave the server.
    [HttpPost("/AMath/{book}/{slug}/Exercise/{id}/Check")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> CheckExercise(string book, string slug, string id, [FromBody] ExerciseCheckBody? body)
    {
        var chapter = _catalog.ByBookAndSlug(book, slug);
        if (chapter?.Exercise(id) is not { } exercise) return NotFound();
        if (body?.Part is null || exercise.Test.Part(body.Part) is not { } part) return BadRequest(new { ok = false, error = UiText.L("No such part.") });
        var given = body.Answers ?? new JsonObject();
        var results = part.Inputs.Count == 0 ? new Dictionary<string, bool>() : ExitTest.Check(part, given);
        var correct = results.Count > 0 && results.Values.All(v => v);
        // A student's Check is their practice: recorded for them and their teachers (not "Show answer", not a blank part).
        int? solved = null;
        if (IsStudent && !body.Reveal && part.Inputs.Count > 0 && given.Any(a => a.Value is not null && a.Value.ToString().Trim() is not ("" or "-1")))
        {
            await _practice.RecordAsync(CurrentUserId, chapter, exercise, part.Id, correct);
            solved = (await _practice.ForStudentAsync(CurrentUserId, new[] { chapter.Key }))
                .GetValueOrDefault($"{chapter.Key}/{exercise.Id}")?.Solved.Count;
        }
        var source = exercise.Test.Definition["questions"]!.AsArray().SelectMany(q => q!["parts"]!.AsArray()).First(p => (string?)p!["id"] == part.Id)!;
        return Ok(new
        {
            ok = true, results, correct, solved, total = ExerciseProgressService.Checkable(exercise),
            answer = body.Reveal ? _text.Text((string?)source["answer"]) : null,
            note = body.Reveal && (string?)source["note"] is { } note ? _text.Text(note) : null
        });
    }

    private async Task<IActionResult> ChapterView(AMathChapter chapter)
    {
        var snapshot = IsStudent ? await _progress.GetAsync(CurrentUserId, chapter) : new AMathProgressService.Snapshot(null, Array.Empty<string>(), "{}");
        JsonObject? exit = null;
        if (chapter.Exit is { } test) exit = await ExitStateAsync(chapter, test);
        if (exit?["attempts"] is JsonArray { Count: > 0 }) snapshot = snapshot with { Completed = snapshot.Completed.Append("exit").ToList() };
        return View("Chapter", new AMathChapterViewModel
        {
            Chapter = chapter, Progress = snapshot, Preview = !IsStudent, UserId = CurrentUserId,
            SyllabusTopic = await SyllabusTopicAsync(chapter), Exit = exit
        });
    }

    /// <summary>The exit test as the page needs it: the questions (no keys), the draft, and the attempts with what may be shown.</summary>
    private async Task<JsonObject> ExitStateAsync(AMathChapter chapter, ExitTest test)
    {
        var state = new JsonObject { ["test"] = JsonNode.Parse(_text.Json(test.PublicJson)), ["max"] = test.MaxScore };
        if (!IsStudent) { state["attempts"] = new JsonArray(); return state; }
        var draft = await _exits.DraftAsync(CurrentUserId, test);
        state["draft"] = draft is not null && draft.TestVersion == test.Version ? JsonNode.Parse(draft.Answers) : new JsonObject();
        var attempts = await _exits.AttemptsAsync(CurrentUserId, chapter.Key);
        state["attempts"] = new JsonArray(attempts.Select(a => (JsonNode)InLanguage(ExitTestService.View(a, test))).ToArray());
        return state;
    }

    /// <summary>An attempt as the page shows it, its solutions in the page's language (the student's answers as given).</summary>
    private JsonObject InLanguage(JsonObject attempt)
    {
        _text.Swap(attempt["keys"]);
        return attempt;
    }

    // ── Progress ───────────────────────────────────────────────────────────

    // POST /AMath/Quadratics/Progress, /AMath/{book}/{chapter}/Progress — the student's own progress (JSON; X-CSRF-TOKEN).
    [HttpPost("/AMath/{chapter}/Progress")]
    [Authorize(Roles = Role.Student)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(AMathProgressService.MaxStateBytes + 8 * 1024)]
    public async Task<IActionResult> SaveProgress(string chapter, [FromBody] SaveProgressBody? body)
        => await Save(_catalog.BySlug(chapter), body);

    [HttpPost("/AMath/{book}/{slug}/Progress")]
    [Authorize(Roles = Role.Student)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(AMathProgressService.MaxStateBytes + 8 * 1024)]
    public async Task<IActionResult> SaveLessonProgress(string book, string slug, [FromBody] SaveProgressBody? body)
        => await Save(_catalog.ByBookAndSlug(book, slug) is { Engine: "lesson" } c ? c : null, body);

    private async Task<IActionResult> Save(AMathChapter? found, SaveProgressBody? body)
    {
        if (found is null) return NotFound();
        if (body is null) return BadRequest(new { ok = false, error = UiText.L("No progress was sent.") });
        // The page was opened by another account (someone signed in as a different student in another tab of this
        // browser): never save one student's lesson into another's progress.
        if (body.UserId != CurrentUserId)
            return Conflict(new { ok = false, error = UiText.L("You are signed in as a different student. Reload the page.") });

        var result = await _progress.SaveAsync(CurrentUserId, found,
            new AMathProgressService.SaveRequest(body.SessionId, body.Sequence, body.Slide, body.State));
        return result.Status == AMathProgressService.SaveStatus.Invalid
            ? BadRequest(new { ok = false, error = result.Error })
            : Ok(new { ok = true, sequence = body.Sequence, completed = result.Completed, total = result.Total });
    }

    public sealed record SaveProgressBody(Guid UserId, Guid SessionId, long Sequence, string? Slide, JsonElement State);

    // ── Exit tests ─────────────────────────────────────────────────────────

    public sealed record ExitBody(Guid UserId, JsonElement? Answers);

    // POST /AMath/exit/{chapterKey}/draft — the answers being written (typed answers and drawings).
    [HttpPost("/AMath/exit/{chapterKey}/draft")]
    [Authorize(Roles = Role.Student)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ExitTestService.MaxAnswersBytes + 8 * 1024)]
    public async Task<IActionResult> SaveExitDraft(string chapterKey, [FromBody] ExitBody? body)
    {
        if (_catalog.ByKey(chapterKey)?.Exit is not { } test) return NotFound();
        if (body?.Answers is not { } answers) return BadRequest(new { ok = false, error = UiText.L("No answers were sent.") });
        if (body.UserId != CurrentUserId) return Conflict(new { ok = false, error = UiText.L("You are signed in as a different student. Reload the page.") });
        var (ok, error) = await _exits.SaveDraftAsync(CurrentUserId, test, answers);
        return ok ? Ok(new { ok = true }) : BadRequest(new { ok = false, error });
    }

    // POST /AMath/exit/{chapterKey}/submit — hands the attempt in; marked at once where it can be, otherwise reviewed.
    [HttpPost("/AMath/exit/{chapterKey}/submit")]
    [Authorize(Roles = Role.Student)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ExitTestService.MaxAnswersBytes + 8 * 1024)]
    public async Task<IActionResult> SubmitExit(string chapterKey, [FromBody] ExitBody? body)
    {
        if (_catalog.ByKey(chapterKey)?.Exit is not { } test) return NotFound();
        if (body is null) return BadRequest(new { ok = false, error = UiText.L("Nothing was sent.") });
        if (body.UserId != CurrentUserId) return Conflict(new { ok = false, error = UiText.L("You are signed in as a different student. Reload the page.") });
        var attempt = await _exits.SubmitAsync(CurrentUserId, test, body.Answers);
        if (attempt is null) return BadRequest(new { ok = false, error = UiText.L("The answers could not be read.") });
        return Ok(new { ok = true, attempt = InLanguage(ExitTestService.View(attempt, test)) });
    }

    // POST /AMath/exit/{chapterKey}/check — a teacher's preview: the answers marked and the solutions shown; nothing is saved.
    [HttpPost("/AMath/exit/{chapterKey}/check")]
    [Authorize(Roles = "Teacher,Admin")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ExitTestService.MaxAnswersBytes + 8 * 1024)]
    public IActionResult CheckExitPreview(string chapterKey, [FromBody] ExitBody? body)
    {
        if (_catalog.ByKey(chapterKey)?.Exit is not { } test) return NotFound();
        if (body?.Answers is not { } raw) return BadRequest(new { ok = false, error = UiText.L("No answers were sent.") });
        var answers = ExitTestService.Normalise(test, raw, out var error);
        if (answers is null) return BadRequest(new { ok = false, error });
        return Ok(new { ok = true, attempt = InLanguage(ExitTestService.PreviewCheck(test, answers)) });
    }

    // ── The teacher's review ───────────────────────────────────────────────

    // GET /AMath/Progress?classId=…&book=… — the class's practice on the coursebook exercises of one book: per student
    // and exercise, the parts solved out of those that can be checked, and when the student last practised.
    [HttpGet("/AMath/Progress")]
    [Authorize(Roles = Role.Teacher)]
    public async Task<IActionResult> Progress(Guid? classId, string? book)
    {
        var classes = await _db.Classes.AccessibleBy(CurrentUserId).OrderBy(c => c.Name)
            .Select(c => new AMathClassOption(c.Id, c.Name)).ToListAsync();
        var cls = classes.FirstOrDefault(c => c.Id == classId) ?? classes.FirstOrDefault();
        var books = _catalog.Books.Where(b => b.Chapters.Any(c => c.Exercises.Count > 0)).ToList();
        var selected = books.FirstOrDefault(b => b.Key == book) ?? books.FirstOrDefault();

        var students = new List<AMathProgressStudent>();
        var practice = new Dictionary<Guid, Dictionary<string, ExercisePractice>>();
        if (cls is not null && selected is not null)
        {
            students = await _db.ClassStudents.Where(cs => cs.ClassId == cls.Id && cs.Student.DeletedAt == null)
                .OrderBy(cs => cs.Student.FullName)
                .Select(cs => new AMathProgressStudent(cs.StudentId, cs.Student.FullName, cs.Student.Email)).ToListAsync();
            practice = await _practice.ForStudentsAsync(students.Select(s => s.Id), selected.Chapters.Select(c => c.Key));
        }
        return View("Progress", new AMathClassProgressViewModel
        {
            Classes = classes, Class = cls, Books = books, Book = selected, Students = students, Practice = practice
        });
    }

    // GET /AMath/Review — exit test attempts of the teacher's students: those waiting for review first.
    [HttpGet("/AMath/Review")]
    [Authorize(Roles = "Teacher,Admin")]
    public async Task<IActionResult> Review(string? show)
    {
        var q = _exits.ReviewableBy(CurrentUserId, User.IsInRole(Role.Admin));
        if (show != "all") q = q.Where(a => a.NeedsReview);
        var rows = await q.OrderByDescending(a => a.NeedsReview).ThenByDescending(a => a.SubmittedAt).Take(200)
            .Select(a => new { a.Id, a.ChapterKey, a.Number, a.NeedsReview, a.Status, a.Score, a.MaxScore, a.SubmittedAt, a.Student.FullName, a.Student.Email })
            .ToListAsync();
        return View("Review", new AMathReviewListViewModel
        {
            Show = show == "all" ? "all" : "waiting",
            Rows = rows.Select(r => new AMathReviewRow(r.Id, _catalog.ByKey(r.ChapterKey)?.Title ?? r.ChapterKey,
                _catalog.ByKey(r.ChapterKey)?.Course ?? "", r.Number, r.NeedsReview, r.Status, r.Score, r.MaxScore, r.SubmittedAt, r.FullName, r.Email)).ToList()
        });
    }

    // GET /AMath/Review/{id} — one attempt: the questions, the student's answers and drawings over the question's figure.
    [HttpGet("/AMath/Review/{id:guid}")]
    [Authorize(Roles = "Teacher,Admin")]
    public async Task<IActionResult> ReviewAttempt(Guid id)
    {
        var attempt = await _exits.ReviewableBy(CurrentUserId, User.IsInRole(Role.Admin)).Include(a => a.Student).FirstOrDefaultAsync(a => a.Id == id);
        if (attempt is null) return NotFound();
        var chapter = _catalog.ByKey(attempt.ChapterKey);
        if (chapter?.Exit is not { } test) return NotFound();
        return View("ReviewAttempt", new AMathReviewViewModel
        {
            Attempt = attempt, Chapter = chapter, SameVersion = attempt.TestVersion == test.Version,
            // The teacher sees the whole test with its keys and solutions.
            TestJson = test.Definition.ToJsonString(), ResultsJson = attempt.Results, AnswersJson = attempt.Answers
        });
    }

    // POST /AMath/Review/{id} — the teacher's marks for the parts that waited for review.
    [HttpPost("/AMath/Review/{id:guid}")]
    [Authorize(Roles = "Teacher,Admin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveReview(Guid id, [FromForm] Dictionary<string, string> marks)
    {
        var attempt = await _exits.ReviewableBy(CurrentUserId, User.IsInRole(Role.Admin)).FirstOrDefaultAsync(a => a.Id == id);
        if (attempt is null) return NotFound();
        if (_catalog.ByKey(attempt.ChapterKey)?.Exit is not { } test) return NotFound();
        var given = marks.Where(kv => kv.Key.StartsWith("mark-"))
            .Select(kv => (Part: kv.Key[5..], Ok: decimal.TryParse(kv.Value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var m), Mark: m))
            .Where(x => x.Ok).ToDictionary(x => x.Part, x => x.Mark);
        var (ok, error) = await _exits.ReviewAsync(attempt, test, given, CurrentUserId);
        TempData[ok ? "Success" : "Error"] = ok ? "Marks saved. The student can now see the result." : error;
        return RedirectToAction(nameof(ReviewAttempt), new { id });
    }

    /// <summary>The chapter's topic in the newest published Cambridge syllabus, when the syllabus library has it.</summary>
    private async Task<AMathSyllabusTopic?> SyllabusTopicAsync(AMathChapter chapter)
    {
        if (chapter.SyllabusComponent == 0) return null;
        var year = DateTime.UtcNow.Year;
        var topics = await _db.SyllabusTopics.AsNoTracking()
            .Where(t => t.Number == chapter.SyllabusTopic && t.Component.Number == chapter.SyllabusComponent
                     && t.Component.Version.Status == SyllabusVersionStatus.Published && t.Component.Version.Program.Code == chapter.SyllabusCode)
            .Select(t => new { t.Id, t.Title, Component = t.Component.Title, t.Component.Version.FirstExamYear, t.Component.Version.LastExamYear })
            .ToListAsync();
        var best = topics.OrderByDescending(t => t.FirstExamYear <= year && year <= t.LastExamYear).ThenByDescending(t => t.LastExamYear).FirstOrDefault();
        return best is null ? null : new AMathSyllabusTopic(best.Id, chapter.SyllabusCode, best.Component, chapter.SyllabusTopic, best.Title,
                                                            best.FirstExamYear == best.LastExamYear ? $"{best.FirstExamYear}" : $"{best.FirstExamYear}–{best.LastExamYear}");
    }
}
