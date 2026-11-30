using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmartSchoolAI.Services.AMath;

/// <summary>One slide of a chapter: a stable key (saved with progress), its position, and how it is shown.</summary>
/// <param name="Key">Stable key: "intro", "u1-lab", "exit-test" … — never the slide number.</param>
/// <param name="Hash">The address fragment of the original chapter: "s-8", or "case-garden" for an investigation.</param>
public sealed record AMathSlide(int Number, string Key, string Kind, int? Unit, string Label, string Hash, string Group);

/// <summary>What a saved answer may hold for one checked question: how many boxes and how many choices.</summary>
public sealed record AMathQuestionShape(int Inputs, int Options);

/// <summary>An investigation's controls ([lowest, highest, start]), the values it can pin, and how many choices its reasoning step has.</summary>
public sealed record AMathLabShape(Dictionary<string, int[]> Params, int[] Found, int Picks);

/// <summary>
/// An A* Math chapter as the app serves it: the lesson content (JSON from the client's published chapter, unchanged),
/// the slide order derived from it exactly as the original page derives it, and what counts as an activity.
/// </summary>
public sealed class AMathChapter
{
    public string Key { get; init; } = "";
    public string Slug { get; init; } = "";
    public string Course { get; init; } = "";
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Path => "/AMath/" + Slug;

    /// <summary>Where the chapter sits in the Cambridge syllabus, when that syllabus is in the library.</summary>
    public string SyllabusCode { get; init; } = "";
    public int SyllabusComponent { get; init; }
    public string SyllabusTopic { get; init; } = "";

    public string StudyJson { get; init; } = "{}";
    public string CasesJson { get; init; } = "[]";
    public string LabsJson { get; init; } = "{}";

    public IReadOnlyList<AMathSlide> Slides { get; init; } = Array.Empty<AMathSlide>();
    public IReadOnlyDictionary<string, AMathQuestionShape> Questions { get; init; } = new Dictionary<string, AMathQuestionShape>();
    public IReadOnlyDictionary<string, AMathLabShape> Labs { get; init; } = new Dictionary<string, AMathLabShape>();
    /// <summary>Worked-example step counts per unit (index = unit).</summary>
    public IReadOnlyList<int> WorkedSteps { get; init; } = Array.Empty<int>();
    public int FormCount { get; init; }

    /// <summary>Everything that can be completed: each checked question ("q:…") and each investigation ("lab:…").</summary>
    public IReadOnlyList<string> Activities { get; init; } = Array.Empty<string>();

    public AMathSlide? SlideByKey(string? key) => Slides.FirstOrDefault(s => s.Key == key);
}

/// <summary>The chapters of A* Math. The first release has one: Pure Mathematics 1 → Quadratics.</summary>
public sealed class AMathCatalog
{
    public const string QuadraticsKey = "pm1-quadratics";

    private readonly Dictionary<string, AMathChapter> _bySlug;

    public AMathCatalog(IWebHostEnvironment env) : this(Path.Combine(env.ContentRootPath, "Data", "AMath")) { }

    public AMathCatalog(string dataDirectory)
    {
        var quadratics = LoadQuadratics(dataDirectory);
        _bySlug = new(StringComparer.OrdinalIgnoreCase) { [quadratics.Slug] = quadratics };
    }

    public IEnumerable<AMathChapter> Chapters => _bySlug.Values;
    public AMathChapter? BySlug(string slug) => _bySlug.GetValueOrDefault(slug);
    public AMathChapter? ByKey(string key) => _bySlug.Values.FirstOrDefault(c => c.Key == key);
    public AMathChapter Quadratics => _bySlug["Quadratics"];

    // The five activities of each topic, in the original order and with the original labels.
    private static readonly (string Kind, string Label)[] UnitActivities =
        { ("theory", "Theory"), ("worked", "Worked example"), ("lab", "Investigation"), ("practice", "Practice"), ("error", "Error analysis") };

