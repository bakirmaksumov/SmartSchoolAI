using System.Text;
using System.Text.Json.Nodes;

namespace SmartSchoolAI.Services.AMath;

/// <summary>
/// The coverage table of Cambridge Mathematics 9709 (docs/amath-coverage.md) and the checks behind it: for each book and
/// chapter, whether its lesson and exit test are ready, where the source exercise and its answers are printed, how many
/// questions, parts and drawing parts the exit test has — and the problems found in the exit test's keys:
///   * missing    — a part marked automatically with no key, or a part with no source item;
///   * repeated   — two parts mapped to the same source item;
///   * outside    — a question placed on a page outside the chapter's End-of-chapter review exercise;
///   * no answers — the book's Answers section has no block for this chapter's review exercise.
/// A key is never matched by question number alone: each part names its exercise item ("7(iii)"), and the answers are
/// looked up only in that chapter's End-of-chapter review block (answers-index.json).
/// </summary>
public static class AMathCoverage
{
    public sealed record Row(string Book, int Chapter, string Title, string Status, string Exercise, string Answers,
        int Questions, int Parts, int Drawings, int Manual, decimal Marks, List<string> Problems, string Source = "—");

    public static List<Row> Build(AMathCatalog catalog)
    {
        var rows = new List<Row>();
        foreach (var book in catalog.Books)
        {
            var index = catalog.AnswersIndex["books"]?[book.Key] as JsonObject;
            for (var i = 0; i < book.Chapters.Count; i++)
            {
                var ch = book.Chapters[i];
                var next = i + 1 < book.Chapters.Count ? book.Chapters[i + 1].EndOfChapter : null;
                var block = index?[ch.Number.ToString()];
                var answers = block is null ? "—" : $"pp. {block["start"]!["printed"]}–{block["end"]!["printed"]} (PDF {block["start"]!["pdf"]}–{block["end"]!["pdf"]})";
                var exercise = ch.EndOfChapter is { } e ? $"p. {e.Printed} (PDF {e.Pdf})" : "—";
                var problems = new List<string>();
                int questions = 0, parts = 0, drawings = 0, manual = 0;
                decimal marks = 0;
                var source = "—";
                if (ch.Exit is { } test)
                {
                    var src = test.Definition["source"];
                    source = (string?)src?["reproduction"] == "book" ? "book" : "equivalent";
                    var printed = src?["printed"]?.AsArray().Select(p => (int)p!).ToArray() ?? Array.Empty<int>();
                    if (printed.Length == 2) exercise = $"pp. {printed[0]}–{printed[1]} (PDF {src!["pdf"]![0]}–{src["pdf"]![1]})";
                    if (block is null) problems.Add("no answers: the Answers section has no block for this review exercise");
                    var items = new Dictionary<string, string>();
                    foreach (var q in test.Definition["questions"]!.AsArray())
                    {
                        questions++;
                        var page = (int?)q!["source"]?["printed"];
                        if (page is null) problems.Add($"missing: question {q["number"]} has no source page");
                        else if (ch.EndOfChapter is { } eoc && (page < eoc.Printed || page > eoc.Printed + 4))
                            problems.Add($"outside: question {q["number"]} on p. {page}, the exercise starts on p. {eoc.Printed}");
                        foreach (var p in q["parts"]!.AsArray())
                        {
                            parts++;
                            var part = test.Part((string)p!["id"]!)!;
                            marks += part.Marks;
                            if (part.Inputs.Any(x => x.Kind == "drawing")) drawings++;
                            if (part.Manual) manual++;
                            var item = (string?)p["source"]?["item"];
                            if (string.IsNullOrEmpty(item)) problems.Add($"missing: part {part.Id} has no source item");
                            else if (items.TryGetValue(item, out var other)) problems.Add($"repeated: parts {other} and {part.Id} both map to item {item}");
                            else items[item] = part.Id;
                            foreach (var input in part.Inputs.Where(x => x.Kind is not ("text" or "drawing")))
                                if (part.Key[input.Id] is null) problems.Add($"missing: part {part.Id} has no key for {input.Id}");
                            if (part.Manual && string.IsNullOrEmpty((string?)p["criteria"]) && string.IsNullOrEmpty((string?)p["solution"]))
                                problems.Add($"missing: part {part.Id} is marked by the teacher but has no criteria or solution");
                        }
                    }
                }
                var status = !ch.Available ? "planned" : ch.Exit is null ? "lesson only" : problems.Count == 0 ? "ready" : "needs attention";
                rows.Add(new Row(book.Title, ch.Number, ch.Title, status, exercise, answers, questions, parts, drawings, manual, marks, problems, source));
            }
        }
        return rows;
    }

    /// <summary>The coverage table as Markdown (docs/amath-coverage.md).</summary>
    public static string Markdown(AMathCatalog catalog)
    {
        var rows = Build(catalog);
        var sb = new StringBuilder();
        sb.AppendLine("# Cambridge Mathematics 9709 — coverage");
        sb.AppendLine();
        sb.AppendLine("Generated from `Data/AMath` by `AMathCoverage` (the test `Coverage_TableIsUpToDate` keeps it current; run it with `AMATH_WRITE_COVERAGE=1` to rewrite this file).");
        sb.AppendLine("Pages: printed page in the coursebook, PDF page in brackets. Questions: \"book\" — the End-of-chapter review exercise as printed in the coursebook (used with the school's permission), keys from the book's Answers; \"equivalent\" — original questions, one per source item.");
        sb.AppendLine();
        foreach (var book in rows.GroupBy(r => r.Book))
        {
            var ready = book.Count(r => r.Status == "ready");
            sb.AppendLine($"## {book.Key} — {ready} of {book.Count()} chapters ready");
            sb.AppendLine();
            sb.AppendLine("| Ch | Title | Status | Questions from | Review exercise | Answers | Questions | Parts | Drawing parts | Teacher-marked parts | Marks | Checks |");
            sb.AppendLine("|---:|---|---|---|---|---|---:|---:|---:|---:|---:|---|");
            foreach (var r in book)
                sb.AppendLine($"| {r.Chapter} | {r.Title} | {r.Status} | {r.Source} | {r.Exercise} | {r.Answers} | {r.Questions} | {r.Parts} | {r.Drawings} | {r.Manual} | {r.Marks:0.##} | {(r.Problems.Count == 0 ? (r.Questions > 0 ? "keys complete, sources unique" : "—") : string.Join("; ", r.Problems))} |");
            sb.AppendLine();
        }
        return sb.ToString().Replace("\r\n", "\n");
    }
}
