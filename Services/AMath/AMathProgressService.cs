using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services.AMath;

/// <summary>
/// Saves and restores a student's progress through an A* Math chapter.
///
/// The page sends its whole lesson state with the slide it is on. The server never stores what it receives as it is:
/// it rebuilds the state from the fields the chapter allows (known question and investigation ids, numbers within
/// their ranges, short strings), so the size and shape of a row are bounded whatever a request contains.
///
/// Saving is safe to repeat and to receive late:
///   * each page load numbers its saves; a save from the same page with a number not above the last one stored is a
///     repeat or a late arrival and changes nothing;
///   * what is complete stays complete — completed activities are only added, the first submitted answer of an exit
///     test question is kept, and an investigation once done stays done — so a save from an older tab cannot undo it;
///   * a question or investigation the sending page never touched keeps what another page saved for it.
/// </summary>
public class AMathProgressService
{
    public const int MaxStateBytes = 64 * 1024;
    public const int MaxNoteLength = 2000;

    private readonly AppDbContext _db;
    public AMathProgressService(AppDbContext db) => _db = db;

    public sealed record Snapshot(string? LastSlide, IReadOnlyList<string> Completed, string State);

    public sealed record SaveRequest(Guid SessionId, long Sequence, string? Slide, JsonElement State);

    public enum SaveStatus { Saved, Repeated, Invalid }
    public sealed record SaveResult(SaveStatus Status, long Sequence, int Completed, int Total, string? Error = null);

    public async Task<Snapshot> GetAsync(Guid studentId, AMathChapter chapter)
    {
        var row = await _db.AMathProgress.AsNoTracking().FirstOrDefaultAsync(p => p.StudentId == studentId && p.ChapterKey == chapter.Key);
        return row is null
            ? new Snapshot(null, Array.Empty<string>(), "{}")
            : new Snapshot(row.LastSlide, ReadKeys(row.Completed), row.State);
    }

