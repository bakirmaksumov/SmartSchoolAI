using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.AMath;
using SmartSchoolAI.ViewModels;

namespace SmartSchoolAI.Controllers;

/// <summary>
/// A* Math, the interactive course: the course page (/AMath) and its chapters (/AMath/Quadratics).
/// Students learn and their progress is saved. Teachers and administrators can open a chapter to preview it: the page
/// works the same but saves nothing, and no student's progress is read or written.
/// A chapter's exit test is a self-check — nothing here writes a grade (StudentResults, the gradebook); graded work is
/// given through Assignments as usual.
/// </summary>
[Authorize(Roles = "Student,Teacher,Admin")]
public class AMathController : Controller
{
    private readonly AppDbContext _db;
    private readonly AMathCatalog _catalog;
    private readonly AMathProgressService _progress;

    public AMathController(AppDbContext db, AMathCatalog catalog, AMathProgressService progress)
    {
        _db = db;
        _catalog = catalog;
        _progress = progress;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool IsStudent => User.IsInRole(Role.Student);

    // GET /AMath — the course and its chapters, with Start lesson / Continue lesson.
    public async Task<IActionResult> Index()
    {
        var cards = new List<AMathChapterCard>();
        foreach (var chapter in _catalog.Chapters)
        {
            var (done, total, last) = IsStudent ? await _progress.SummaryAsync(CurrentUserId, chapter) : (0, chapter.Activities.Count, null);
            cards.Add(new AMathChapterCard(chapter, done, total, chapter.SlideByKey(last), await SyllabusTopicAsync(chapter)));
        }
        return View(new AMathIndexViewModel { Chapters = cards, Preview = !IsStudent });
    }

    // GET /AMath/Quadratics — the chapter. The slide comes from the address (#s-8, #case-garden) or, without one,
    // from the student's saved position; the page reads the fragment, which never reaches the server.
    public async Task<IActionResult> Quadratics()
    {
        var chapter = _catalog.Quadratics;
        var snapshot = IsStudent ? await _progress.GetAsync(CurrentUserId, chapter) : new AMathProgressService.Snapshot(null, Array.Empty<string>(), "{}");
        return View("Chapter", new AMathChapterViewModel
        {
            Chapter = chapter, Progress = snapshot, Preview = !IsStudent, UserId = CurrentUserId,
            SyllabusTopic = await SyllabusTopicAsync(chapter)
        });
    }

    // POST /AMath/Quadratics/Progress — saves the student's own progress (JSON; anti-forgery token in X-CSRF-TOKEN).
    [HttpPost("/AMath/{chapter}/Progress")]
    [Authorize(Roles = Role.Student)]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(AMathProgressService.MaxStateBytes + 8 * 1024)]
    public async Task<IActionResult> SaveProgress(string chapter, [FromBody] SaveProgressBody? body)
    {
        var found = _catalog.BySlug(chapter);
        if (found is null) return NotFound();
        if (body is null) return BadRequest(new { ok = false, error = "No progress was sent." });
        // The page was opened by another account (someone signed in as a different student in another tab of this
        // browser): never save one student's lesson into another's progress.
        if (body.UserId != CurrentUserId)
            return Conflict(new { ok = false, error = "You are signed in as a different student. Reload the page." });

        var result = await _progress.SaveAsync(CurrentUserId, found,
            new AMathProgressService.SaveRequest(body.SessionId, body.Sequence, body.Slide, body.State));
        return result.Status == AMathProgressService.SaveStatus.Invalid
            ? BadRequest(new { ok = false, error = result.Error })
            : Ok(new { ok = true, sequence = body.Sequence, completed = result.Completed, total = result.Total });
    }

    public sealed record SaveProgressBody(Guid UserId, Guid SessionId, long Sequence, string? Slide, JsonElement State);

    /// <summary>The chapter's topic in the newest published Cambridge syllabus, when the syllabus library has it.</summary>
    private async Task<AMathSyllabusTopic?> SyllabusTopicAsync(AMathChapter chapter)
    {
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
