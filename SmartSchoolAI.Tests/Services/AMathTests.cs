using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartSchoolAI.Controllers;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.AMath;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>
/// A* Math · Quadratics: the chapter is the client's, slide for slide, and a student's progress is saved safely —
/// only allowed fields, never moved backwards by a late or older save, never written into another account.
/// </summary>
public class AMathTests : IDisposable
{
    private readonly FileDb _db = new();
    public void Dispose() => _db.Dispose();

    private static readonly AMathCatalog Catalog = new(DataDirectory());
    private static AMathChapter Chapter => Catalog.Quadratics;

    private static string DataDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Data", "AMath");
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    // ── The chapter ───────────────────────────────────────────────────────────

    [Fact]
    public void Chapter_HasTheFiftyOneSlides_InTheOriginalOrder()
    {
        var s = Chapter.Slides;
        Assert.Equal(51, s.Count);
        Assert.Equal(new[] { "intro", "vocab", "warmup" }, s.Take(3).Select(x => x.Key));
        // Each of the nine topics: theory, worked example, investigation, practice, error analysis.
        Assert.Equal(new[] { "theory", "worked", "lab", "practice", "error" }, s.Skip(3).Take(5).Select(x => x.Kind));
        Assert.Equal("1.1 · Factorisation / Theory", s[3].Label);
        Assert.Equal("1.9 · Line and curve intersections / Error analysis", s[47].Label);
        Assert.Equal(new[] { "reference", "final-lab", "exit-test" }, s.Skip(48).Select(x => x.Key));
        // The original addresses: #s-N, and #case-<id> for an investigation.
        Assert.Equal("s-51", s[50].Hash);
        Assert.Equal("quiz", s[50].Kind);
        Assert.Equal("case-garden", s[5].Hash);
        Assert.Equal("case-fountain", s[49].Hash);
        Assert.Equal(Enumerable.Range(1, 51), s.Select(x => x.Number));
        Assert.Equal(51, s.Select(x => x.Key).Distinct().Count());
    }

    [Fact]
    public void Chapter_Activities_AreTheCheckedQuestionsAndTheTenInvestigations()
    {
        Assert.Equal(10, Chapter.Labs.Count);
        // The first exit test (exam-0 … exam-8) is kept for earlier answers but is no longer an activity: the exit test is "exit".
        Assert.DoesNotContain("q:exam-8", Chapter.Activities);
        Assert.Contains("exam-8", Chapter.Questions.Keys);
        Assert.Contains("exit", Chapter.Activities);
        Assert.Contains("q:warm-2", Chapter.Activities);
        Assert.Contains("lab:garden", Chapter.Activities);
        Assert.DoesNotContain(Chapter.Activities, a => a.StartsWith("q:hw-"));          // homework has no slide in the chapter
        Assert.Equal(Chapter.Questions.Count - 9 + 10 + 1, Chapter.Activities.Count);
        Assert.Equal(new[] { 1, 9, 2 }, Chapter.Labs["garden"].Params["w"]);
    }

    // ── Normalising ───────────────────────────────────────────────────────────

    [Fact]
    public void Normalise_KeepsOnlyKnownIdsAndAllowedValues()
    {
        var raw = Json("""
        {"answers":{"exam-0":{"inputs":["-2","3/2","extra"],"pick":7,"status":"ok","first":true,"show":true,"evil":"<script>"},
                    "nope-1":{"status":"ok"}},
         "labs":{"garden":{"model":{"w":4,"hack":99,"found":[1]},"experiment":true,"reason":true,"answer":"0123456789012345678901234567890","notice":"x"},
                 "ufo":{"experiment":true}},
         "steps":{"0":99,"42":1},"notes":{"0":"my note","x":"no"},"form":7,"script":"<b>"}
        """);
        var n = AMathProgressService.Normalise(Chapter, raw);

        var exam = n["answers"]!["exam-0"]!.AsObject();
        Assert.Equal(2, exam["inputs"]!.AsArray().Count);           // as many boxes as the question has
        Assert.Equal(-1, (int)exam["pick"]!);                       // no such choice
        Assert.True((bool)exam["first"]!);
        Assert.Null(exam["evil"]);
        Assert.Null(n["answers"]!["nope-1"]);
        var garden = n["labs"]!["garden"]!.AsObject();
        Assert.Equal(4, (int)garden["model"]!["w"]!);
        Assert.Null(garden["model"]!["hack"]);
        Assert.Empty(garden["model"]!["found"]!.AsArray());         // the garden pins nothing
        Assert.Equal(24, ((string)garden["answer"]!).Length);
        Assert.Null(n["labs"]!["ufo"]);
        Assert.Equal(Chapter.WorkedSteps[0], (int)n["steps"]!["0"]!);
        Assert.Null(n["steps"]!["42"]);
        Assert.Equal("my note", (string)n["notes"]!["0"]!);
        Assert.Null(n["form"]);
        Assert.Null(n["script"]);
    }