    public async Task<SaveResult> SaveAsync(Guid studentId, AMathChapter chapter, SaveRequest request)
    {
        if (request.SessionId == Guid.Empty || request.Sequence < 1)
            return new(SaveStatus.Invalid, 0, 0, chapter.Activities.Count, "Missing save number.");
        if (request.Slide is not null && chapter.SlideByKey(request.Slide) is null)
            return new(SaveStatus.Invalid, 0, 0, chapter.Activities.Count, "Unknown slide.");
        if (request.State.ValueKind != JsonValueKind.Object)
            return new(SaveStatus.Invalid, 0, 0, chapter.Activities.Count, "The lesson state must be an object.");

        var incoming = Normalise(chapter, request.State);
        var row = await _db.AMathProgress.FirstOrDefaultAsync(p => p.StudentId == studentId && p.ChapterKey == chapter.Key);
        if (row is null)
        {
            row = new AMathProgress { StudentId = studentId, ChapterKey = chapter.Key };
            _db.AMathProgress.Add(row);
        }
        else if (row.SessionId == request.SessionId && request.Sequence <= row.Sequence)
        {
            // The same save again, or an older one from this page arriving late: nothing to change.
            return new(SaveStatus.Repeated, row.Sequence, ReadKeys(row.Completed).Count(chapter.Activities.Contains), chapter.Activities.Count);
        }

        var merged = Merge(chapter, ParseObject(row.State), incoming);
        var state = merged.ToJsonString();
        if (state.Length > MaxStateBytes)
            return new(SaveStatus.Invalid, row.Sequence, ReadKeys(row.Completed).Count(chapter.Activities.Contains), chapter.Activities.Count, "The lesson state is too large.");

        // What was completed stays recorded, also an activity of an earlier version of the chapter (the first Quadratics
        // exit test); only the chapter's current activities are counted.
        var completed = ReadKeys(row.Completed)
            .Union(CompletedIn(chapter, merged).Where(k => chapter.Activities.Contains(k) || (k.StartsWith("q:") && chapter.Questions.ContainsKey(k[2..]))))
            .ToList();
        completed.Sort(StringComparer.Ordinal);

        row.State = state;
        row.Completed = JsonSerializer.Serialize(completed);
        if (request.Slide is not null) row.LastSlide = request.Slide;
        row.SessionId = request.SessionId;
        row.Sequence = request.Sequence;
        row.UpdatedAt = DateTime.UtcNow;
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException) when (_db.Entry(row).State == EntityState.Added)
        {
            // Two first saves at once (two tabs): the other one created the row; apply this one on top of it.
            _db.Entry(row).State = EntityState.Detached;
            return await SaveAsync(studentId, chapter, request);
        }
        return new(SaveStatus.Saved, row.Sequence, completed.Count(chapter.Activities.Contains), chapter.Activities.Count);
    }

    /// <summary>How many of the chapter's activities the student has completed (for the chapter card).</summary>
    public async Task<(int Completed, int Total, string? LastSlide)> SummaryAsync(Guid studentId, AMathChapter chapter)
    {
        var row = await _db.AMathProgress.AsNoTracking().FirstOrDefaultAsync(p => p.StudentId == studentId && p.ChapterKey == chapter.Key);
        return (row is null ? 0 : ReadKeys(row.Completed).Count(chapter.Activities.Contains), chapter.Activities.Count, row?.LastSlide);
    }

    // ── What counts as done ───────────────────────────────────────────────────

    /// <summary>A question answered correctly; an investigation with both its experiment and its reasoning done.</summary>
    public static IEnumerable<string> CompletedIn(AMathChapter chapter, JsonObject state)
    {
        if (state["answers"] is JsonObject answers)
            foreach (var (id, value) in answers)
                if (value is JsonObject a && (string?)a["status"] == "ok") yield return "q:" + id;
        if (state["labs"] is JsonObject labs)
            foreach (var (id, value) in labs)
                if (value is JsonObject l && (bool?)l["experiment"] == true && (bool?)l["reason"] == true) yield return "lab:" + id;
    }

    // ── Normalising what the page sent ────────────────────────────────────────

    /// <summary>The lesson state rebuilt from the allowed fields only (see the class summary).</summary>
    public static JsonObject Normalise(AMathChapter chapter, JsonElement raw)
    {
        var result = new JsonObject();

        if (raw.TryGetProperty("answers", out var answers) && answers.ValueKind == JsonValueKind.Object)
        {
            var clean = new JsonObject();
            foreach (var p in answers.EnumerateObject())
                if (chapter.Questions.TryGetValue(p.Name, out var shape) && p.Value.ValueKind == JsonValueKind.Object)
                    clean[p.Name] = Answer(p.Value, shape);
            result["answers"] = clean;
        }

        if (raw.TryGetProperty("labs", out var labs) && labs.ValueKind == JsonValueKind.Object)
        {
            var clean = new JsonObject();
            foreach (var p in labs.EnumerateObject())
                if (chapter.Labs.TryGetValue(p.Name, out var shape) && p.Value.ValueKind == JsonValueKind.Object)
                    clean[p.Name] = Lab(p.Value, shape);
            result["labs"] = clean;
        }

        if (raw.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Object)
        {
            var clean = new JsonObject();
            foreach (var p in steps.EnumerateObject())
                if (int.TryParse(p.Name, out var unit) && unit >= 0 && unit < chapter.WorkedSteps.Count && p.Value.TryGetInt32(out var n))
                    clean[unit.ToString()] = Math.Clamp(n, 0, chapter.WorkedSteps[unit]);
            result["steps"] = clean;
        }

        if (raw.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Object)
        {
            var clean = new JsonObject();
            foreach (var p in notes.EnumerateObject())
                if (int.TryParse(p.Name, out var unit) && unit >= 0 && unit < chapter.WorkedSteps.Count && p.Value.ValueKind == JsonValueKind.String)
                    clean[unit.ToString()] = Cut(p.Value.GetString(), MaxNoteLength);
            result["notes"] = clean;
        }

        if (raw.TryGetProperty("form", out var form) && form.TryGetInt32(out var f) && f >= 0 && f < chapter.FormCount)
            result["form"] = f;

        return result;
    }

    private static JsonObject Answer(JsonElement v, AMathQuestionShape shape)
    {
        var inputs = new JsonArray();
        var given = v.TryGetProperty("inputs", out var i) && i.ValueKind == JsonValueKind.Array ? i.EnumerateArray().ToList() : new();
        for (var n = 0; n < shape.Inputs; n++)
            inputs.Add(n < given.Count && given[n].ValueKind == JsonValueKind.String ? Cut(given[n].GetString(), 32) : "");
        var pick = v.TryGetProperty("pick", out var p) && p.TryGetInt32(out var pi) && pi >= 0 && pi < shape.Options ? pi : -1;
        var status = Str(v, "status") is "ok" or "wrong" or "empty" ? Str(v, "status") : "";
        var first = v.TryGetProperty("first", out var fv) && fv.ValueKind is JsonValueKind.True or JsonValueKind.False ? (bool?)fv.GetBoolean() : null;
        return new JsonObject
        {
            ["inputs"] = inputs, ["pick"] = pick, ["status"] = status,
            ["first"] = first is null ? null : JsonValue.Create(first.Value), ["show"] = Bool(v, "show")
        };
    }

    private static JsonObject Lab(JsonElement v, AMathLabShape shape)
    {
        var model = new JsonObject();
        var rawModel = v.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
        foreach (var (name, range) in shape.Params)
        {
            var value = rawModel.ValueKind == JsonValueKind.Object && rawModel.TryGetProperty(name, out var x) && x.TryGetInt32(out var xi)
                        && xi >= range[0] && xi <= range[1] ? xi : range[2];
            model[name] = value;
        }
        var found = rawModel.ValueKind == JsonValueKind.Object && rawModel.TryGetProperty("found", out var fa) && fa.ValueKind == JsonValueKind.Array
            ? fa.EnumerateArray().Where(e => e.TryGetInt32(out _)).Select(e => e.GetInt32()).Where(shape.Found.Contains).Distinct().ToList()
            : new List<int>();
        model["found"] = new JsonArray(found.Select(f => (JsonNode)f).ToArray());
        model["fired"] = rawModel.ValueKind == JsonValueKind.Object && rawModel.TryGetProperty("fired", out var fired) && fired.ValueKind == JsonValueKind.True;

        var picks = v.TryGetProperty("picks", out var pk) && pk.ValueKind == JsonValueKind.Array
            ? pk.EnumerateArray().Where(e => e.TryGetInt32(out _)).Select(e => e.GetInt32()).Where(n => n >= 0 && n < shape.Picks).Distinct().ToList()
            : new List<int>();
        return new JsonObject
        {
            ["model"] = model, ["experiment"] = Bool(v, "experiment"), ["reason"] = Bool(v, "reason"),
            ["picks"] = new JsonArray(picks.Select(n => (JsonNode)n).ToArray()),
            ["answer"] = Cut(Str(v, "answer"), 24),
            ["status"] = Str(v, "status") is "right" or "wrong" or "empty" ? Str(v, "status") : "",
            ["notice"] = Cut(Str(v, "notice"), 300), ["noticeGood"] = Bool(v, "noticeGood"),
            ["hint"] = Bool(v, "hint"), ["method"] = Bool(v, "method")
        };
    }

    // ── Merging with what is stored ───────────────────────────────────────────

    public static JsonObject Merge(AMathChapter chapter, JsonObject stored, JsonObject incoming)
    {
        var result = (JsonObject)stored.DeepClone();

        if (incoming["answers"] is JsonObject answers)
        {
            var target = result["answers"] as JsonObject ?? new JsonObject();
            foreach (var (id, node) in answers)
            {
                var next = (JsonObject)node!.DeepClone();
                if (target[id] is JsonObject old)
                {
                    if (Untouched(next)) continue;                                   // this page never worked on it
                    if (old["first"] is JsonValue fv && fv.TryGetValue<bool>(out var first)) next["first"] = first;   // first attempt kept
                }
                target[id] = next;
            }
            result["answers"] = target;
        }

        if (incoming["labs"] is JsonObject labs)
        {
            var target = result["labs"] as JsonObject ?? new JsonObject();
            foreach (var (id, node) in labs)
            {
                var next = (JsonObject)node!.DeepClone();
                if (target[id] is JsonObject old)
                {
                    if (UntouchedLab(next, chapter.Labs[id])) continue;
                    next["experiment"] = (bool)next["experiment"]! || (bool?)old["experiment"] == true;
                    next["reason"] = (bool)next["reason"]! || (bool?)old["reason"] == true;
                }
                target[id] = next;
            }
            result["labs"] = target;
        }

        foreach (var part in new[] { "steps", "notes" })
            if (incoming[part] is JsonObject values)
            {
                var target = result[part] as JsonObject ?? new JsonObject();
                foreach (var (k, v) in values) target[k] = v!.DeepClone();
                result[part] = target;
            }
        if (incoming["form"] is { } form) result["form"] = form.DeepClone();
        return result;
    }

    private static bool Untouched(JsonObject a)
        => (int)a["pick"]! == -1 && (string)a["status"]! == "" && a["first"] is null && !(bool)a["show"]!
           && a["inputs"]!.AsArray().All(x => (string)x! == "");

    private static bool UntouchedLab(JsonObject l, AMathLabShape shape)
    {
        if ((bool)l["experiment"]! || (bool)l["reason"]! || (bool)l["hint"]! || (bool)l["method"]! || (bool)l["noticeGood"]!) return false;
        if (l["picks"]!.AsArray().Count > 0 || (string)l["answer"]! != "" || (string)l["status"]! != "" || (string)l["notice"]! != "") return false;
        var model = l["model"]!.AsObject();
        if (model["found"]!.AsArray().Count > 0 || (bool)model["fired"]!) return false;
        return shape.Params.All(p => (int)model[p.Key]! == p.Value[2]);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string? Str(JsonElement v, string name)
        => v.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
    private static bool Bool(JsonElement v, string name) => v.TryGetProperty(name, out var b) && b.ValueKind == JsonValueKind.True;
    private static string Cut(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;

    private static JsonObject ParseObject(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { return new JsonObject(); }
    }

    private static List<string> ReadKeys(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }
}
