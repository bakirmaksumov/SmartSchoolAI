using System.Text.RegularExpressions;

namespace SmartSchoolAI.Services;

/// <summary>
/// Reads a library question's source label, as written when a past paper is imported
/// ("9709/12 · May/June 2026 · Q1(a)", "9709/01 · Specimen 2027 · Q10(b)(i)"): the paper code and the year.
/// </summary>
public static class LibrarySource
{
    public static (string? Paper, int? Year) Parse(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return (null, null);
        var parts = label.Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var paper = parts.Length > 0 && Regex.IsMatch(parts[0], @"^\d{4}/\d{1,2}$") ? parts[0] : null;
        var year = parts.Skip(1).Select(p => Regex.Match(p, @"\b(19|20)\d{2}\b")).FirstOrDefault(m => m.Success);
        return (paper, year is null ? null : int.Parse(year.Value));
    }
}
