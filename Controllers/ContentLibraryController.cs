using Microsoft.AspNetCore.Authorization;
using SmartSchoolAI.Services.I18n;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services;
using SmartSchoolAI.ViewModels;
using System.Security.Claims;
using System.Text.Json;

namespace SmartSchoolAI.Controllers;

/// <summary>
/// Manages the teacher's personal question library.
/// All write operations are scoped to the authenticated teacher's email.
/// </summary>
[Authorize(Roles = "Teacher")]
public class ContentLibraryController : Controller
{
    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _env;

    public ContentLibraryController(AppDbContext db, IWebHostEnvironment env)
    {
        _db  = db;
        _env = env;
    }

    private string CurrentUserEmail => User.LibraryOwnerKey();

    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // The syllabus library is a thin layer over the same context; built here so the controller's constructor stays as is.
    private SyllabusService Syllabus => _syllabus ??= new SyllabusService(_db);
    private SyllabusService? _syllabus;

    /// <summary>
    /// The syllabus topic the form chose, if it is one a teacher may link to (in a published version). A question
    /// that already links to <paramref name="current"/> keeps it even when the form sends it back unchanged.
    /// </summary>
    private async Task<Guid?> LinkableTopicAsync(Guid? chosen, Guid? current = null)
    {
        if (chosen is null || chosen == Guid.Empty) return null;
        if (chosen == current) return current;
        return await Syllabus.IsLinkableAsync(chosen.Value) ? chosen : null;
    }

    private Task<Question?> FindOwnedQuestionAsync(Guid id)
        => _db.Questions.FirstOrDefaultAsync(q => q.Id == id && q.CreatedByEmail == CurrentUserEmail);

