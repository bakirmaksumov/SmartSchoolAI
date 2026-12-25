using System.Text.Json.Nodes;

namespace SmartSchoolAI.Services.AMath;

/// <summary>One slide of a chapter: a stable key (saved with progress), its position, and how it is shown.</summary>
/// <param name="Key">Stable key: "intro", "u1-lab", "s2-3-theory", "exit-test" … — never the slide number.</param>
/// <param name="Hash">The address fragment: "s-8", or "case-garden" for a Quadratics investigation.</param>
public sealed record AMathSlide(int Number, string Key, string Kind, int? Unit, string Label, string Hash, string Group);

/// <summary>What a saved answer may hold for one checked question: how many boxes and how many choices.</summary>
public sealed record AMathQuestionShape(int Inputs, int Options);

/// <summary>An investigation's controls ([lowest, highest, start]), the values it can pin, and how many choices its reasoning step has.</summary>
public sealed record AMathLabShape(Dictionary<string, int[]> Params, int[] Found, int Picks);

/// <summary>Where a printed item is: the page in the book and the page of the PDF.</summary>
public sealed record AMathPage(int Printed, int Pdf);

/// <summary>
/// One exercise of the coursebook ("3A"), every question and part as printed, for practice: the student checks each
/// part and may open the book's answer. Same file format and marking as the exit test (Data/AMath/{book}/exercises).
/// </summary>
/// <param name="Section">The chapter section it follows ("3.1 Length of a line segment and midpoint"), when known.</param>
public sealed record AMathExercise(string Id, string Section, string Path, ExitTest Test)
{
    public int QuestionCount => Test.Definition["questions"]!.AsArray().Count;
}

public sealed class AMathBook
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Edition { get; init; } = "";
    public string File { get; init; } = "";
    public string Group { get; init; } = "";
    public AMathPage Answers { get; init; } = new(0, 0);
    public List<AMathChapter> Chapters { get; } = new();
}

/// <summary>
/// A chapter of Cambridge Mathematics 9709 (A* Math). Every chapter of the four books is listed (course.json); a chapter
/// with lesson content is <see cref="Available"/>: Quadratics runs on its original engine ("quadratics"), every other
/// chapter on the shared lesson engine ("lesson") from its content file — no page or logic is copied per chapter.
/// </summary>
public sealed class AMathChapter
{
    public string Key { get; init; } = "";
    public string Slug { get; init; } = "";
    public string BookKey { get; init; } = "";
    public string Course { get; init; } = "";
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Engine { get; init; } = "";
    public string? Papers { get; init; }
    public bool Available => Engine is "quadratics" or "lesson";
    public string Path { get; init; } = "";
    public IReadOnlyList<string> Sections { get; init; } = Array.Empty<string>();
    public AMathPage? EndOfChapter { get; init; }

    /// <summary>Topics of the Cambridge 9709 syllabus ("1.2", "3.4") — separate from the book's chapter number.</summary>
    public IReadOnlyList<string> SyllabusTopics { get; init; } = Array.Empty<string>();
    public string SyllabusCode => "9709";
    public int SyllabusComponent => SyllabusTopics.Count > 0 && int.TryParse(SyllabusTopics[0].Split('.')[0], out var c) ? c : 0;
    public string SyllabusTopic => SyllabusTopics.FirstOrDefault() ?? "";

    // Quadratics (engine "quadratics"): the client's original chapter data.
    public string StudyJson { get; init; } = "{}";
    public string CasesJson { get; init; } = "[]";
    public string LabsJson { get; init; } = "{}";
    // The shared engine (engine "lesson"): the chapter's lesson content as the page receives it.
    public string LessonJson { get; init; } = "{}";

    public ExitTest? Exit { get; init; }

