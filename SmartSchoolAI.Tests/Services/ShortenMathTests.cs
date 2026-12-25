using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>
/// Shortened question text never ends inside a formula: a half formula cannot be typeset, and the teacher saw raw
/// LaTeX ("= \frac{ …") on the import review and the analytics answers.
/// </summary>
public class ShortenMathTests
{
    [Fact]
    public void Short_text_is_kept() => Assert.Equal("Solve $x^2 = 4$.", HtmlText.ShortenMath("Solve $x^2 = 4$.", 90));

    [Fact]
    public void Plain_text_is_cut_at_the_limit() =>
        Assert.Equal("abcde …", HtmlText.ShortenMath("abcdefghij", 5));

    [Fact]
    public void A_formula_that_ends_soon_is_finished()
    {
        var text = "Prove the identity $\\frac{1 + \\sin x}{1 - \\sin x} = 2$ and then more words after it.";
        var shortText = HtmlText.ShortenMath(text, 30);
        Assert.Equal("Prove the identity $\\frac{1 + \\sin x}{1 - \\sin x} = 2$ …", shortText);
    }

    [Fact]
    public void A_long_formula_is_left_out()
    {
        var text = "Hence solve $" + new string('x', 300) + "$ for x.";
        Assert.Equal("Hence solve …", HtmlText.ShortenMath(text, 30));
    }

    [Fact]
    public void Display_maths_is_finished_whole()
    {
        var text = "Answer: $$\\begin{cases} x = 1 \\\\ y = 2 \\end{cases}$$ and the rest of it.";
        Assert.Equal("Answer: $$\\begin{cases} x = 1 \\\\ y = 2 \\end{cases}$$ …", HtmlText.ShortenMath(text, 20));
    }

    [Fact]
    public void Every_dollar_in_the_result_is_paired()
    {
        var text = "Find $a$ and $b$ when $\\frac{a}{b} = \\sqrt{2}$ and $a + b = 10$, giving each answer exactly.";
        for (var max = 1; max < text.Length; max++)
            Assert.True(HtmlText.ShortenMath(text, max).Count(c => c == '$') % 2 == 0, $"odd $ at {max}");
    }
}