    private static AMathChapter LoadQuadratics(string dir)
    {
        var studyJson = File.ReadAllText(Path.Combine(dir, "quadratics-study.json"));
        var casesJson = File.ReadAllText(Path.Combine(dir, "quadratics-cases.json"));
        var labsJson = File.ReadAllText(Path.Combine(dir, "quadratics-labs.json"));
        var study = JsonNode.Parse(studyJson)!.AsObject();
        var cases = JsonNode.Parse(casesJson)!.AsArray();
        var labs = JsonNode.Parse(labsJson)!.AsObject();
        var units = study["units"]!.AsArray();

        // The slide order of the original page (Study.outline): three openers, five activities for each of the nine
        // topics, the formula sheet, the final investigation and the exit test.
        var slides = new List<AMathSlide>();
        void Add(string key, string kind, int? unit, string label, string group)
        {
            var n = slides.Count + 1;
            var hash = kind == "lab" ? "case-" + (string)cases[unit!.Value]!["id"]! : "s-" + n;
            slides.Add(new AMathSlide(n, key, kind, unit, label, hash, group));
        }
        Add("intro", "intro", null, "Quadratics · Chapter overview", "Overview");
        Add("vocab", "vocab", null, "Mathematical vocabulary", "Vocabulary");
        Add("warmup", "warmup", null, "Warm-up", "Warm-up");
        for (var i = 0; i < units.Count; i++)
        {
            var topic = (string)cases[i]!["topic"]!;
            foreach (var (kind, label) in UnitActivities)
                Add($"u{i + 1}-{kind}", kind, i, $"1.{i + 1} · {topic} / {label}", topic);
        }
        Add("reference", "reference", null, "Formula and method sheet", "Formula sheet");
        Add("final-lab", "lab", units.Count, "Final investigation · Fountain", "Final investigation");
        Add("exit-test", "quiz", null, "Chapter exit test", "Exit test");

        // The questions a student checks, with the shape a saved answer may have.
        var questions = new Dictionary<string, AMathQuestionShape>();
        AMathQuestionShape Shape(JsonNode q) => new(q["labels"]?.AsArray().Count ?? 0, q["options"]?.AsArray().Count ?? 0);
        var warmup = study["warmup"]!.AsArray();
        for (var i = 0; i < warmup.Count; i++) questions["warm-" + i] = Shape(warmup[i]!);
        for (var i = 0; i < units.Count; i++)
        {
            var u = units[i]!;
            var practice = u["practice"]!.AsArray();
            for (var j = 0; j < practice.Count; j++) questions[$"p-{i}-{j}"] = Shape(practice[j]!);
            questions["e-" + i] = Shape(u["error"]![2]!);
            questions["exam-" + i] = Shape(u["exit"]!);
        }

        var labShapes = new Dictionary<string, AMathLabShape>();
        var parameters = labs["params"]!.AsObject();
        var found = labs["found"]!.AsObject();
        foreach (var c in cases)
        {
            var id = (string)c!["id"]!;
            var p = parameters[id]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.AsArray().Select(v => (int)v!).ToArray());
            var picks = (c["multi"] ?? c["order"] ?? c["options"])?.AsArray().Count ?? 0;
            labShapes[id] = new AMathLabShape(p, found[id]?.AsArray().Select(v => (int)v!).ToArray() ?? Array.Empty<int>(), picks);
        }

        return new AMathChapter
        {
            Key = QuadraticsKey, Slug = "Quadratics", Course = "Pure Mathematics 1", Title = "Quadratics",
            Summary = "Nine topics from factorisation to line–curve intersections, each with theory, a worked example, an investigation, practice and error analysis, then a formula sheet, a final investigation and an exit test.",
            SyllabusCode = "9709", SyllabusComponent = 1, SyllabusTopic = "1.1",
            StudyJson = studyJson, CasesJson = casesJson, LabsJson = labsJson,
            Slides = slides, Questions = questions, Labs = labShapes,
            WorkedSteps = units.Select(u => u!["steps"]!.AsArray().Count).ToList(),
            FormCount = study["forms"]!.AsArray().Count,
            Activities = questions.Keys.Select(k => "q:" + k).Concat(labShapes.Keys.Select(k => "lab:" + k)).ToList()
        };
    }
}
