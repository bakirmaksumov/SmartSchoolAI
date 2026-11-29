using Microsoft.EntityFrameworkCore;
using SmartSchoolAI.Models;
using SmartSchoolAI.Services;
using SmartSchoolAI.Tests.TestHelpers;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>The bundled 9709 topic lists (Data/Seed) reach a new installation as published editions, once, and never
/// touch an edition that is already there.</summary>
public class SyllabusSeedTests : IDisposable
{
    private readonly TestDbContextFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    /// <summary>The app's own seed folder, found from the test's location.</summary>
    private static string SeedDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSchoolAI.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Data", "Seed");
    }

    [Fact]
    public async Task A_new_installation_gets_both_9709_editions_published_once()
    {
        Assert.Equal(2, await SyllabusSeed.ApplyAsync(_factory.Context, SeedDirectory()));
        var versions = await _factory.Context.SyllabusVersions.Include(v => v.Components).ThenInclude(c => c.Topics)
            .OrderBy(v => v.FirstExamYear).ToListAsync();
        Assert.Equal(new[] { "2023–2025", "2026–2027" }, versions.Select(v => v.Years));
        Assert.All(versions, v =>
        {
            Assert.Equal(SyllabusVersionStatus.Published, v.Status);
            Assert.Equal(6, v.Components.Count);
            Assert.Equal(38, v.Components.Sum(c => c.Topics.Count));
            Assert.EndsWith("(bundled with the app)", v.SourceName);
        });
        var p1 = versions[0].Components.Single(c => c.Number == 1);
        Assert.Equal("Pure Mathematics 1", p1.Title);
        Assert.Equal(new[] { "1.1 Quadratics", "1.2 Functions", "1.3 Coordinate geometry", "1.4 Circular measure",
                             "1.5 Trigonometry", "1.6 Series", "1.7 Differentiation", "1.8 Integration" },
            p1.Topics.OrderBy(t => t.Order).Select(t => $"{t.Number} {t.Title}"));
        Assert.Equal(1, await _factory.Context.SyllabusPrograms.CountAsync(p => p.Code == "9709"));

        // Started again: nothing added twice.
        Assert.Equal(0, await SyllabusSeed.ApplyAsync(_factory.Context, SeedDirectory()));
        Assert.Equal(2, await _factory.Context.SyllabusVersions.CountAsync());
    }

    [Fact]
    public async Task An_edition_already_in_the_library_is_left_exactly_as_it_is()
    {
        var program = new SyllabusProgram { Code = "9709", Title = "Mathematics" };
        var draft = new SyllabusVersion { Program = program, FirstExamYear = 2026, LastExamYear = 2027, SourceName = "uploaded.pdf",
                                          SourceSha256 = "other", Status = SyllabusVersionStatus.Draft };
        _factory.Context.SyllabusVersions.Add(draft);
        await _factory.Context.SaveChangesAsync();

        Assert.Equal(1, await SyllabusSeed.ApplyAsync(_factory.Context, SeedDirectory()));       // only 2023–2025
        var again = await _factory.Context.SyllabusVersions.SingleAsync(v => v.FirstExamYear == 2026);
        Assert.Equal((draft.Id, SyllabusVersionStatus.Draft, "uploaded.pdf"), (again.Id, again.Status, again.SourceName));
    }

    [Fact]
    public async Task No_seed_folder_means_nothing_to_add()
    {
        Assert.Equal(0, await SyllabusSeed.ApplyAsync(_factory.Context, Path.Combine(Path.GetTempPath(), "no-such-seed-" + Guid.NewGuid())));
    }
}
