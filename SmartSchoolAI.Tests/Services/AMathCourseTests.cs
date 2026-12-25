using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services.AMath;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>
/// Cambridge Mathematics 9709: the four books and their chapters as printed, the answer checking used by exit tests,
/// exit test keys kept on the server, drafts, handing in, the teacher's review, and the coverage table.
/// </summary>
public class AMathCourseTests : IDisposable
{
    private readonly FileDb _db = new();
    public void Dispose() => _db.Dispose();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
        return dir!.FullName;
    }
    private static readonly AMathCatalog Catalog = new(Path.Combine(Root(), "Data", "AMath"));
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    // ── The coursebook's worked examples ───────────────────────────────────

    [Fact]
    public void BookExamples_AreInTheirSections_AfterTheSectionsOwnWorkedExample()
    {
        var variation = Catalog.ByKey("ps1-variation")!;
        var lesson = JsonNode.Parse(variation.LessonJson)!;
        var ids = lesson["sections"]!.AsArray().Select(s => (s!["id"]!.GetValue<string>(),
            (s["bookExamples"] as JsonArray)?.Select(e => e!["id"]!.GetValue<string>()).ToArray() ?? Array.Empty<string>())).ToList();
        Assert.Equal(new[] { "3.1" }, ids[0].Item2);
        Assert.Equal(new[] { "3.2", "3.3", "3.4", "3.5" }, ids[1].Item2);
        Assert.Equal(Enumerable.Range(6, 10).Select(n => $"3.{n}"), ids[2].Item2);
        var keys = variation.Slides.Select(s => s.Key).ToList();
        foreach (var (id, _) in ids)
        {
            var sid = id.Replace('.', '-');
            Assert.Equal(keys.IndexOf($"s{sid}-worked") + 1, keys.IndexOf($"s{sid}-book"));
        }
        Assert.Equal("Probability & Statistics 1 Coursebook (Cambridge University Press, 2018)", lesson["bookExamplesSource"]!.GetValue<string>());
        // A chapter whose book examples are not transcribed yet has no such slide.
        Assert.DoesNotContain(Catalog.ByKey("ps1-probability")!.Slides, s => s.Kind == "book");
    }

    [Fact]
    public void BookExamples_EveryFile_IsWellFormed_AndItsFiguresExist()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Root(), "Data", "AMath"), "*.json", SearchOption.AllDirectories)
                     .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "examples"))
        {
            var doc = JsonNode.Parse(File.ReadAllText(file))!;
            var chapter = Catalog.ByKey(doc["chapter"]!.GetValue<string>());
            Assert.True(chapter is not null, file);
            Assert.Equal("book", doc["source"]!["reproduction"]!.GetValue<string>());
            var numbers = new List<int>();
            foreach (var e in doc["examples"]!.AsArray())
            {
                var id = e!["id"]!.GetValue<string>();
                Assert.StartsWith(chapter!.Number + ".", id);
                numbers.Add(int.Parse(id.Split('.')[1]));
                Assert.StartsWith(chapter.Number + ".", e["section"]!.GetValue<string>());
                var printed = e["source"]!["printed"]![0]!.GetValue<int>();
                Assert.Equal(printed + 12, e["source"]!["pdf"]![0]!.GetValue<int>());
                Assert.NotEmpty(e["problem"]!.AsArray());
                Assert.NotEmpty(e["answer"]!.AsArray());
                foreach (var b in e["problem"]!.AsArray().Concat(e["answer"]!.AsArray()))
                {
                    var kinds = new[] { "text", "rows", "image" }.Count(k => b![k] is not null);
                    Assert.True(kinds == 1, $"{file} {id}: a block is one of text, rows or image");
                    if (b!["text"] is { } t) Assert.True(t.GetValue<string>().Count(c => c == '$') % 2 == 0 || t.GetValue<string>().Contains("\\$"), $"{file} {id}: unbalanced $ in {t}");
                    if (b["image"] is { } img)
                    {
                        Assert.True(File.Exists(Path.Combine(Root(), "wwwroot", img.GetValue<string>().TrimStart('/').Replace('/', Path.DirectorySeparatorChar))), $"{file} {id}: {img}");
                        Assert.False(string.IsNullOrWhiteSpace(b["alt"]?.GetValue<string>()), $"{file} {id}: a figure has a description");
                    }
                }
            }
            Assert.Equal(Enumerable.Range(1, numbers.Count), numbers);                 // every example of the chapter, in order
        }
    }

    // ── The books ──────────────────────────────────────────────────────────

    [Fact]
    public void Books_HaveTheirChapters_InTheOrderOfTheirContents()
    {
        Assert.Equal(new[] { "pm1", "pm23", "ps1", "ps2" }, Catalog.Books.Select(b => b.Key));
        Assert.Equal(new[] { "Quadratics", "Functions", "Coordinate geometry", "Circular measure", "Trigonometry", "Series", "Differentiation", "Further differentiation", "Integration" },
                     Catalog.Book("pm1").Chapters.Select(c => c.Title));
        Assert.Equal(new[] { 31, 67, 92, 112, 153, 183, 209, 235, 276 }, Catalog.Book("pm1").Chapters.Select(c => c.EndOfChapter!.Printed));
        Assert.All(Catalog.Chapters, c => Assert.Equal(c.EndOfChapter!.Printed + 12, c.EndOfChapter.Pdf));
        Assert.Equal(11, Catalog.Book("pm23").Chapters.Count);
        Assert.Equal(new[] { "3.1" }, Catalog.Book("pm23").Chapters[6].SyllabusTopics);           // Further algebra: Paper 3
        Assert.Equal(new[] { "2.1", "3.1" }, Catalog.Book("pm23").Chapters[0].SyllabusTopics);    // Algebra: Papers 2 and 3
        Assert.Equal(8, Catalog.Book("ps1").Chapters.Count);
        Assert.Equal(6, Catalog.Book("ps2").Chapters.Count);
        Assert.Equal(Catalog.Chapters.Count(), Catalog.Chapters.Select(c => c.Key).Distinct().Count());
        Assert.Equal(Catalog.Chapters.Count(), Catalog.Chapters.Select(c => c.Path).Distinct().Count());
        Assert.Equal(new[] { "Pure Mathematics", "Probability & Statistics" }, Catalog.Groups.Select(g => g.Title));
    }

    [Fact]
    public void Quadratics_KeepsItsAddress_SlidesAndKey()
    {
        var q = Catalog.Quadratics;
        Assert.Equal("pm1-quadratics", q.Key);
        Assert.Equal("/AMath/Quadratics", q.Path);
        Assert.Equal(51, q.Slides.Count);
        Assert.Equal(("exit-test", "s-51"), (q.Slides[50].Key, q.Slides[50].Hash));
        Assert.Equal(3, q.Exit!.Version);                                                        // the book's review exercise
    }

    [Fact]
    public void Functions_IsALessonChapter_WithItsSlidesAndExitTest()
    {
        var f = Catalog.ByBookAndSlug("pm1", "Functions")!;
        Assert.Equal("lesson", f.Engine);
        Assert.Equal("/AMath/pm1/Functions", f.Path);
        Assert.Equal(new[] { "intro", "vocab", "warmup", "s2-1-theory" }, f.Slides.Take(4).Select(s => s.Key));
        Assert.Equal("exit-test", f.Slides[^1].Key);
        Assert.Equal(f.Slides.Count, f.Slides.Select(s => s.Hash).Distinct().Count());
        Assert.Equal(8, f.Slides.Where(s => s.Kind == "theory").Count());                       // 2.1 … 2.8
        Assert.Contains("exit", f.Activities);
    }

    // ── Checking answers ───────────────────────────────────────────────────

    [Theory]
    [InlineData("3/2", "1.5", true)]
    [InlineData("−1/2", "-0.5", true)]
    [InlineData("3√2", "sqrt(18)", true)]
    [InlineData("x = 7/2", "3.5", true)]
    [InlineData("2π", "6.283185307179586", true)]
    [InlineData("1.41", "sqrt(2)", false)]
    public void Numbers_AreComparedExactly(string given, string key, bool same)
        => Assert.Equal(same, MathAnswer.SameNumber(MathAnswer.Number(given)!.Value, MathAnswer.Number(key)!.Value));

    [Fact]
    public void Numbers_RoundedAsTheQuestionAsks()
    {
        Assert.True(MathAnswer.SameNumber(4.24, 3 * Math.Sqrt(2), sf: 3));
        Assert.False(MathAnswer.SameNumber(4.2, 3 * Math.Sqrt(2), sf: 3));
        Assert.True(MathAnswer.SameNumber(2.24, Math.Sqrt(5), dp: 2));
    }

    [Fact]
    public void Sets_AnyOrder_SameCount()
    {
        Assert.True(MathAnswer.SameSet(MathAnswer.Numbers("x = -1 or x = 3/2, 1, −1.5")!, new[] { 1.5, -1.5, 1, -1 }));
        Assert.False(MathAnswer.SameSet(MathAnswer.Numbers("1.5, -1.5")!, new[] { 1.5, -1.5, 1, -1 }));
        Assert.Null(MathAnswer.Numbers("2, x"));
    }

    [Theory]
    [InlineData("9 - 4(x - 3)^2", "-4x^2+24x-27", true)]
    [InlineData("3x² + 6x", "3x^2+6x", true)]
    [InlineData("√(x+5)", "sqrt(x+5)", true)]
    [InlineData("(x+5)^(1/2)", "sqrt(x+5)", true)]
    [InlineData("x+5", "sqrt(x+5)", false)]
    [InlineData("-sqrt(x+2)", "sqrt(x+2)", false)]
    [InlineData("4 + √(4 − x)", "4+sqrt(4-x)", true)]
    [InlineData("3 + sqrt(x + 9 - k)", "3+sqrt(x+9-k)", true)]
    [InlineData("3 + sqrt(x + 9 + k)", "3+sqrt(x+9-k)", false)]
    [InlineData("y = (8 - x)/5", "(8-x)/5", true)]
    [InlineData("2x + y", "2x", false)]
    [InlineData("r*theta + 2pi r + 2r", "rθ+2πr+2r", true)]
    [InlineData("3/2 r^2 θ + π r^2", "3r^2θ/2+πr^2", true)]
    public void Expressions_AreTheSameFunction(string given, string key, bool same) => Assert.Equal(same, MathAnswer.SameExpression(given, key));

    [Fact]
    public void Logarithms_InEveryUsualSpelling()
    {
        Assert.Equal(2, MathAnswer.Number("lg 100")!.Value, 9);
        Assert.Equal(2, MathAnswer.Number("log(100)")!.Value, 9);
        Assert.Equal(Math.Log(7) / Math.Log(2), MathAnswer.Number("ln7/ln2")!.Value, 9);
        Assert.Equal(Math.Log(7) / Math.Log(2), MathAnswer.Number("lg(7)/lg(2)")!.Value, 9);
        Assert.Equal(Math.Exp(1.5), MathAnswer.Number("e^1.5")!.Value, 9);
    }

    [Theory]
    [InlineData("sec(x)^2", "1/cos(x)^2", true)]
    [InlineData("-cot(x)/2", "-cos(x)/(2sin(x))", true)]
    [InlineData("cosec(x)", "1/sin(x)", true)]
    [InlineData("csc(2x)", "1/sin(2x)", true)]
    [InlineData("cos(x)", "1/sin(x)", false)]
    public void ReciprocalTrigonometry_IsUnderstood(string given, string key, bool same) => Assert.Equal(same, MathAnswer.SameExpression(given, key));

    [Theory]
    [InlineData("8tan(alpha) - 2alpha", "8tan(α)-2α", true)]
    [InlineData("8 tan α − 2α", "8tan(α)-2α", true)]
    [InlineData("8tan(a) - 2a", "8tan(α)-2α", false)]                                            // a is another letter
    [InlineData("r(1 + theta + cos theta + sin theta)", "r(1+θ+cos(θ)+sin(θ))", true)]
    [InlineData("2πr + rα + 2r", "2pi r+r α+2r", true)]
    public void GreekLetters_TypedOrSpelled(string given, string key, bool same) => Assert.Equal(same, MathAnswer.SameExpression(given, key));

    [Theory]
    [InlineData("(x - 4)(2x + 3)(3x + 1)", true)]
    [InlineData("(3x+1)(2x+3)(x-4)", true)]
    [InlineData("6x^3 - 13x^2 - 41x - 12", false)]                                                 // equal, but not factorised
    [InlineData("(x - 4)(6x^2 + 11x + 3)", false)]                                                 // not completely
    [InlineData("(x - 4)(2x + 3)(3x - 1)", false)]                                                 // wrong factor
    public void FactoriseCompletely_NeedsTheFactors(string given, bool right)
    {
        var key = JsonNode.Parse("""{ "value": "(3x+1)(2x+3)(x-4)", "factors": 3 }""")!;
        Assert.Equal(right, ExitTest.Correct(new ExitInput("f", "expression", 0), JsonValue.Create(given), key));
    }

    [Theory]
    [InlineData("x^4 - x^2 + c", true)]
    [InlineData("x^4 - x^2 + C", true)]
    [InlineData("x^4 - x^2", true)]
    [InlineData("x^4 - x^2 + 7", true)]
    [InlineData("y = x^4 - x^2 + c", true)]
    [InlineData("x^4 - x^2 + x + c", false)]
    [InlineData("4x^3 - 2x", false)]
    public void Integrals_AreTheSameUpToAConstant(string given, bool same)
    {
        Assert.Equal(same, MathAnswer.SameExpression(given, "x^4-x^2", plusC: true));
        Assert.False(MathAnswer.SameExpression("x^4 - x^2 + 7", "x^4-x^2"));   // without plusC a constant still matters
    }

    // ── Exit tests: keys on the server ─────────────────────────────────────

    [Fact]
    public void ExitTest_PublicJson_HasNoKeysOrSolutions()
    {
        foreach (var test in Catalog.Chapters.Select(c => c.Exit).OfType<ExitTest>())
        {
            Assert.DoesNotContain("\"key\"", test.PublicJson);
            Assert.DoesNotContain("\"solution\"", test.PublicJson);
            Assert.DoesNotContain("\"criteria\"", test.PublicJson);
            Assert.Contains("\"inputs\"", test.PublicJson);
        }
    }

    [Fact]
    public void ExitTest_EveryKeyIsRightForItsOwnSolution()
    {
        // Each key accepts itself and rejects a nearby wrong value: the keys parse and are internally consistent.
        foreach (var test in Catalog.Chapters.Select(c => c.Exit).OfType<ExitTest>())
            foreach (var part in test.Parts.Where(p => !p.Manual))
                foreach (var input in part.Inputs)
                {
                    var key = part.Key[input.Id]!;
                    JsonNode given = input.Kind switch
                    {
                        "choice" => JsonValue.Create((int)key["value"]!),
                        "numbers" => JsonValue.Create(string.Join(", ", key["values"]!.AsArray().Select(v => (string)v!)))!,
                        _ => JsonValue.Create((string?)key["value"] ?? (string)key["values"]![0]!)!
                    };
                    Assert.True(ExitTest.Correct(input, given, key), $"{test.ChapterKey} {part.Id}.{input.Id}");
                    if (input.Kind == "number")
                    {
                        // "Nearby": 1 away, or just outside the tolerance of a graph reading.
                        var away = 1 + 2 * ((double?)key["tol"] ?? 0);
                        var wrong = (MathAnswer.Number((string?)key["value"] ?? (string)key["values"]![0]!) ?? 0) + away;
                        Assert.False(ExitTest.Correct(input, JsonValue.Create(wrong.ToString(System.Globalization.CultureInfo.InvariantCulture)), key), $"{test.ChapterKey} {part.Id}.{input.Id} accepts a wrong value");
                        if (key["tol"] is not null)
                            Assert.True(ExitTest.Correct(input, JsonValue.Create(((MathAnswer.Number((string?)key["value"] ?? (string)key["values"]![0]!) ?? 0) + (double)key["tol"]! * 0.9).ToString(System.Globalization.CultureInfo.InvariantCulture)), key), $"{test.ChapterKey} {part.Id}.{input.Id} rejects a reading within its tolerance");
                    }
                }
    }

    [Fact]
    public void Coverage_HasNoMissingRepeatedOrOutsideKeys()
    {
        var rows = AMathCoverage.Build(Catalog);
        Assert.Equal(34, rows.Count);
        var withTests = rows.Where(r => r.Questions > 0).ToList();
        Assert.All(withTests, r => Assert.Empty(r.Problems));
        var functions = rows.Single(r => r.Book == "Pure Mathematics 1" && r.Chapter == 2);
        Assert.Equal(("ready", 13), (functions.Status, functions.Questions));
        Assert.True(functions.Drawings >= 4);
        Assert.Equal(12, rows.Single(r => r.Book == "Pure Mathematics 1" && r.Chapter == 1).Questions);
    }

    [Fact]
    public void Coverage_TableIsUpToDate()
    {
        var path = Path.Combine(Root(), "docs", "amath-coverage.md");
        var table = AMathCoverage.Markdown(Catalog);
        if (Environment.GetEnvironmentVariable("AMATH_WRITE_COVERAGE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, table);
        }
        Assert.True(File.Exists(path), "docs/amath-coverage.md is missing: run the tests with AMATH_WRITE_COVERAGE=1");
        Assert.Equal(table, File.ReadAllText(path).Replace("\r\n", "\n"));
    }

    // ── Drafts, handing in, review ─────────────────────────────────────────

    private static ExitTest Functions => Catalog.ByKey("pm1-functions")!.Exit!;

    [Fact]
    public async Task Draft_IsSavedAndCleaned_DrawingObjectsChecked()
    {
        var s = await _db.UserAsync(Role.Student, "Drawer");
        var svc = new ExitTestService(_db.NewContext());
        var (ok, _) = await svc.SaveDraftAsync(s.Id, Functions, Json("""
          { "q1": { "a": "9", "b": "4", "zzz": "x" }, "nope": { "a": "1" },
            "q2a": { "sketch": { "objects": [ { "type": "curve", "points": [[-4, 0], [2, -2.25], [8, 0]] }, { "type": "laser", "points": [[0,0]] }, { "type": "point", "points": [[1e9, 0]] } ] } },
            "q2b": { "pick": 7 } }
        """));
        Assert.True(ok);
        var draft = await new ExitTestService(_db.NewContext()).DraftAsync(s.Id, Functions);
        var a = JsonNode.Parse(draft!.Answers)!;
        Assert.Equal("9", (string)a["q1"]!["a"]!);
        Assert.Null(a["q1"]!["zzz"]);
        Assert.Null(a["nope"]);
        Assert.Single(a["q2a"]!["sketch"]!["objects"]!.AsArray());                               // unknown type and far point dropped
        Assert.Null(a["q2b"]!["pick"]);                                                          // no such option
    }

    [Fact]
    public async Task Submit_MarksTypedAnswers_DrawingsWaitForReview_RepeatIsTheSameAttempt()
    {
        var s = await _db.UserAsync(Role.Student, "Submitter");
        var answers = Json("""
          { "q1": { "a": "25/4", "b": "9", "c": "7/6" }, "q2b": { "why": "translate, then reflect" }, "q3b": { "a": "3", "b": "6" }, "q4a": { "inv": "√(x+2)", "dom": "-4" },
            "q2a": { "sketch": { "objects": [ { "type": "curve", "points": [[-4, 0], [2, -2.25], [8, 0]] } ] } } }
        """);
        var first = await new ExitTestService(_db.NewContext()).SubmitAsync(s.Id, Functions, answers);
        Assert.NotNull(first);
        Assert.True(first!.NeedsReview);
        var results = JsonNode.Parse(first.Results)!;
        Assert.Equal("correct", (string)results["q1"]!["status"]!);
        Assert.Equal("correct", (string)results["q3b"]!["status"]!);
        Assert.Equal("incorrect", (string)results["q4a"]!["status"]!);                          // the domain is x ≥ −2
        Assert.Equal("review", (string)results["q2a"]!["status"]!);
        Assert.Equal("blank", (string)results["q13v"]!["status"]!);
        Assert.Equal(5 + 4, first.Score);
        // Nothing shown before review: no marks, no keys.
        var view = ExitTestService.View(first, Functions);
        Assert.Equal("Submitted · Needs review", (string)view["status"]!);
        Assert.Null(view["keys"]);
        Assert.Null(view["score"]);

        var again = await new ExitTestService(_db.NewContext()).SubmitAsync(s.Id, Functions, null);   // a repeated request
        Assert.Equal(first.Id, again!.Id);
        Assert.Equal(1, await _db.NewContext().AMathExitAttempts.CountAsync(x => x.StudentId == s.Id));

        // The teacher marks the sketch; the result and the keys become visible.
        await using var db = _db.NewContext();
        var attempt = await db.AMathExitAttempts.FirstAsync(x => x.Id == first.Id);
        var svc = new ExitTestService(db);
        Assert.False((await svc.ReviewAsync(attempt, Functions, new Dictionary<string, decimal> { ["q2a"] = 9 }, Guid.NewGuid())).Ok);
        Assert.False((await svc.ReviewAsync(attempt, Functions, new Dictionary<string, decimal> { ["q2a"] = 2 }, Guid.NewGuid())).Ok);   // q2b waits too
        Assert.True((await svc.ReviewAsync(attempt, Functions, new Dictionary<string, decimal> { ["q2a"] = 2, ["q2b"] = 1 }, Guid.NewGuid())).Ok);
        var reviewed = ExitTestService.View(attempt, Functions);
        Assert.Equal(5 + 4 + 2 + 1, (decimal)reviewed["score"]!);
        Assert.NotNull(reviewed["keys"]!["q4a"]!["solution"]);
        Assert.Equal(AMathAttemptStatus.Reviewed, attempt.Status);
    }

    [Fact]
    public async Task Review_OnlyTheStudentsOfTheTeachersClasses()
    {
        var teacher = await _db.UserAsync(Role.Teacher, "Teach");
        var other = await _db.UserAsync(Role.Teacher, "Other");
        var mine = await _db.UserAsync(Role.Student, "Mine");
        var theirs = await _db.UserAsync(Role.Student, "Theirs");
        await _db.ClassAsync(teacher.Id, mine.Id);
        await _db.ClassAsync(other.Id, theirs.Id);
        foreach (var s in new[] { mine, theirs })
            await new ExitTestService(_db.NewContext()).SubmitAsync(s.Id, Functions, Json("""{ "q2a": { "sketch": { "objects": [ { "type": "point", "points": [[1, 1]] } ] } } }"""));
        var list = await new ExitTestService(_db.NewContext()).ReviewableBy(teacher.Id, admin: false).Select(a => a.StudentId).ToListAsync();
        Assert.Equal(new[] { mine.Id }, list);
        Assert.Equal(2, await new ExitTestService(_db.NewContext()).ReviewableBy(teacher.Id, admin: true).CountAsync());
    }

    // ── Coursebook exercises (practice) ────────────────────────────────────

    [Fact]
    public void Coordinate_geometry_has_the_books_exercises_3A_to_3E_each_answered_by_its_own_key()
    {
        var chapter = Catalog.ByKey("pm1-coordinate-geometry")!;
        Assert.Equal(new[] { "3A", "3B", "3C", "3D", "3E" }, chapter.Exercises.Select(e => e.Id));
        Assert.Equal("/AMath/pm1/CoordinateGeometry/Exercise/3D", chapter.Exercise("3d")!.Path);
        Assert.StartsWith("3.4 ", chapter.Exercise("3D")!.Section);

        foreach (var ex in Catalog.Chapters.SelectMany(c => c.Exercises))
        {
            // The page never receives keys, the book's answers or the notes on them.
            var pub = JsonNode.Parse(ex.Test.PublicJson)!.ToJsonString();
            foreach (var hidden in new[] { "\"key\"", "\"answer\"", "\"note\"", "\"notes\"" }) Assert.DoesNotContain(hidden, pub);

            foreach (var part in ex.Test.Parts.Where(p => p.Inputs.Count > 0))
            {
                // Every key read by the marking, and the key itself typed in is right.
                var given = new JsonObject();
                foreach (var i in part.Inputs)
                {
                    var k = part.Key[i.Id]!;
                    given[i.Id] = i.Kind switch
                    {
                        "numbers" => string.Join(", ", k["values"]!.AsArray().Select(v => (string)v!)),
                        "choice" => (int)k["value"]!,
                        _ => (string?)k["value"] ?? (string)k["values"]![0]!
                    };
                }
                Assert.True(ExitTest.Check(part, given).Values.All(v => v), $"{ex.Id} {part.Id}: its own key is not accepted.");
            }
        }
    }

    [Fact]
    public void Chapter_4_of_Pure_1_and_Probability_and_Statistics_1_have_the_books_exercises()
    {
        Assert.Equal(new[] { "4A", "4B", "4C" }, Catalog.ByKey("pm1-circular-measure")!.Exercises.Select(e => e.Id));
        Assert.Equal(new[] { "4A", "4B", "4C", "4D", "4E", "4F" }, Catalog.ByKey("ps1-probability")!.Exercises.Select(e => e.Id));
    }

    [Fact]
    public void Every_chapter_of_Pure_1_and_Probability_and_Statistics_1_has_the_books_exercises()
    {
        var chapters = Catalog.Chapters.Where(c => c.Key.StartsWith("pm1-") || c.Key.StartsWith("ps1-")).ToList();
        Assert.Equal(17, chapters.Count);
        Assert.All(chapters, c => Assert.NotEmpty(c.Exercises));
        Assert.Equal(new[] { "1A", "1B", "1C", "1D", "1E", "1F", "1G", "1H", "1I" }, Catalog.ByKey("pm1-quadratics")!.Exercises.Select(e => e.Id));
        Assert.Equal(new[] { "8A", "8B", "8C", "8D", "8E" }, Catalog.ByKey("ps1-normal-distribution")!.Exercises.Select(e => e.Id));
        Assert.Equal(95, chapters.Sum(c => c.Exercises.Count));
    }

    [Fact]
    public async Task An_exercise_becomes_homework_questions_with_the_books_answers_and_figures()
    {
        using var env = new FakeWebHostEnvironment();
        var figures = Path.Combine(env.WebRootPath, "amath", "figures", "pm1");
        Directory.CreateDirectory(figures);
        File.Copy(Path.Combine(Root(), "wwwroot", "amath", "figures", "pm1", "3B-q11.png"), Path.Combine(figures, "3B-q11.png"));
        var exercise = Catalog.ByKey("pm1-coordinate-geometry")!.Exercise("3B")!;
        var assignmentId = Guid.NewGuid();

        var questions = JsonNode.Parse(ExerciseToAssignment.Serialize(await ExerciseToAssignment.BuildAsync(env, exercise, assignmentId)))!.AsArray();

        // Every part of the book is one answerable question; questions with lettered parts get a shared stem.
        var answerable = questions.Where(q => !questions.Any(x => (string?)x!["groupId"] == (string?)q!["id"])).ToList();
        Assert.Equal(exercise.Test.Parts.Count, answerable.Count);
        Assert.All(answerable, q => Assert.Equal(1, (int)q!["marks"]!));
        var answers = exercise.Test.Definition["questions"]!.AsArray().SelectMany(q => q!["parts"]!.AsArray()).Select(p => (string)p!["answer"]!).ToList();
        Assert.Equal(answers.Where(a => a.Length > 0), answerable.Select(q => ((string)q!["answerKey"]!).Split(" (")[0]).Where(a => a.Length > 0));
        // "Show that" parts (no boxes on the practice page) are open answers.
        Assert.Equal(exercise.Test.Parts.Count(p => p.Inputs.Count == 0), answerable.Count(q => (int)q!["type"]! == (int)QuestionType.OpenText));

        // The figure is copied to the assignment's own files.
        var image = questions.Select(q => (string?)q!["imagePath"]).Single(p => p is not null)!;
        Assert.StartsWith($"{SmartSchoolAI.Services.QuestionAttachmentStorage.WebPrefix}/{assignmentId}/", image);
        Assert.NotNull(SmartSchoolAI.Services.QuestionAttachmentStorage.ResolveFromWebPath(env, image));
        Assert.DoesNotContain(answerable, q => (bool)q!["requireDrawing"]!);
    }

    [Fact]
    public async Task A_part_that_asks_for_a_drawing_is_answered_on_the_sketch_pad()
    {
        using var env = new FakeWebHostEnvironment();
        var exercise = Catalog.ByKey("ps1-probability")!.Exercise("4B")!;
        var questions = JsonNode.Parse(ExerciseToAssignment.Serialize(await ExerciseToAssignment.BuildAsync(env, exercise, Guid.NewGuid())))!.AsArray();

        var drawn = questions.Where(q => (bool?)q!["requireDrawing"] == true).Select(q => (string)q!["title"]!).ToList();
        Assert.Equal(2, drawn.Count);
        Assert.All(drawn, t => Assert.StartsWith("Draw", t));
        Assert.False(ExerciseToAssignment.AsksToDraw("Using a Venn diagram, or otherwise, find P(X ∪ Y)."));
        Assert.False(ExerciseToAssignment.AsksToDraw("Complete the table."));
        foreach (var t in new[] { "Sketch the graph of y = f(x).", "Copy and complete the tree diagram.", "Complete the Venn diagram.",
                                  "Shade the region R.", "On the diagram, mark the point P.", "Stem text\n\nDraw a tree diagram." })
            Assert.True(ExerciseToAssignment.AsksToDraw(t), t);
    }

    [Fact]
    public void Equation_answers_are_the_same_curve_in_any_form()
    {
        Assert.True(MathAnswer.SameEquation("(x-5)^2+y^2=8", "(x-5)^2+y^2-8 = 0"));
        Assert.True(MathAnswer.SameEquation("x² + y² − 10x + 17 = 0", "(x-5)^2+y^2=8"));
        Assert.True(MathAnswer.SameEquation("2x^2+2y^2=20x-34", "(x-5)^2+y^2=8"));
        Assert.False(MathAnswer.SameEquation("(x-5)^2+y^2=9", "(x-5)^2+y^2=8"));
        Assert.False(MathAnswer.SameEquation("(x+5)^2+y^2=8", "(x-5)^2+y^2=8"));
        Assert.False(MathAnswer.SameEquation("(x-5)^2+y^2-8", "(x-5)^2+y^2=8"));       // not an equation
        Assert.False(MathAnswer.SameEquation("0=0", "(x-5)^2+y^2=8"));
    }

    [Fact]
    public void Two_points_or_two_circles_may_be_given_in_either_order()
    {
        var ex = Catalog.ByKey("pm1-coordinate-geometry")!.Exercise("3E")!.Test;
        var points = ex.Part("q5a")!;                                                     // A(0, 6), B(8, 10)
        var swapped = new JsonObject { ["xA"] = "8", ["yA"] = "10", ["xB"] = "0", ["yB"] = "6" };
        Assert.True(ExitTest.Check(points, swapped).Values.All(v => v));
        var mixed = new JsonObject { ["xA"] = "8", ["yA"] = "6", ["xB"] = "0", ["yB"] = "10" };   // x of one, y of the other
        Assert.False(ExitTest.Check(points, mixed).Values.All(v => v));

        var circles = Catalog.ByKey("pm1-coordinate-geometry")!.Exercise("3D")!.Test.Part("q8")!;
        var r = ExitTest.Check(circles, new JsonObject { ["eq1"] = "(x-5)^2+(y-4)^2=8", ["eq2"] = "(x-5)^2+(y-1)^2=8" });
        Assert.Equal(1, r.Values.Count(v => v));                                         // the right one is marked right
    }
}
