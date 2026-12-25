using System.Text.Json;
using System.Text.Json.Nodes;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services.AMath;

/// <summary>
/// Turns a coursebook exercise (Data/AMath/{book}/exercises/{id}.json) into an assignment's question list, so a teacher
/// can set it as homework and it goes through the usual assignment flow (recipients, deadline, marking, results).
/// A question with lettered parts becomes a shared question (its text and figure) with one answerable part per letter;
/// a question without parts is one question. The book's printed answer is the answer key; a part with answer boxes
/// is a short answer, a "show that" / "explain" part an open answer marked against the book's answer.
/// </summary>
public static class ExerciseToAssignment
{
    public static string Title(AMathChapter chapter, AMathExercise exercise) =>
        $"Exercise {exercise.Id} · {chapter.Title} ({chapter.Course})";

    public static string Description(AMathChapter chapter, AMathExercise exercise) =>
        $"Coursebook exercise {exercise.Id}" + (exercise.Section.Length > 0 ? $", section {exercise.Section}" : "") +
        $", {chapter.Course}. Answers are marked against the book's answers.";

    /// <summary>The questions in assignment form; figures are copied to the assignment's own attachments.</summary>
    public static async Task<List<object>> BuildAsync(IWebHostEnvironment env, AMathExercise exercise, Guid assignmentId)
    {
        var list = new List<object>();
        foreach (var q in exercise.Test.Definition["questions"]!.AsArray())
        {
            var stem = Text(q!["stem"]);
            var parts = q["parts"]?.AsArray().Select(p => p!).ToList() ?? new();
            var figures = (q["figures"]?.AsArray() ?? new JsonArray()).Select(f => FigureBytes(env, (string?)f?["src"])).OfType<byte[]>().ToList();
            // Figure n is stored under the question that shows it.
            async Task<string?> Figure(int n, string questionId) => n < figures.Count
                ? await QuestionAttachmentStorage.SaveAsync(env, figures[n], ".png", assignmentId, questionId, "diagram") : null;

            var single = parts.Count == 1 && string.IsNullOrEmpty((string?)parts[0]["label"]);
            if (single)
            {
                var id = Guid.NewGuid().ToString();
                list.Add(Part(id, null, Join(stem, Text(parts[0]["prompt"])), parts[0], await Figure(0, id)));
                continue;
            }

            var groupId = Guid.NewGuid().ToString();
            list.Add(new
            {
                id = groupId, title = stem, type = (int)QuestionType.ShortAnswer, difficulty = DifficultyLevel.Medium.ToString(),
                answerKey = "", options = Array.Empty<string>(), imagePath = await Figure(0, groupId)
            });
            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var label = (string?)p["label"];
                var title = Text(p["prompt"]);
                if (title.Length == 0) title = string.IsNullOrEmpty(label) ? stem : $"Part ({label})";
                // A second figure belongs to a later part (e.g. "the design in part a, extended").
                var id = Guid.NewGuid().ToString();
                list.Add(Part(id, groupId, title, p, i > 0 ? await Figure(i, id) : null));
            }
        }
        return list;
    }

    private static object Part(string id, string? groupId, string title, JsonNode part, string? imagePath)
    {
        var boxes = part["inputs"]?.AsArray().Count ?? 0;
        var answer = Text(part["answer"]);
        var note = Text(part["note"]);
        return new
        {
            id, groupId, title,
            type = (int)(boxes > 0 ? QuestionType.ShortAnswer : QuestionType.OpenText),
            difficulty = DifficultyLevel.Medium.ToString(),
            answerKey = note.Length > 0 ? $"{answer} ({note})" : answer,
            options = Array.Empty<string>(),
            imagePath,
            marks = 1,
            // "Draw a Venn diagram …", "Sketch …": answered on the sketch pad (over the question's figure, if any).
            requireDrawing = boxes == 0 && AsksToDraw(title)
        };
    }

    /// <summary>
    /// The part asks the student to draw — "Draw …", "Sketch …", "Copy and complete the diagram …", "Complete the tree
    /// diagram …", "Shade …", "Illustrate …", "Plot …", "On the diagram, …" — so every exercise added later gets the
    /// sketch pad for such parts too.
    /// </summary>
    public static bool AsksToDraw(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text,
            @"(^|\n)\s*(Draw|Sketch|Shade|Illustrate|Plot|Construct|On (the|this|a copy of the) (diagram|grid|graph)|Copy and complete|Complete the [\w\s-]*(diagram|graph|grid))\b");

    private static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + "\n\n" + b;

    /// <summary>The figure under wwwroot/amath/figures; null for anything else.</summary>
    private static byte[]? FigureBytes(IWebHostEnvironment env, string? src)
    {
        if (string.IsNullOrEmpty(src) || !src.StartsWith("/amath/figures/", StringComparison.Ordinal) || src.Contains("..")) return null;
        var path = Path.Combine(env.WebRootPath, src.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    public static string Serialize(List<object> questions) => JsonSerializer.Serialize(questions);
}
