using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services.AMath;

/// <summary>
/// Exit test attempts: the draft saved as the student works (typed answers and drawings), handing in (marked at once
/// where the answer can be checked; drawings and explanations wait for a teacher), and the teacher's review.
///
/// Keys stay here. Before an attempt is handed in the page has only the questions; after it, the marks, the right answers
/// and the solutions are shown once nothing in the attempt waits for a teacher — the same rule as other SmartSchoolAI work
/// ("Submitted · Needs review" until then).
/// </summary>
public class ExitTestService
{
    public const int MaxAnswersBytes = 256 * 1024;
    public const int MaxObjects = 300, MaxPathPoints = 600;
    private static readonly HashSet<string> ObjectTypes = new() { "point", "segment", "line", "curve", "label", "circle", "shade" };

    private readonly AppDbContext _db;
    public ExitTestService(AppDbContext db) => _db = db;

    // ── Draft ──────────────────────────────────────────────────────────────

    public async Task<AMathExitAttempt?> DraftAsync(Guid studentId, ExitTest test)
        => await _db.AMathExitAttempts.FirstOrDefaultAsync(a => a.StudentId == studentId && a.ChapterKey == test.ChapterKey && a.Status == AMathAttemptStatus.Draft);

    /// <summary>Saves the answers being written. A draft for an older version of the questions is started again.</summary>
    public async Task<(bool Ok, string? Error)> SaveDraftAsync(Guid studentId, ExitTest test, JsonElement answers)
    {
        var clean = Normalise(test, answers, out var error);
        if (clean is null) return (false, error);
        var json = clean.ToJsonString();
        if (json.Length > MaxAnswersBytes) return (false, "The answers are too large.");
        var draft = await DraftAsync(studentId, test);
        if (draft is null)
        {
            draft = new AMathExitAttempt { StudentId = studentId, ChapterKey = test.ChapterKey, Status = AMathAttemptStatus.Draft };
            _db.AMathExitAttempts.Add(draft);
        }
        draft.TestVersion = test.Version;
        draft.Answers = json;
        draft.MaxScore = test.MaxScore;
        draft.UpdatedAt = DateTime.UtcNow;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) when (_db.Entry(draft).State == EntityState.Added)
        {
            // Two first saves at once: the other one created the draft; save into it.
            _db.Entry(draft).State = EntityState.Detached;
            return await SaveDraftAsync(studentId, test, answers);
        }
        return (true, null);
    }

    // ── Handing in ─────────────────────────────────────────────────────────

    /// <summary>
    /// Hands in the draft (after saving the answers sent with the request). A repeated request after the draft was handed in
    /// finds no draft and returns the attempt it became — never a second attempt.
    /// </summary>
    public async Task<AMathExitAttempt?> SubmitAsync(Guid studentId, ExitTest test, JsonElement? answers)
    {
        if (answers is { } a)
        {
            var (ok, _) = await SaveDraftAsync(studentId, test, a);
            if (!ok) return null;
        }
        var draft = await DraftAsync(studentId, test);
        if (draft is null)
            return await _db.AMathExitAttempts.Where(x => x.StudentId == studentId && x.ChapterKey == test.ChapterKey && x.Status != AMathAttemptStatus.Draft)
                .OrderByDescending(x => x.Number).FirstOrDefaultAsync();
        if (draft.TestVersion != test.Version) draft.Answers = "{}";

        var results = test.Mark(JsonNode.Parse(draft.Answers)!.AsObject());
        draft.Results = JsonSerializer.Serialize(results.ToDictionary(r => r.Key, r => new { status = r.Value.Status, marks = r.Value.Marks, max = r.Value.Max }));
        draft.Score = results.Values.Sum(r => r.Marks);
        draft.MaxScore = test.MaxScore;
        draft.NeedsReview = results.Values.Any(r => r.Status == "review");
        draft.Status = AMathAttemptStatus.Submitted;
        draft.Number = await _db.AMathExitAttempts.CountAsync(x => x.StudentId == studentId && x.ChapterKey == test.ChapterKey && x.Status != AMathAttemptStatus.Draft) + 1;
        draft.SubmittedAt = draft.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return draft;
    }

    public Task<List<AMathExitAttempt>> AttemptsAsync(Guid studentId, string chapterKey)
        => _db.AMathExitAttempts.AsNoTracking()
            .Where(x => x.StudentId == studentId && x.ChapterKey == chapterKey && x.Status != AMathAttemptStatus.Draft)
            .OrderBy(x => x.Number).ToListAsync();

    /// <summary>The result is shown to the student: handed in, and nothing waits for the teacher.</summary>
    public static bool Visible(AMathExitAttempt a) => a.Status != AMathAttemptStatus.Draft && !a.NeedsReview;

    /// <summary>
    /// What the page shows for an attempt. Marks, right answers and solutions only when <see cref="Visible"/>; until then the
    /// status alone ("Submitted · Needs review").
    /// </summary>
    public static JsonObject View(AMathExitAttempt a, ExitTest? test)
    {
        var view = new JsonObject
        {
            ["id"] = a.Id.ToString(), ["number"] = a.Number, ["version"] = a.TestVersion,
            ["submittedAt"] = a.SubmittedAt?.ToString("o"), ["needsReview"] = a.NeedsReview,
            ["status"] = a.NeedsReview ? "Submitted · Needs review" : a.Status == AMathAttemptStatus.Reviewed ? "Reviewed" : "Marked",
            ["answers"] = JsonNode.Parse(a.Answers)
        };
        if (!Visible(a)) return view;
        view["score"] = a.Score; view["max"] = a.MaxScore;
        view["results"] = JsonNode.Parse(a.Results);
        if (test is not null && test.Version == a.TestVersion) view["keys"] = Keys(test);
        return view;
    }

    private static JsonObject Keys(ExitTest test)
    {
        var keys = new JsonObject();
        foreach (var q in test.Definition["questions"]!.AsArray())
            foreach (var p in q!["parts"]!.AsArray())
                keys[(string)p!["id"]!] = new JsonObject { ["key"] = p["key"]?.DeepClone(), ["solution"] = p["solution"]?.DeepClone() };
        return keys;
    }

    /// <summary>
    /// A teacher's check in preview: the answers marked as a student's would be, with the solutions — nothing saved.
    /// Drawings and explanations show as "review" (a teacher marks them).
    /// </summary>
    public static JsonObject PreviewCheck(ExitTest test, JsonObject answers)
    {
        var results = test.Mark(answers);
        var marked = new JsonObject();
        foreach (var (id, r) in results) marked[id] = new JsonObject { ["status"] = r.Status, ["marks"] = r.Marks, ["max"] = r.Max };
        return new JsonObject
        {
            ["preview"] = true, ["version"] = test.Version, ["score"] = results.Values.Sum(r => r.Marks), ["max"] = test.MaxScore,
            ["results"] = marked, ["keys"] = Keys(test)
        };
    }

    // ── The teacher's review ───────────────────────────────────────────────

    /// <summary>Attempts the teacher may review: students of their classes (an administrator: everyone's).</summary>
    public IQueryable<AMathExitAttempt> ReviewableBy(Guid userId, bool admin)
    {
        var q = _db.AMathExitAttempts.Where(a => a.Status != AMathAttemptStatus.Draft);
        if (admin) return q;
        return q.Where(a => _db.ClassStudents.Any(cs => cs.StudentId == a.StudentId
                     && (cs.Class.TeacherId == userId || cs.Class.CoTeachers.Any(ct => ct.TeacherId == userId))));
    }

    /// <summary>Marks the parts that waited for review (0 … the part's marks each); the result becomes visible.</summary>
    public async Task<(bool Ok, string? Error)> ReviewAsync(AMathExitAttempt attempt, ExitTest test, Dictionary<string, decimal> marks, Guid reviewerId)
    {
        if (attempt.TestVersion != test.Version) return (false, "This attempt answered another version of the test.");
        var results = JsonNode.Parse(attempt.Results)!.AsObject();
        foreach (var (partId, node) in results.ToList())
        {
            if ((string?)node!["status"] is not ("review" or "reviewed")) continue;
            if (!marks.TryGetValue(partId, out var m)) return (false, $"Give marks for part {test.Part(partId)?.Label ?? partId}.");
            var max = test.Part(partId)?.Marks ?? 0;
            if (m < 0 || m > max) return (false, $"Marks for part {test.Part(partId)?.Label ?? partId} must be between 0 and {max}.");
            results[partId] = new JsonObject { ["status"] = "reviewed", ["marks"] = m, ["max"] = max };
        }
        attempt.Results = results.ToJsonString();
        attempt.Score = results.Sum(r => Dec(r.Value!["marks"]));
        attempt.NeedsReview = false;
        attempt.Status = AMathAttemptStatus.Reviewed;
        attempt.ReviewedAt = attempt.UpdatedAt = DateTime.UtcNow;
        attempt.ReviewedById = reviewerId;
        await _db.SaveChangesAsync();
        return (true, null);
    }

    private static decimal Dec(JsonNode? n) => n is JsonValue v
        ? (v.TryGetValue<decimal>(out var d) ? d : v.TryGetValue<double>(out var x) ? (decimal)x : v.TryGetValue<int>(out var i) ? i : 0)
        : 0;

    // ── Normalising what the page sent ─────────────────────────────────────

    /// <summary>The answers rebuilt from the test's own parts and boxes; drawings checked object by object.</summary>
    public static JsonObject? Normalise(ExitTest test, JsonElement raw, out string? error)
    {
        error = null;
        if (raw.ValueKind != JsonValueKind.Object) { error = "The answers must be an object."; return null; }
        var clean = new JsonObject();
        foreach (var part in test.Parts)
        {
            if (!raw.TryGetProperty(part.Id, out var p) || p.ValueKind != JsonValueKind.Object) continue;
            var box = new JsonObject();
            foreach (var input in part.Inputs)
            {
                if (!p.TryGetProperty(input.Id, out var v)) continue;
                switch (input.Kind)
                {
                    case "choice":
                        if (v.TryGetInt32(out var pick) && pick >= 0 && pick < input.Options) box[input.Id] = pick;
                        break;
                    case "drawing":
                        var drawing = Drawing(v, out error);
                        if (drawing is null) return null;
                        box[input.Id] = drawing;
                        break;
                    default:
                        if (v.ValueKind == JsonValueKind.String)
                        {
                            var s = v.GetString()!;
                            box[input.Id] = s.Length > (input.Kind == "text" ? 4000 : 200) ? s[..(input.Kind == "text" ? 4000 : 200)] : s;
                        }
                        break;
                }
            }
            clean[part.Id] = box;
        }
        return clean;
    }

    private static JsonObject? Drawing(JsonElement v, out string? error)
    {
        error = null;
        if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("objects", out var objs) || objs.ValueKind != JsonValueKind.Array)
        { error = "A drawing must list its objects."; return null; }
        if (objs.GetArrayLength() > MaxObjects) { error = "The drawing has too many objects."; return null; }
        var list = new JsonArray();
        foreach (var o in objs.EnumerateArray())
        {
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("type", out var t) || !ObjectTypes.Contains(t.GetString() ?? "")) continue;
            var pts = new JsonArray();
            if (o.TryGetProperty("points", out var ps) && ps.ValueKind == JsonValueKind.Array)
            {
                foreach (var pt in ps.EnumerateArray().Take(MaxPathPoints))
                {
                    if (pt.ValueKind != JsonValueKind.Array || pt.GetArrayLength() != 2) continue;
                    var x = pt[0].TryGetDouble(out var xv) ? xv : double.NaN;
                    var y = pt[1].TryGetDouble(out var yv) ? yv : double.NaN;
                    if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e4 || Math.Abs(y) > 1e4) continue;
                    pts.Add(new JsonArray(Math.Round(x, 4), Math.Round(y, 4)));
                }
            }
            if (pts.Count == 0) continue;
            var clean = new JsonObject { ["type"] = t.GetString(), ["points"] = pts };
            if (o.TryGetProperty("r", out var r) && r.TryGetDouble(out var rv) && double.IsFinite(rv) && rv > 0 && rv < 1e4) clean["r"] = Math.Round(rv, 4);
            if (o.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String) { var s = tx.GetString()!; clean["text"] = s.Length > 40 ? s[..40] : s; }
            list.Add(clean);
        }
        return new JsonObject { ["objects"] = list };
    }
}