    /// <summary>
    /// Reads the hidden state the Create page's canvas/table panels serialise for
    /// "visual" question types and folds it into one JSON blob to store on the
    /// question. Each panel already produces its own shape — this just picks the
    /// one matching <paramref name="type"/> (or assembles it from loose fields for
    /// the panels that don't keep a single hidden JSON field) so none of it is
    /// silently dropped by model binding, which only knows the plain columns.
    /// </summary>
    /// <param name="isEdit">
    /// True when called from the Edit page. Its Table/Vertical/Fraction panels
    /// render with baked-in placeholder values (a default "2 rows / 4 cols / 3
    /// shaded", a default "+" operator, two blank-but-present table cells) and
    /// never pre-fill from the question's existing VisualState, so their fields
    /// always post *something* whether or not the teacher touched that panel.
    /// Treating that as real input would silently overwrite a saved answer grid
    /// with the defaults on any unrelated edit (e.g. just changing difficulty) —
    /// so those three types are skipped here until Edit gains pre-population.
    /// </param>
    private string? BuildVisualState(QuestionType type, bool isEdit = false)
    {
        string? Raw(string key) =>
            Request.Form.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.ToString() : null;

        switch (type)
        {
            case QuestionType.Graphing:
                return Raw("graphState");
            case QuestionType.GeometryDrawing:
                return Raw("geoState");
            case QuestionType.NumberLine:
            {
                // The canvas tool (Create page) posts one JSON blob; the simpler
                // Edit page instead posts start/end/step/answer as loose fields —
                // translate those into the same {min,max,step} shape the student
                // widget reads (elements/answer stays teacher-only, same as the
                // canvas tool's own answer points never reaching the student).
                var canvasState = Raw("nlState");
                if (canvasState is not null) return canvasState;

                var startStr = Raw("nlStart");
                var endStr   = Raw("nlEnd");
                var stepStr  = Raw("nlStep");
                var answer   = Raw("nlAnswer");
                if (startStr is null && endStr is null && stepStr is null && answer is null) return null;

                var elements = new List<object>();
                if (answer is not null)
                    foreach (var part in answer.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (double.TryParse(part, out var px))
                            elements.Add(new { type = "point", x = px });

                return JsonSerializer.Serialize(new
                {
                    min = double.TryParse(startStr, out var minV) ? minV : (double?)null,
                    max = double.TryParse(endStr,   out var maxV) ? maxV : (double?)null,
                    step = double.TryParse(stepStr, out var stepV) ? stepV : (double?)null,
                    elements
                });
            }
            case QuestionType.DotPlot:
                return Raw("dpState");
            case QuestionType.Protractor:
                return Raw("protState");

            case QuestionType.TableCheck:
            case QuestionType.TableText:
            {
                if (isEdit) return null;
                var headers = Request.Form.TryGetValue("tableHeaders", out var h) ? h.ToArray() : Array.Empty<string>();
                var cells   = Request.Form.TryGetValue("tableCell",    out var c) ? c.ToArray() : Array.Empty<string>();
                if (headers.Length == 0 && cells.Length == 0) return null;

                var rows = new List<string?[]>();
                for (int i = 0; i < cells.Length; i += Math.Max(headers.Length, 1))
                    rows.Add(cells.Skip(i).Take(Math.Max(headers.Length, 1)).ToArray());

                // Per-column: shown to the student as-is ("given"), or left blank
                // as the cell they need to fill in (the default — every column
                // used to behave this way before this toggle existed).
                var given = new bool[headers.Length];
                for (int col = 0; col < headers.Length; col++)
                    given[col] = Request.Form.ContainsKey($"tableColGiven_{col}");

                return JsonSerializer.Serialize(new { headers, rows, given });
            }

            case QuestionType.VerticalOperation:
            {
                if (isEdit) return null;
                var op       = Raw("vertOp");
                var operands = Request.Form.TryGetValue("vertOperands", out var o) ? o.ToArray() : Array.Empty<string>();
                if (op is null && operands.Length == 0) return null;
                return JsonSerializer.Serialize(new { op, operands });
            }

            case QuestionType.FractionModel:
            {
                if (isEdit) return null;
                var rows   = Raw("fracRows");
                var cols   = Raw("fracCols");
                var shaded = Raw("fracShaded");
                if (rows is null && cols is null && shaded is null) return null;
                return JsonSerializer.Serialize(new { rows, cols, shaded });
            }

            default:
                return null;
        }
    }

    // ── GET /ContentLibrary ───────────────────────────────────────────────────

    public async Task<IActionResult> Index(
        string? subject    = null,
        int?    grade      = null,
        string? difficulty = null,
        string? search     = null,
        Guid?   assignmentId = null,
        int?    page       = null,
        Guid?   syllabusVersion   = null,
        Guid?   syllabusComponent = null,
        Guid?   syllabusTopic     = null,
        Guid?   cambridgeImport   = null)
    {
        // A teacher's own questions, plus anything another teacher chose to
        // share ("Make visible to other teachers" — IsPublic). Without this,
        // every teacher could browse every other teacher's private library,
        // answer keys included.
        var query = _db.Questions.UsableBy(_db, User);

        if (!string.IsNullOrWhiteSpace(subject))
            query = query.Where(q => q.Subject == subject);

        if (grade.HasValue)
            query = query.Where(q => q.GradeLevel == grade);

        if (!string.IsNullOrWhiteSpace(difficulty) &&
            Enum.TryParse<DifficultyLevel>(difficulty, out var diff))
            query = query.Where(q => q.Difficulty == diff);

        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(q => q.Title.Contains(search));

        // "View questions" after a Cambridge import: exactly the questions that import saved (the teacher's own).
        if (cambridgeImport is { } importId)
        {
            var imp = await _db.CambridgeImports.Include(i => i.Parts)
                .FirstOrDefaultAsync(i => i.Id == importId && i.OwnerId == CurrentUserId);
            var savedIds = imp?.Parts.Where(p => p.SavedQuestionId != null).Select(p => p.SavedQuestionId!.Value).ToList() ?? new();
            query = query.Where(q => savedIds.Contains(q.Id));
            ViewBag.CambridgeImportFilter = imp?.Label ?? "an import";
        }

        // Syllabus filters: only questions a teacher explicitly linked to a topic — a free-text subject such as
        // "Quadratics" does not count. The narrowest filter given wins.
        if (syllabusTopic.HasValue)
            query = query.Where(q => q.SyllabusTopicId == syllabusTopic);
        else if (syllabusComponent.HasValue)
            query = query.Where(q => q.SyllabusTopic != null && q.SyllabusTopic.ComponentId == syllabusComponent);
        else if (syllabusVersion.HasValue)
            query = query.Where(q => q.SyllabusTopic != null && q.SyllabusTopic.Component.VersionId == syllabusVersion);

        // Ten per page, newest first; Id breaks ties so a question never shows on two pages.
        var (questions, pageInfo) = await query
            .OrderByDescending(q => q.CreatedAt).ThenByDescending(q => q.Id)
            .ToPageAsync(page);
        questions = GroupExamParts(questions);
        ViewBag.Page = pageInfo;
        // Questions by someone else (a colleague's, or shared with everyone): the author's name, no Edit/Delete.
        ViewBag.Me = CurrentUserEmail;
        var others = questions.Select(q => q.CreatedByEmail).Where(e => e != CurrentUserEmail).Distinct().ToList();
        ViewBag.Authors = others.Count == 0 ? new Dictionary<string, string>()
            : await _db.Users.Where(u => others.Contains(u.Email)).ToDictionaryAsync(u => u.Email, u => u.FullName);
        ViewBag.SyllabusLabels = await Syllabus.LabelsAsync(questions.Where(q => q.SyllabusTopicId.HasValue).Select(q => q.SyllabusTopicId!.Value));
        ViewBag.SyllabusCatalog = await Syllabus.CatalogAsync();
        if (assignmentId is null)
            ViewBag.CambridgeDrafts = await _db.CambridgeImports.Include(i => i.Parts)
                .Where(i => i.OwnerId == CurrentUserId && (!i.Parts.Any() || i.Parts.Any(p => p.Status != ImportPartStatus.Saved)))
                .OrderByDescending(i => i.UpdatedAt ?? i.CreatedAt).Take(5).AsSplitQuery().ToListAsync();
        ViewBag.CurrentSyllabusVersion   = syllabusVersion;
        ViewBag.CurrentSyllabusComponent = syllabusComponent;
        ViewBag.CurrentSyllabusTopic     = syllabusTopic;

        ViewBag.Subjects = await _db.Questions
            .UsableBy(_db, User).Where(q => q.Subject != null)
            .Select(q => q.Subject!)
            .Distinct()
            .OrderBy(s => s)
            .ToListAsync();

        ViewBag.CurrentSubject    = subject;
        ViewBag.CurrentGrade      = grade;
        ViewBag.CurrentDifficulty = difficulty;
        ViewBag.CurrentSearch     = search;
        ViewBag.AssignmentId      = assignmentId;

        return View(questions);
    }

    // ── GET /ContentLibrary/Create ────────────────────────────────────────────

    public IActionResult Create(Guid? assignmentId = null, int? defaultType = null)
    {
        ViewBag.AssignmentId = assignmentId;
        ViewBag.DefaultType  = defaultType;
        return View();
    }

    // ── POST /ContentLibrary/Create ───────────────────────────────────────────

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        string          title,
        QuestionType    type,
        DifficultyLevel difficulty,
        string?         subject,
        int?            gradeLevel,
        string          answerKey,
        string?         explanation,
        bool            isPublic,
        List<string>?   options,
        List<Guid>?     skillIds,
        string?         rubric = null,
        Guid?           syllabusTopicId = null)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            ViewBag.Error = UiText.L("Question text is required.");
            return View();
        }

        if (string.IsNullOrWhiteSpace(answerKey))
        {
            ViewBag.Error = UiText.L("Answer key is required.");
            return View();
        }

        var question = new Question
        {
            Title          = Services.HtmlText.StripHtml(title),
            Type           = type,
            Difficulty     = difficulty,
            Subject        = subject?.Trim(),
            GradeLevel     = gradeLevel,
            AnswerKey      = answerKey.Trim(),
            Explanation    = explanation?.Trim(),
            IsPublic       = isPublic,
            CreatedByEmail = CurrentUserEmail,
            Options        = JsonSerializer.Serialize(options  ?? new List<string>()),
            SkillIds       = JsonSerializer.Serialize(skillIds ?? new List<Guid>()),
            VisualState    = BuildVisualState(type),
            SyllabusTopicId = await LinkableTopicAsync(syllabusTopicId)
        };

        _db.Questions.Add(question);
        await _db.SaveChangesAsync();

        ActivityLog.Record(_env, "QuestionCreated", "Teacher", CurrentUserId, $"question={question.Id}");

        // If opened from assignment editor → attach and signal the parent frame
        if (Request.Form.TryGetValue("assignmentId", out var rawId)
            && Guid.TryParse(rawId, out var assignmentId)
            && assignmentId != Guid.Empty)
        {
            var assignment = await _db.Assignments
                .FirstOrDefaultAsync(a => a.Id == assignmentId
                    && (a.TeacherId == CurrentUserId
                        || a.Class.TeacherId == CurrentUserId
                        || a.Class.CoTeachers.Any(ct => ct.TeacherId == CurrentUserId)));

            if (assignment != null)
            {
                var list = JsonSerializer.Deserialize<List<JsonElement>>(assignment.Questions ?? "[]")
                           ?? new List<JsonElement>();

                // Same shape as ImportFromLibrary — options must be carried over or
                // choice questions render as a plain text box for the student.
                var qObj = new
                {
                    id          = question.Id,
                    title       = question.Title,
                    type        = (int)question.Type,
                    difficulty  = question.Difficulty.ToString(),
                    answerKey   = question.AnswerKey,
                    options     = JsonSerializer.Deserialize<List<string>>(question.Options) ?? new List<string>(),
                    visualState = question.VisualState,
                    // "Rubric / Grading notes" on the form: the mark scheme the AI marker follows.
                    markScheme  = string.IsNullOrWhiteSpace(rubric) ? null : rubric.Trim(),
                    syllabusTopicId = question.SyllabusTopicId
                };
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(qObj));
                list.Add(doc.RootElement.Clone());

                assignment.Questions = JsonSerializer.Serialize(list);
                assignment.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }

            // Return a tiny page that tells the parent window to reload
            return Content(
                "<script>window.parent.postMessage('questionSaved','*');</script>",
                "text/html");
        }

        TempData["Success"] = UiText.L("Question added to your library!");
        return RedirectToAction(nameof(Index));
    }

    // ── GET /ContentLibrary/Edit/{id} ─────────────────────────────────────────

    public async Task<IActionResult> Edit(Guid id)
    {
        var question = await FindOwnedQuestionAsync(id);
        if (question is null) return NotFound();

        ViewBag.CurrentOptions = JsonSerializer.Deserialize<List<string>>(question.Options) ?? new();

        return View(question);
    }

    // ── POST /ContentLibrary/Edit/{id} ────────────────────────────────────────

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        Guid id, string title, QuestionType type,
        DifficultyLevel difficulty, string? subject, int? gradeLevel,
        string answerKey, string? explanation, bool isPublic,
        List<string>? options, List<Guid>? skillIds, Guid? syllabusTopicId = null)
    {
        var question = await FindOwnedQuestionAsync(id);
        if (question is null) return NotFound();

        question.Title       = Services.HtmlText.StripHtml(title);
        question.Type        = type;
        question.Difficulty  = difficulty;
        question.Subject     = subject?.Trim();
        question.GradeLevel  = gradeLevel;
        question.AnswerKey   = answerKey.Trim();
        question.Explanation = explanation?.Trim();
        question.IsPublic    = isPublic;
        question.Options     = JsonSerializer.Serialize(options  ?? new List<string>());
        question.SkillIds    = JsonSerializer.Serialize(skillIds ?? new List<Guid>());
        // This page's type-specific panels don't cover every visual type (Graphing,
        // GeometryDrawing, DotPlot and Protractor have no editor here yet) — only
        // overwrite when the submitted form actually carried new panel state,
        // otherwise keep whatever the question already had.
        question.VisualState = BuildVisualState(type, isEdit: true) ?? question.VisualState;
        // The form always posts the picker's field: empty means "Remove link". Only the link changes — the subject,
        // the question text, its answer and marks are untouched by it.
        if (Request.HasFormContentType && Request.Form.ContainsKey("syllabusTopicId"))
            question.SyllabusTopicId = await LinkableTopicAsync(syllabusTopicId, question.SyllabusTopicId);
        // Exam-paper fields are on the form only for such questions; an older form without them changes nothing.
        if (Request.HasFormContentType)
        {
            if (Request.Form.TryGetValue("stem", out var stem)) question.Stem = string.IsNullOrWhiteSpace(stem) ? null : stem.ToString().Trim();
            if (Request.Form.TryGetValue("markScheme", out var ms)) question.MarkScheme = string.IsNullOrWhiteSpace(ms) ? null : ms.ToString().Trim();
            if (Request.Form.ContainsKey("requireDrawingField")) question.RequireDrawing = Request.Form["requireDrawing"].Contains("true");
            if (Request.Form.TryGetValue("marks", out var mk))
                question.Marks = int.TryParse(mk, out var m) && m is > 0 and <= 100 ? m : null;
        }
        question.UpdatedAt   = DateTime.UtcNow;

        await _db.SaveChangesAsync();

        TempData["Success"] = UiText.L("Question updated!");
        return RedirectToAction(nameof(Index));
    }

    // ── POST /ContentLibrary/Delete/{id} ──────────────────────────────────────

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, string? returnUrl = null)
    {
        var question = await FindOwnedQuestionAsync(id);
        if (question is null) return NotFound();

        question.DeletedAt = DateTime.UtcNow; // soft delete
        await _db.SaveChangesAsync();

        TempData["Success"] = UiText.L("Question removed from library.");
        // Back to the same page and filters the teacher was on (Index moves to the last page if this one is now empty).
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) &&
            returnUrl.StartsWith("/ContentLibrary", StringComparison.OrdinalIgnoreCase))
            return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    // ── POST /ContentLibrary/AttachToAssignment ────────────────────────────────

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AttachToAssignment(Guid questionId, Guid assignmentId)
    {
        var question   = await _db.Questions.UsableBy(_db, User).FirstOrDefaultAsync(q => q.Id == questionId);
        var assignment = await _db.Assignments.AccessibleBy(CurrentUserId).FirstOrDefaultAsync(a => a.Id == assignmentId);
        if (question is null || assignment is null) return NotFound();
        // Same rule as the assignment editor: once work has been handed in (or the assignment is closed) its
        // questions are frozen.
        var submitted = await _db.StudentResults.AnyAsync(r => r.AssignmentId == assignmentId && r.IsSubmitted);
        if (!assignment.AllowsQuestionEditing(submitted))
        {
            TempData["Error"] = UiText.L("This assignment's questions can no longer be changed.");
            return RedirectToAction(nameof(Index), new { assignmentId });
        }

        var list = JsonSerializer.Deserialize<List<JsonElement>>(assignment.Questions ?? "[]")
                   ?? new List<JsonElement>();
        await LibraryToAssignment.AddAsync(_env, assignment.Id, list, new[] { question });

        assignment.Questions = JsonSerializer.Serialize(list);
        assignment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        TempData["Success"] = UiText.L("'{0}' added to assignment.", question.Title);
        return RedirectToAction("Edit", "Assignments", new { id = assignmentId });
    }

    /// <summary>The parts of one exam question (same <see cref="Question.SourceGroupKey"/>) next to each other and in
    /// their order, where the first of them appears; everything else keeps its place.</summary>
    internal static List<Question> GroupExamParts(List<Question> page)
    {
        var groups = page.Where(q => q.SourceGroupKey != null).GroupBy(q => q.SourceGroupKey!)
                         .ToDictionary(g => g.Key, g => g.OrderBy(q => q.SourceKey, StringComparer.Ordinal).ToList());
        var done = new HashSet<string>();
        var result = new List<Question>();
        foreach (var q in page)
        {
            if (q.SourceGroupKey is null) { result.Add(q); continue; }
            if (done.Add(q.SourceGroupKey)) result.AddRange(groups[q.SourceGroupKey]);
        }
        return result;
    }

    // ── POST /ContentLibrary/AttachQuestionGroup — every part of one exam question at once ─────────────────────
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AttachQuestionGroup(string groupKey, Guid assignmentId)
    {
        var parts = await _db.Questions.UsableBy(_db, User)
            .Where(q => q.SourceGroupKey == groupKey && q.CreatedByEmail == CurrentUserEmail).ToListAsync();
        var assignment = await _db.Assignments.AccessibleBy(CurrentUserId).FirstOrDefaultAsync(a => a.Id == assignmentId);
        if (parts.Count == 0 || assignment is null) return NotFound();
        var submitted = await _db.StudentResults.AnyAsync(r => r.AssignmentId == assignmentId && r.IsSubmitted);
        if (!assignment.AllowsQuestionEditing(submitted))
        {
            TempData["Error"] = UiText.L("This assignment's questions can no longer be changed.");
            return RedirectToAction(nameof(Index), new { assignmentId });
        }
        var list = JsonSerializer.Deserialize<List<JsonElement>>(assignment.Questions ?? "[]") ?? new List<JsonElement>();
        var added = await LibraryToAssignment.AddAsync(_env, assignment.Id, list,
            parts.OrderBy(q => q.SourceKey, StringComparer.Ordinal));
        assignment.Questions = JsonSerializer.Serialize(list);
        assignment.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        TempData["Success"] = added == 0 ? "Every part of this question is already in the assignment."
                                         : $"Added {added} part{(added == 1 ? "" : "s")} of the question, under its shared text.";
        return RedirectToAction("Edit", "Assignments", new { id = assignmentId });
    }

    // ── GET /ContentLibrary/Figure/{id} — a library question's figure (own or shared questions only) ──────────

    [HttpGet("/ContentLibrary/Figure/{id:guid}")]
    public async Task<IActionResult> Figure(Guid id)
    {
        var path = await _db.Questions.UsableBy(_db, User).Where(q => q.Id == id).Select(q => q.ImagePath).FirstOrDefaultAsync();
        var bytes = SmartSchoolAI.Services.LibraryFileStorage.ReadLibraryFigure(_env, path);
        if (bytes is null) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        return File(bytes, "image/png");
    }

    // ── GET /ContentLibrary/GetQuestions (JSON API for Assignment modal) ───────

    [HttpGet]
    public async Task<IActionResult> GetQuestions(string? subject = null, int? grade = null, string? paper = null, int? year = null, Guid? topicId = null)
    {
        // Same "own + public" scoping as Index — this JSON feed powers the
        // "import from library" picker in the assignment editor and must not
        // hand another teacher's private questions (answer keys included) to
        // whoever calls it.
        var query = _db.Questions.UsableBy(_db, User);

        if (!string.IsNullOrWhiteSpace(subject))
            query = query.Where(q => q.Subject == subject);

        if (grade.HasValue)
            query = query.Where(q => q.GradeLevel == grade);

        if (!string.IsNullOrWhiteSpace(Request.Query["search"]))
        {
            var search = Request.Query["search"].ToString();
            query = query.Where(q => q.Title.Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(Request.Query["difficulty"]))
        {
            var diff = Request.Query["difficulty"].ToString();
            if (Enum.TryParse<DifficultyLevel>(diff, out var dl))
                query = query.Where(q => q.Difficulty == dl);
        }

        if (topicId.HasValue)
            query = query.Where(q => q.SyllabusTopicId == topicId);

        var rows = await query
            .Where(q => q.DeletedAt == null)
            .OrderByDescending(q => q.CreatedAt)
            .Select(q => new
            {
                q.Id,
                q.Title,
                Type       = q.Type.ToString(),
                Difficulty = q.Difficulty.ToString(),
                q.Subject,
                q.GradeLevel,
                q.AnswerKey,
                q.Options,
                q.SourceLabel,
                q.Stem,
                q.ImagePath,
                q.Marks,
                q.MarkScheme,
                Topic = q.SyllabusTopic == null ? null : (q.SyllabusTopic.Number == null ? "" : q.SyllabusTopic.Number + " ") + q.SyllabusTopic.Title,
                TopicGroup = q.SyllabusTopic == null ? null : q.SyllabusTopic.Component.Title
            })
            .ToListAsync();

        // Paper and year come from the question's source ("9709/12 · May/June 2026 · Q1(a)"), filtered here.
        var result = rows.Where(q =>
        {
            var (p, y) = LibrarySource.Parse(q.SourceLabel);
            return (string.IsNullOrWhiteSpace(paper) || p == paper) && (!year.HasValue || y == year);
        }).ToList();

        return Json(result);
    }

    // ── GET /ContentLibrary/GetQuestionFilters: the papers, years and syllabus topics of the questions the picker can
    // show, for its Paper / Year / Topic filters (only values that have questions).
    [HttpGet]
    public async Task<IActionResult> GetQuestionFilters()
    {
        var rows = await _db.Questions.UsableBy(_db, User)
            .Where(q => q.DeletedAt == null && (q.SourceLabel != null || q.SyllabusTopicId != null))
            .Select(q => new
            {
                q.SourceLabel,
                TopicId = q.SyllabusTopicId,
                Number = q.SyllabusTopic == null ? null : q.SyllabusTopic.Number,
                Title = q.SyllabusTopic == null ? null : q.SyllabusTopic.Title,
                Order = q.SyllabusTopic == null ? 0 : q.SyllabusTopic.Order,
                Group = q.SyllabusTopic == null ? null : q.SyllabusTopic.Component.Title,
                GroupNo = q.SyllabusTopic == null ? 0 : q.SyllabusTopic.Component.Number
            })
            .ToListAsync();
        var sources = rows.Select(r => LibrarySource.Parse(r.SourceLabel)).ToList();
        return Json(new
        {
            papers = sources.Where(s => s.Paper != null).Select(s => s.Paper!).Distinct().OrderBy(p => p).ToList(),
            years = sources.Where(s => s.Year != null).Select(s => s.Year!.Value).Distinct().OrderByDescending(y => y).ToList(),
            topics = rows.Where(r => r.TopicId != null)
                .GroupBy(r => r.TopicId)
                .Select(g => g.First())
                .OrderBy(r => r.GroupNo).ThenBy(r => r.Order)
                .Select(r => new { id = r.TopicId, label = (r.Number == null ? "" : r.Number + " ") + r.Title, group = r.Group })
                .ToList()
        });
    }

}
