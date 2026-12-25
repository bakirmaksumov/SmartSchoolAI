using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>The Paper and Year filters of the library picker read them from the question's source label.</summary>
public class LibrarySourceTests
{
    [Theory]
    [InlineData("9709/12 · May/June 2026 · Q1(a)", "9709/12", 2026)]
    [InlineData("9709/01 · Specimen 2027 · Q10(b)(i)", "9709/01", 2027)]
    [InlineData("9709/32 · Q4", "9709/32", null)]
    [InlineData("My own question", null, null)]
    [InlineData(null, null, null)]
    public void Reads_the_paper_and_the_year(string? label, string? paper, int? year) =>
        Assert.Equal((paper, year), LibrarySource.Parse(label));
}