    /// <summary>The coursebook's exercises of this chapter (3A, 3B, …), in the book's order. Shown even while the
    /// chapter's lesson is in preparation.</summary>
    public IReadOnlyList<AMathExercise> Exercises { get; set; } = Array.Empty<AMathExercise>();
    public AMathExercise? Exercise(string id) => Exercises.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<AMathSlide> Slides { get; init; } = Array.Empty<AMathSlide>();
    public IReadOnlyDictionary<string, AMathQuestionShape> Questions { get; init; } = new Dictionary<string, AMathQuestionShape>();
    public IReadOnlyDictionary<string, AMathLabShape> Labs { get; init; } = new Dictionary<string, AMathLabShape>();
    /// <summary>Worked-example step counts per unit or section (index = unit).</summary>
    public IReadOnlyList<int> WorkedSteps { get; init; } = Array.Empty<int>();
    public int FormCount { get; init; }

    /// <summary>Everything that can be completed: checked questions ("q:…"), investigations ("lab:…") and the exit test ("exit").</summary>
    public IReadOnlyList<string> Activities { get; init; } = Array.Empty<string>();

    public AMathSlide? SlideByKey(string? key) => Slides.FirstOrDefault(s => s.Key == key);
}

/// <summary>The course: books, their chapters, and the lesson content and exit tests of the chapters that have them.</summary>
public sealed class AMathCatalog
{
    public const string QuadraticsKey = "pm1-quadratics";

    public string Title { get; }
    public IReadOnlyList<(string Key, string Title, IReadOnlyList<AMathBook> Books)> Groups { get; }
    public IReadOnlyList<AMathBook> Books { get; }
    public JsonObject AnswersIndex { get; }

    public AMathCatalog(IWebHostEnvironment env) : this(System.IO.Path.Combine(env.ContentRootPath, "Data", "AMath")) { }