    // ── Saving ────────────────────────────────────────────────────────────────

    private async Task<(AMathProgressService service, User student)> StudentAsync()
    {
        var student = await _db.UserAsync(Role.Student, "Learner");
        return (new AMathProgressService(_db.NewContext()), student);
    }

    private static AMathProgressService.SaveRequest Save(Guid session, long seq, string slide, string state)
        => new(session, seq, slide, Json(state));

    [Fact]
    public async Task Save_StoresPositionAndCompletion_AndALateSaveFromTheSamePageChangesNothing()
    {
        var (svc, s) = await StudentAsync();
        var page = Guid.NewGuid();
        var r1 = await svc.SaveAsync(s.Id, Chapter, Save(page, 1, "u1-lab", """{"labs":{"garden":{"model":{"w":4},"experiment":true,"reason":true}}}"""));
        Assert.Equal(AMathProgressService.SaveStatus.Saved, r1.Status);
        Assert.Equal(1, r1.Completed);
        var r2 = await new AMathProgressService(_db.NewContext()).SaveAsync(s.Id, Chapter, Save(page, 3, "u2-theory", "{}"));
        Assert.Equal(AMathProgressService.SaveStatus.Saved, r2.Status);

        // Save 2 of the same page arrives after save 3: ignored. Save 3 again (a retry): ignored, nothing changes.
        var late = await new AMathProgressService(_db.NewContext()).SaveAsync(s.Id, Chapter, Save(page, 2, "intro", "{}"));
        Assert.Equal(AMathProgressService.SaveStatus.Repeated, late.Status);
        var again = await new AMathProgressService(_db.NewContext()).SaveAsync(s.Id, Chapter, Save(page, 3, "u2-theory", "{}"));
        Assert.Equal(AMathProgressService.SaveStatus.Repeated, again.Status);

        var snap = await new AMathProgressService(_db.NewContext()).GetAsync(s.Id, Chapter);
        Assert.Equal("u2-theory", snap.LastSlide);
        Assert.Equal(new[] { "lab:garden" }, snap.Completed);
        Assert.Equal(4, (int)JsonNode.Parse(snap.State)!["labs"]!["garden"]!["model"]!["w"]!);
    }

    [Fact]
    public async Task Save_FromAnOlderTab_NeverUndoesCompletionOrTheFirstAttempt()
    {
        var (svc, s) = await StudentAsync();
        Guid tabA = Guid.NewGuid(), tabB = Guid.NewGuid();
        // Tab A: exam question 1 wrong first, then right; the garden done.
        await svc.SaveAsync(s.Id, Chapter, Save(tabA, 1, "exit-test",
            """{"answers":{"exam-0":{"inputs":["1","2"],"status":"ok","first":false}},"labs":{"garden":{"experiment":true,"reason":true}}}"""));
        // Tab B, opened before: never touched exam-0 or the garden, and claims a "first" of true for exam-0.
        var r = await new AMathProgressService(_db.NewContext()).SaveAsync(s.Id, Chapter, Save(tabB, 1, "u3-theory",
            """{"answers":{"exam-0":{"inputs":["",""],"status":"","first":null},"exam-1":{"inputs":["5","6"],"status":"ok","first":true}},"labs":{"garden":{"model":{"w":2}}}}"""));
        Assert.Equal(1, r.Completed);                                       // only current activities count (exam-* is the first exit test)

        var tabC = Guid.NewGuid();
        await new AMathProgressService(_db.NewContext()).SaveAsync(s.Id, Chapter, Save(tabC, 1, "u3-theory",
            """{"answers":{"exam-0":{"inputs":["9","9"],"status":"wrong","first":true}},"labs":{"garden":{"model":{"w":7},"experiment":false,"reason":false}}}"""));

        var state = JsonNode.Parse((await new AMathProgressService(_db.NewContext()).GetAsync(s.Id, Chapter)).State)!;
        Assert.False((bool)state["answers"]!["exam-0"]!["first"]!);        // the first submitted answer stays the first
        Assert.True((bool)state["answers"]!["exam-1"]!["first"]!);
        Assert.True((bool)state["labs"]!["garden"]!["experiment"]!);       // once done, done
        var snap = await new AMathProgressService(_db.NewContext()).GetAsync(s.Id, Chapter);
        Assert.Equal(new[] { "lab:garden", "q:exam-0", "q:exam-1" }, snap.Completed);
    }

