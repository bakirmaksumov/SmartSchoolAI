using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services.AMath;

/// <summary>What a student has done on one exercise: parts answered right, parts checked, and when last.</summary>
public sealed record ExercisePractice(IReadOnlySet<string> Solved, IReadOnlySet<string> Tried, DateTime UpdatedAt)
{
    public static readonly ExercisePractice None = new(new HashSet<string>(), new HashSet<string>(), DateTime.MinValue);
}

/// <summary>
/// Practice on the coursebook exercises: a student's Check is recorded (which parts were checked, which were right),
/// shown back to the student on the exercise page and to their teachers on the class progress page. Only parts with
/// answer boxes count — "show that" parts are compared with the book by the student and leave no trace.
/// </summary>
public class ExerciseProgressService
{
    private readonly AppDbContext _db;
    public ExerciseProgressService(AppDbContext db) => _db = db;

    /// <summary>The parts a student can answer on the page (and so can be counted as solved).</summary>
    public static int Checkable(AMathExercise exercise) => exercise.Test.Parts.Count(p => p.Inputs.Count > 0);

    /// <summary>Records one Check of one part. A part once right stays solved.</summary>
    public async Task RecordAsync(Guid studentId, AMathChapter chapter, AMathExercise exercise, string partId, bool correct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var row = await _db.AMathExerciseProgress.FirstOrDefaultAsync(p =>
                p.StudentId == studentId && p.ChapterKey == chapter.Key && p.ExerciseId == exercise.Id);
            if (row is null)
            {
                row = new AMathExerciseProgress { StudentId = studentId, ChapterKey = chapter.Key, ExerciseId = exercise.Id };
                _db.AMathExerciseProgress.Add(row);
            }
            row.Tried = Add(row.Tried, partId);
            if (correct) row.Solved = Add(row.Solved, partId);
            row.UpdatedAt = DateTime.UtcNow;
            try { await _db.SaveChangesAsync(); return; }
            catch (DbUpdateException) when (attempt == 0)
            {
                // Two checks at once made the row twice; the other one won — add this check to it.
                _db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The student's practice on every exercise of these chapters, by "chapterKey/exerciseId".</summary>
    public async Task<Dictionary<string, ExercisePractice>> ForStudentAsync(Guid studentId, IEnumerable<string> chapterKeys)
        => (await ForStudentsAsync(new[] { studentId }, chapterKeys)).GetValueOrDefault(studentId) ?? new();

    /// <summary>Practice of several students: student → "chapterKey/exerciseId" → practice.</summary>
    public async Task<Dictionary<Guid, Dictionary<string, ExercisePractice>>> ForStudentsAsync(IEnumerable<Guid> studentIds, IEnumerable<string> chapterKeys)
    {
        var ids = studentIds.ToList();
        var keys = chapterKeys.ToList();
        var rows = await _db.AMathExerciseProgress.AsNoTracking()
            .Where(p => ids.Contains(p.StudentId) && keys.Contains(p.ChapterKey)).ToListAsync();
        return rows.GroupBy(r => r.StudentId).ToDictionary(g => g.Key, g => g.ToDictionary(
            r => $"{r.ChapterKey}/{r.ExerciseId}",
            r => new ExercisePractice(Parse(r.Solved), Parse(r.Tried), r.UpdatedAt)));
    }

    private static HashSet<string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<HashSet<string>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static string Add(string json, string id)
    {
        var set = Parse(json);
        set.Add(id);
        return JsonSerializer.Serialize(set.Order(StringComparer.Ordinal));
    }
}
