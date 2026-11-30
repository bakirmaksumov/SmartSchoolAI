using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Data;
using SmartSchoolAI.Models;

namespace SmartSchoolAI.Services;

/// <summary>
/// The Cambridge syllabus editions bundled with the app (<c>Data/Seed/syllabus-*.json</c>: component and topic codes,
/// titles and page numbers, parsed from the official PDFs by <see cref="SyllabusPdfParser"/> — not the PDFs), added
/// as published versions on start when the database has no edition for those exam years yet. A new installation
/// thereby has the topics without an administrator uploading the PDFs. Nothing that exists is ever changed: an edition
/// already imported (same file or same years), published or still a draft, is left exactly as it is.
/// </summary>
public static class SyllabusSeed
{
    private sealed record Topic(string Number, string Title, int Page);
    private sealed record Component(int Number, string Title, int Page, List<Topic> Topics);
    private sealed record Edition(string Code, string? Title, int FirstExamYear, int LastExamYear, string? DocumentVersion,
                                  string SourceName, string SourceSha256, List<Component> Components);
    private sealed record SeedFile(List<Edition> Editions);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Adds the bundled editions that are missing; returns how many were added.</summary>
    public static async Task<int> ApplyAsync(AppDbContext db, string seedDirectory, ILogger? logger = null)
    {
        if (!Directory.Exists(seedDirectory)) return 0;
        var added = 0;
        foreach (var file in Directory.GetFiles(seedDirectory, "syllabus-*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            SeedFile? seed;
            try { seed = JsonSerializer.Deserialize<SeedFile>(await File.ReadAllTextAsync(file), Json); }
            catch (JsonException ex)
            {
                logger?.LogWarning("Syllabus seed {File} could not be read: {Message}", Path.GetFileName(file), ex.Message);
                continue;
            }
            foreach (var e in seed?.Editions ?? new())
            {
                if (e.Components.Count == 0 || e.Components.All(c => c.Topics.Count == 0)) continue;
                var exists = await db.SyllabusVersions.AnyAsync(v =>
                    v.SourceSha256 == e.SourceSha256
                    || (v.Program.Code == e.Code && v.FirstExamYear == e.FirstExamYear && v.LastExamYear == e.LastExamYear));
                if (exists) continue;

                var program = await db.SyllabusPrograms.FirstOrDefaultAsync(p => p.Code == e.Code)
                              ?? db.SyllabusPrograms.Add(new SyllabusProgram { Code = e.Code, Title = e.Title ?? e.Code }).Entity;
                var now = DateTime.UtcNow;
                var version = new SyllabusVersion
                {
                    Program = program,
                    FirstExamYear = e.FirstExamYear,
                    LastExamYear = e.LastExamYear,
                    DocumentVersion = e.DocumentVersion,
                    SourceName = $"{e.SourceName} (bundled with the app)",
                    SourceSha256 = e.SourceSha256,
                    Status = SyllabusVersionStatus.Published,
                    ImportedAt = now,
                    PublishedAt = now,
                };
                foreach (var c in e.Components.OrderBy(c => c.Number))
                {
                    var component = new SyllabusComponent { Number = c.Number, Title = c.Title, SourcePage = c.Page };
                    var order = 0;
                    foreach (var t in c.Topics)
                        component.Topics.Add(new SyllabusTopic { Number = t.Number, Title = t.Title, Order = ++order, SourcePage = t.Page });
                    version.Components.Add(component);
                }
                db.SyllabusVersions.Add(version);
                await db.SaveChangesAsync();
                added++;
                logger?.LogInformation("Syllabus {Code} {First}–{Last} added from the bundled list ({Topics} topics)",
                    e.Code, e.FirstExamYear, e.LastExamYear, e.Components.Sum(c => c.Topics.Count));
            }
        }
        return added;
    }
}