    public AMathCatalog(string dataDirectory)
    {
        var course = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(dataDirectory, "course.json")))!.AsObject();
        var answersPath = System.IO.Path.Combine(dataDirectory, "answers-index.json");
        AnswersIndex = File.Exists(answersPath) ? JsonNode.Parse(File.ReadAllText(answersPath))!.AsObject() : new JsonObject();
        Title = (string)course["title"]!;
        var groupOf = new Dictionary<string, string>();
        foreach (var g in course["groups"]!.AsArray())
            foreach (var b in g!["books"]!.AsArray()) groupOf[(string)b!] = (string)g["key"]!;

        var books = new List<AMathBook>();
        foreach (var b in course["books"]!.AsArray())
        {
            var book = new AMathBook
            {
                Key = (string)b!["key"]!, Title = (string)b["title"]!, Edition = (string)b["edition"]!, File = (string)b["file"]!,
                Group = groupOf.GetValueOrDefault((string)b["key"]!, ""), Answers = Page(b["answers"])!
            };
            foreach (var c in b["chapters"]!.AsArray())
                book.Chapters.Add(LoadChapter(dataDirectory, book, c!.AsObject()));
            books.Add(book);
        }
        Books = books;
        Groups = course["groups"]!.AsArray().Select(g => ((string)g!["key"]!, (string)g["title"]!,
            (IReadOnlyList<AMathBook>)g["books"]!.AsArray().Select(k => books.First(b => b.Key == (string)k!)).ToList())).ToList();
    }

    public IEnumerable<AMathChapter> Chapters => Books.SelectMany(b => b.Chapters);
    public IEnumerable<AMathChapter> AvailableChapters => Chapters.Where(c => c.Available);
    public AMathChapter? ByKey(string key) => Chapters.FirstOrDefault(c => c.Key == key);
    /// <summary>"Quadratics" (the original address) or a chapter's slug within its book.</summary>
    public AMathChapter? BySlug(string slug) => Chapters.FirstOrDefault(c => c.Engine == "quadratics" && string.Equals(c.Slug, slug, StringComparison.OrdinalIgnoreCase));
    public AMathChapter? ByBookAndSlug(string book, string slug)
        => Chapters.FirstOrDefault(c => string.Equals(c.BookKey, book, StringComparison.OrdinalIgnoreCase) && string.Equals(c.Slug, slug, StringComparison.OrdinalIgnoreCase));
    public AMathChapter Quadratics => ByKey(QuadraticsKey)!;
    public AMathBook Book(string key) => Books.First(b => b.Key == key);

    private static AMathPage? Page(JsonNode? n) => n is null ? null : new AMathPage((int)n["printed"]!, (int)n["pdf"]!);

    private static AMathChapter LoadChapter(string dir, AMathBook book, JsonObject c)
    {
        var key = (string)c["key"]!;
        var engine = (string?)c["engine"] ?? (c["content"] is null ? "planned" : "lesson");
        var exitPath = (string?)c["exit"];
        var exit = exitPath is null ? null : ExitTest.Load(System.IO.Path.Combine(dir, exitPath), key);
        var common = new
        {
            Key = key, Slug = (string)c["slug"]!, Number = (int)c["number"]!, Title = (string)c["title"]!,
            Path = (string?)c["path"] ?? $"/AMath/{book.Key}/{(string)c["slug"]!}",
            Sections = c["sections"]!.AsArray().Select(s => (string)s!).ToList(),
            Syllabus = c["syllabus"]!.AsArray().Select(s => (string)s!).ToList(),
            Eoc = Page(c["eoc"]), Papers = (string?)c["papers"]
        };
        AMathChapter Plain(string summary) => new()
        {
            Key = common.Key, Slug = common.Slug, BookKey = book.Key, Course = book.Title, Number = common.Number, Title = common.Title,
            Engine = engine, Path = common.Path, Sections = common.Sections, SyllabusTopics = common.Syllabus, EndOfChapter = common.Eoc,
            Papers = common.Papers, Exit = exit, Summary = summary
        };
        var chapter = engine switch
        {
            "quadratics" => LoadQuadratics(dir, book, common.Key, common.Slug, common.Number, common.Path, common.Sections, common.Syllabus, common.Eoc, exit),
            "lesson" => LoadLesson(dir, book, (string)c["content"]!, common.Key, common.Slug, common.Number, common.Title, common.Path, common.Sections, common.Syllabus, common.Eoc, common.Papers, exit),
            _ => Plain("")
        };
        chapter.Exercises = LoadExercises(dir, book, c, chapter);
        return chapter;
    }

    /// <summary>The chapter's exercises listed in course.json ("exercises": ["3A", …]), from {book}/exercises/{id}.json.</summary>
    private static List<AMathExercise> LoadExercises(string dir, AMathBook book, JsonObject c, AMathChapter chapter)
    {
        var list = new List<AMathExercise>();
        foreach (var id in c["exercises"]?.AsArray().Select(e => (string)e!) ?? Enumerable.Empty<string>())
        {
            var test = ExitTest.Load(System.IO.Path.Combine(dir, book.Key, "exercises", id + ".json"), chapter.Key);
            if (!string.Equals((string?)test.Definition["exercise"], id, StringComparison.Ordinal))
                throw new InvalidDataException($"{book.Key}/exercises/{id}.json: exercise is not {id}.");
            var sectionId = (string?)test.Definition["section"];
            var section = sectionId is null ? "" : chapter.Sections.FirstOrDefault(s => s.StartsWith(sectionId + " ")) ?? sectionId;
            list.Add(new AMathExercise(id, section, $"/AMath/{book.Key}/{chapter.Slug}/Exercise/{id}", test));
        }
        return list;
    }

    // ── Quadratics: the client's chapter, slide for slide ──────────────────

    private static readonly (string Kind, string Label)[] UnitActivities =
        { ("theory", "Theory"), ("worked", "Worked example"), ("lab", "Investigation"), ("practice", "Practice"), ("error", "Error analysis") };

    private static AMathChapter LoadQuadratics(string dir, AMathBook book, string key, string slug, int number, string path,
        List<string> sections, List<string> syllabus, AMathPage? eoc, ExitTest? exit)
    {
        var studyJson = File.ReadAllText(System.IO.Path.Combine(dir, "quadratics-study.json"));
        var casesJson = File.ReadAllText(System.IO.Path.Combine(dir, "quadratics-cases.json"));
        var labsJson = File.ReadAllText(System.IO.Path.Combine(dir, "quadratics-labs.json"));
        var study = JsonNode.Parse(studyJson)!.AsObject();
        var cases = JsonNode.Parse(casesJson)!.AsArray();
        var labs = JsonNode.Parse(labsJson)!.AsObject();
        var units = study["units"]!.AsArray();

        // The slide order of the original page (Study.outline): three openers, five activities for each of the nine
        // topics, the formula sheet, the final investigation and the exit test.
        var slides = new List<AMathSlide>();
        void Add(string k, string kind, int? unit, string label, string group)
        {
            var n = slides.Count + 1;
            var hash = kind == "lab" ? "case-" + (string)cases[unit!.Value]!["id"]! : "s-" + n;
            slides.Add(new AMathSlide(n, k, kind, unit, label, hash, group));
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

        // The questions a student checks, with the shape a saved answer may have. The first exit test (exam-0 … exam-8)
        // stays readable so earlier attempts keep their answers; the current exit test is the server's ("exit").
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

        var activities = questions.Keys.Where(k => !k.StartsWith("exam-")).Select(k => "q:" + k)
            .Concat(labShapes.Keys.Select(k => "lab:" + k)).ToList();
        if (exit is not null) activities.Add("exit");
        return new AMathChapter
        {
            Key = key, Slug = slug, BookKey = book.Key, Course = book.Title, Number = number, Title = "Quadratics", Engine = "quadratics", Path = path,
            Sections = sections, SyllabusTopics = syllabus, EndOfChapter = eoc, Exit = exit,
            Summary = "Nine topics from factorisation to line–curve intersections, each with theory, a worked example, an investigation, practice and error analysis, then a formula sheet, a final investigation and an exit test.",
            StudyJson = studyJson, CasesJson = casesJson, LabsJson = labsJson,
            Slides = slides, Questions = questions, Labs = labShapes,
            WorkedSteps = units.Select(u => u!["steps"]!.AsArray().Count).ToList(),
            FormCount = study["forms"]!.AsArray().Count, Activities = activities
        };
    }

    // ── Every other chapter: the shared lesson engine ──────────────────────

    /// <summary>
    /// The coursebook's worked examples of a lesson chapter ({book}/examples/{file}, as printed in the book), each put
    /// into its section as "bookExamples", with the book's title as "bookExamplesSource". False when the chapter has none.
    /// </summary>
    private static bool AddBookExamples(string dir, AMathBook book, string file, string key, JsonObject lesson)
    {
        var path = System.IO.Path.Combine(dir, book.Key, "examples", System.IO.Path.GetFileName(file));
        if (!File.Exists(path)) return false;
        var doc = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        if ((string?)doc["chapter"] != key) throw new InvalidDataException($"{book.Key}/examples/{System.IO.Path.GetFileName(file)}: chapter is not {key}.");
        var sections = lesson["sections"]!.AsArray().ToDictionary(s => (string)s!["id"]!, s => s!.AsObject());
        foreach (var e in doc["examples"]!.AsArray())
        {
            var section = (string)e!["section"]!;
            if (!sections.TryGetValue(section, out var s))
                throw new InvalidDataException($"{book.Key}/examples: worked example {(string?)e["id"]} is in section {section}, which {key} does not have.");
            if (s["bookExamples"] is not JsonArray list) s["bookExamples"] = list = new JsonArray();
            list.Add(e.DeepClone());
        }
        lesson["bookExamplesSource"] = doc["source"]?["bookTitle"]?.DeepClone();
        return true;
    }

    /// <summary>
    /// Slides of a lesson chapter, from its content: Overview, Vocabulary, Warm-up; for each section its theory, worked
    /// example, practice and (when it has one) a common mistake; the formula sheet; the exit test.
    /// </summary>
    private static AMathChapter LoadLesson(string dir, AMathBook book, string file, string key, string slug, int number, string title, string path,
        List<string> sections, List<string> syllabus, AMathPage? eoc, string? papers, ExitTest? exit)
    {
        var json = File.ReadAllText(System.IO.Path.Combine(dir, file));
        var lesson = JsonNode.Parse(json)!.AsObject();
        if ((string?)lesson["key"] != key) throw new InvalidDataException($"{file}: key is not {key}.");
        if (AddBookExamples(dir, book, file, key, lesson)) json = lesson.ToJsonString();
        var slides = new List<AMathSlide>();
        void Add(string k, string kind, int? unit, string label, string group) => slides.Add(new AMathSlide(slides.Count + 1, k, kind, unit, label, "s-" + (slides.Count + 1), group));
        Add("intro", "intro", null, $"{title} · Chapter overview", "Overview");
        Add("vocab", "vocab", null, "Mathematical vocabulary", "Vocabulary");
        Add("warmup", "warmup", null, "Warm-up", "Warm-up");

        var questions = new Dictionary<string, AMathQuestionShape>();
        AMathQuestionShape Shape(JsonNode q) => new(q["inputs"]?.AsArray().Count ?? 1, q["inputs"]?.AsArray().Max(i => i!["options"]?.AsArray().Count ?? 0) ?? 0);
        var warm = lesson["warmup"]!.AsArray();
        for (var i = 0; i < warm.Count; i++) questions["w-" + i] = Shape(warm[i]!);

        var secs = lesson["sections"]!.AsArray();
        var steps = new List<int>();
        for (var i = 0; i < secs.Count; i++)
        {
            var s = secs[i]!;
            var id = ((string)s["id"]!).Replace('.', '-');
            var name = (string)s["title"]!;
            var label = $"{(string)s["id"]!} · {name}";
            Add($"s{id}-theory", "theory", i, label + " / Theory", name);
            if (s["worked"] is not null) Add($"s{id}-worked", "worked", i, label + " / Worked example", name);
            if (s["bookExamples"] is JsonArray { Count: > 0 }) Add($"s{id}-book", "book", i, label + " / Worked examples from the coursebook", name);
            var practice = s["practice"]?.AsArray() ?? new JsonArray();
            if (practice.Count > 0) Add($"s{id}-practice", "practice", i, label + " / Practice", name);
            for (var j = 0; j < practice.Count; j++) questions[$"p-{i}-{j}"] = Shape(practice[j]!);
            if (s["mistake"] is JsonObject m)
            {
                Add($"s{id}-error", "error", i, label + " / Common mistake", name);
                if (m["question"] is { } eq) questions["e-" + i] = Shape(eq);
            }
            steps.Add(s["worked"]?["steps"]?.AsArray().Count ?? 0);
        }
        if (lesson["formulas"] is JsonArray f && f.Count > 0) Add("formulas", "reference", null, "Formula sheet", "Formula sheet");
        if (exit is not null) Add("exit-test", "quiz", null, "Chapter exit test", "Exit test");

        var activities = questions.Keys.Select(k => "q:" + k).ToList();
        if (exit is not null) activities.Add("exit");
        return new AMathChapter
        {
            Key = key, Slug = slug, BookKey = book.Key, Course = book.Title, Number = number, Title = title, Engine = "lesson", Path = path,
            Sections = sections, SyllabusTopics = syllabus, EndOfChapter = eoc, Papers = papers, Exit = exit,
            Summary = (string?)lesson["summary"] ?? "", LessonJson = json, Slides = slides, Questions = questions,
            WorkedSteps = steps, FormCount = 0, Activities = activities
        };
    }
}
