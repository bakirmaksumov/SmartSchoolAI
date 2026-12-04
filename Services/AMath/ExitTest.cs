using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartSchoolAI.Services.AMath;

/// <summary>One answer box of a part: its kind decides how it is answered and how it is marked.</summary>
/// <param name="Kind">number · numbers · expression · choice (marked here) · text · drawing (marked by the teacher)</param>
public sealed record ExitInput(string Id, string Kind, int Options);

/// <summary>One part of an exit test question: what it is worth, its boxes, and its key (kept on the server).</summary>
public sealed record ExitPart(string QuestionId, string Id, string Label, decimal Marks, IReadOnlyList<ExitInput> Inputs, JsonObject Key)
{
    public bool Manual => Inputs.Any(i => i.Kind is "text" or "drawing");
}

/// <summary>
/// A chapter's exit test: equivalent questions to the chapter's End-of-chapter review exercise, each linked to the
/// exercise item and its answer in the book (see the coverage table). Loaded from Data/AMath/…-exit.json. The file has
/// the keys and solutions; <see cref="PublicJson"/> is what the page receives (no key, no solution).
/// </summary>
public sealed class ExitTest
{
    public string ChapterKey { get; init; } = "";
    public int Version { get; init; }
    public JsonObject Definition { get; init; } = new();
    public IReadOnlyList<ExitPart> Parts { get; init; } = Array.Empty<ExitPart>();
    public decimal MaxScore => Parts.Sum(p => p.Marks);
    public string PublicJson { get; init; } = "{}";

    public ExitPart? Part(string id) => Parts.FirstOrDefault(p => p.Id == id);

    public static ExitTest Load(string path, string chapterKey)
    {
        var def = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if ((string?)def["chapter"] != chapterKey) throw new InvalidDataException($"{path}: chapter is not {chapterKey}.");
        var parts = new List<ExitPart>();
        var ids = new HashSet<string>();
        foreach (var q in def["questions"]!.AsArray())
        {
            var qid = (string)q!["id"]!;
            foreach (var p in q["parts"]!.AsArray())
            {
                var pid = (string)p!["id"]!;
                if (!ids.Add(pid)) throw new InvalidDataException($"{path}: part id {pid} is used twice.");
                var inputs = p["inputs"]!.AsArray().Select(i => new ExitInput((string)i!["id"]!, (string)i["kind"]!, i["options"]?.AsArray().Count ?? 0)).ToList();
                var key = p["key"] as JsonObject ?? new JsonObject();
                foreach (var input in inputs.Where(i => i.Kind is not ("text" or "drawing")))
                    if (key[input.Id] is null) throw new InvalidDataException($"{path}: part {pid} has no key for {input.Id}.");
                parts.Add(new ExitPart(qid, pid, (string?)p["label"] ?? "", (decimal)(double)p["marks"]!, inputs, key));
            }
        }

        // What the page receives: everything but the keys, the solutions and the internal notes.
        var pub = (JsonObject)def.DeepClone();
        foreach (var q in pub["questions"]!.AsArray())
            foreach (var p in q!["parts"]!.AsArray())
            {
                var part = p!.AsObject();
                part.Remove("key"); part.Remove("solution"); part.Remove("criteria");
            }
        pub.Remove("notes");
        return new ExitTest
        {
            ChapterKey = chapterKey, Version = (int)def["version"]!, Definition = def, Parts = parts,
            PublicJson = pub.ToJsonString()
        };
    }

    // ── Marking ────────────────────────────────────────────────────────────

    public sealed record PartResult(string Status, decimal Marks, decimal Max);

    /// <summary>
    /// Marks the parts that can be marked from the answer: all boxes right → full marks, otherwise none (the book gives
    /// final answers only, not method marks). A part with a drawing or a written explanation waits for the teacher.
    /// </summary>
    public Dictionary<string, PartResult> Mark(JsonObject answers)
    {
        var results = new Dictionary<string, PartResult>();
        foreach (var part in Parts)
        {
            var given = answers[part.Id] as JsonObject ?? new JsonObject();
            var blank = part.Inputs.All(i => IsBlank(given[i.Id]));
            if (part.Manual)
            {
                results[part.Id] = new PartResult(blank ? "blank" : "review", 0, part.Marks);
                continue;
            }
            if (blank) { results[part.Id] = new PartResult("blank", 0, part.Marks); continue; }
            var right = part.Inputs.All(i => Correct(i, given[i.Id], part.Key[i.Id]!));
            results[part.Id] = new PartResult(right ? "correct" : "incorrect", right ? part.Marks : 0, part.Marks);
        }
        return results;
    }

    private static bool IsBlank(JsonNode? n) => n switch
    {
        null => true,
        JsonValue v when v.TryGetValue<string>(out var s) => string.IsNullOrWhiteSpace(s),
        JsonValue v when v.TryGetValue<int>(out var i) => i < 0,
        JsonArray a => a.Count == 0,
        JsonObject o => o["objects"] is not JsonArray arr || arr.Count == 0,
        _ => false
    };

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>How many bracketed groups stand at the top level of the answer: "(3x + 1)(2x + 3)(x − 4)" → 3.</summary>
    public static int BracketedFactors(string? text)
    {
        int depth = 0, groups = 0;
        foreach (var c in text ?? "")
        {
            if (c == '(') { if (depth == 0) groups++; depth++; }
            else if (c == ')') depth = Math.Max(0, depth - 1);
        }
        return groups;
    }

    public static bool Correct(ExitInput input, JsonNode? given, JsonNode key)
    {
        int? dp = (int?)key["dp"], sf = (int?)key["sf"];
        switch (input.Kind)
        {
            case "number":
            {
                var text = Text(given);
                if (MathAnswer.Number(text) is not { } g) return false;
                var accepted = key["values"] is JsonArray alts ? alts.Select(a => (string)a!).ToList() : new List<string> { (string)key["value"]! };
                // tol: a reading from a graph, accepted within ± tol of the key.
                var tol = (double?)key["tol"];
                return accepted.Any(a => MathAnswer.Number(a) is { } k
                    && (tol is { } t ? Math.Abs(g - k) <= t + 1e-9 : MathAnswer.SameNumber(g, k, dp, sf)));
            }
            case "numbers":
            {
                var g = MathAnswer.Numbers(Text(given));
                var k = key["values"]!.AsArray().Select(a => MathAnswer.Number((string)a!)!.Value).ToList();
                return g is not null && MathAnswer.SameSet(g, k, dp, sf);
            }
            case "expression":
            {
                var text = Text(given);
                var accepted = key["values"] is JsonArray alts ? alts.Select(a => (string)a!).ToList() : new List<string> { (string)key["value"]! };
                var plusC = (bool?)key["plusC"] ?? false;
                // factors: "factorise completely" — the answer must be a product of at least this many bracketed
                // factors, so typing the polynomial back unfactorised is not accepted.
                if ((int?)key["factors"] is { } n && BracketedFactors(text) < n) return false;
                return accepted.Any(a => MathAnswer.SameExpression(text, a, plusC));
            }
            case "choice":
                return given is JsonValue v && v.TryGetValue<int>(out var pick) && pick == (int)key["value"]!;
            default:
                return false;
        }
    }
}
