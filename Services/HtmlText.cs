using System.Net;
using System.Text.RegularExpressions;

namespace SmartSchoolAI.Services;

/// <summary>
/// Small text helpers for cleaning rich-editor input before persistence.
/// Question titles are displayed HTML-encoded, so any markup pasted into the
/// editor (font/color/span) would show up as literal text — we strip it here.
/// </summary>
public static partial class HtmlText
{
    // Match only real HTML tags (`<` + optional `/` + a letter), so mathematical
    // inequalities like "x < -3a" or "|x+3a| > a" are left intact.
    [GeneratedRegex("</?[a-zA-Z][^>]*>")]
    private static partial Regex TagRegex();

    /// <summary>Removes HTML tags and decodes entities, returning clean plain text.</summary>
    public static string StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;

        // Decode BEFORE stripping tags, not after: an entity-encoded tag
        // ("&lt;img src=x onerror=..&gt;") has no literal '<'/'>' for TagRegex
        // to match, so stripping-then-decoding let it survive untouched and
        // only turn into a real, executable tag once something downstream
        // (this method's own old decode step, or a client-side reload into
        // innerHTML) decoded it later. Decoding first means any tag hiding
        // behind entities is normalised to real angle brackets and removed by
        // the same pass that catches literal ones.
        var decoded = WebUtility.HtmlDecode(html);
        return TagRegex().Replace(decoded, string.Empty).Trim();
    }

    /// <summary>
    /// Shortens text that may hold $…$ maths to about <paramref name="max"/> characters. A cut inside a formula would
    /// leave LaTeX that cannot be typeset, so the formula is finished when it ends soon, or the cut moves before it.
    /// </summary>
    public static string ShortenMath(string? text, int max, string ellipsis = " …")
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        if (text.Length <= max) return text;
        var cut = max;
        // Where does the formula that the cut falls in start ($ or $$), if any?
        int open = -1, i = 0;
        var display = false;
        while (i < cut)
        {
            if (text[i] == '\\') { i += 2; continue; }                          // \$ is a dollar, not a delimiter
            if (text[i] != '$') { i++; continue; }
            var dbl = i + 1 < text.Length && text[i + 1] == '$';
            if (open < 0) { open = i; display = dbl; i += dbl ? 2 : 1; }
            else if (display && !dbl) i++;
            else { open = -1; i += display ? 2 : 1; }
        }
        if (open >= 0)
        {
            var delim = display ? "$$" : "$";
            var close = -1;
            for (var j = Math.Max(open + delim.Length, cut - (display ? 1 : 0)); j < text.Length; j++)
            {
                if (text[j] == '\\') { j++; continue; }
                if (string.CompareOrdinal(text, j, delim, 0, delim.Length) == 0) { close = j; break; }
            }
            cut = close >= 0 && (close - cut <= 120 || open == 0) ? close + delim.Length : open;
        }
        return cut >= text.Length ? text : text[..cut].TrimEnd() + ellipsis;
    }
}