    [Fact]
    public async Task Save_RejectsAnUnknownSlideOrANonObject_AndKeepsStudentsApart()
    {
        var (svc, s) = await StudentAsync();
        Assert.Equal(AMathProgressService.SaveStatus.Invalid, (await svc.SaveAsync(s.Id, Chapter, Save(Guid.NewGuid(), 1, "s-99", "{}"))).Status);
        Assert.Equal(AMathProgressService.SaveStatus.Invalid,
            (await svc.SaveAsync(s.Id, Chapter, new AMathProgressService.SaveRequest(Guid.NewGuid(), 1, "intro", Json("[1]")))).Status);

        var other = await _db.UserAsync(Role.Student, "Other");
        await svc.SaveAsync(s.Id, Chapter, Save(Guid.NewGuid(), 1, "exit-test", """{"answers":{"warm-0":{"inputs":["x"],"status":"ok"}}}"""));
        var theirs = await new AMathProgressService(_db.NewContext()).GetAsync(other.Id, Chapter);
        Assert.Null(theirs.LastSlide);
        Assert.Empty(theirs.Completed);
        Assert.Equal("{}", theirs.State);
    }

    [Fact]
    public async Task Controller_RefusesASaveForAnotherAccount_AndOnlyStudentsMaySave()
    {
        var (svc, s) = await StudentAsync();
        var controller = new AMathController(_db.NewContext(), Catalog, svc, new ExitTestService(_db.NewContext()), new ExerciseProgressService(_db.NewContext()), new SmartSchoolAI.Services.I18n.MaterialText(Path.GetTempPath()));
        ControllerTestContext.SignIn(controller, s.Id, "s@example.test", "Student");
        var body = new AMathController.SaveProgressBody(Guid.NewGuid(), Guid.NewGuid(), 1, "intro", Json("{}"));   // opened for someone else
        Assert.IsType<ConflictObjectResult>(await controller.SaveProgress("Quadratics", body));
        Assert.IsType<NotFoundResult>(await controller.SaveProgress("Nope", body with { UserId = s.Id }));
        Assert.IsType<OkObjectResult>(await controller.SaveProgress("Quadratics", body with { UserId = s.Id }));

        var save = typeof(AMathController).GetMethod(nameof(AMathController.SaveProgress))!;
        Assert.Equal(Role.Student, save.GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        Assert.NotNull(save.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.Equal("Student,Teacher,Admin", typeof(AMathController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    }

    // ── Practice on the coursebook exercises ──────────────────────────────────

    [Fact]
    public async Task Exercise_practice_keeps_the_parts_tried_and_solved_per_student()
    {
        var chapter = Catalog.ByKey("pm1-coordinate-geometry")!;
        var exercise = chapter.Exercise("3A")!;
        var student = await _db.UserAsync(Role.Student, "Learner");
        var other = await _db.UserAsync(Role.Student, "Other");

        await new ExerciseProgressService(_db.NewContext()).RecordAsync(student.Id, chapter, exercise, "q1a", correct: false);
        await new ExerciseProgressService(_db.NewContext()).RecordAsync(student.Id, chapter, exercise, "q1a", correct: true);
        await new ExerciseProgressService(_db.NewContext()).RecordAsync(student.Id, chapter, exercise, "q1b", correct: false);
        // A wrong check later does not take a solved part away.
        await new ExerciseProgressService(_db.NewContext()).RecordAsync(student.Id, chapter, exercise, "q1a", correct: false);
        await new ExerciseProgressService(_db.NewContext()).RecordAsync(other.Id, chapter, exercise, "q2a", correct: true);

        var all = await new ExerciseProgressService(_db.NewContext()).ForStudentsAsync(new[] { student.Id, other.Id }, new[] { chapter.Key });
        var mine = all[student.Id]["pm1-coordinate-geometry/3A"];
        Assert.Equal(new[] { "q1a" }, mine.Solved.Order());
        Assert.Equal(new[] { "q1a", "q1b" }, mine.Tried.Order());
        Assert.Equal(new[] { "q2a" }, all[other.Id]["pm1-coordinate-geometry/3A"].Solved);
        Assert.Single(_db.NewContext().AMathExerciseProgress.Where(p => p.StudentId == student.Id));
        Assert.True(ExerciseProgressService.Checkable(exercise) < exercise.Test.Parts.Count + 1);
    }
}
