using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

public class StudentSimulatorScriptsTests
{
    public static IEnumerable<object[]> Pages => StudentSimulatorScripts.Pages.Select(p => new object[] { p });

    [Theory]
    [MemberData(nameof(Pages))]
    public void Every_page_has_a_script_with_a_caption_for_each_step(string page)
    {
        var script = StudentSimulatorScripts.For(page);

        Assert.NotNull(script);
        Assert.NotEmpty(script!.Steps);
        Assert.All(script.Steps, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Target));
            Assert.False(string.IsNullOrWhiteSpace(s.Caption));
            Assert.Contains(s.Kind, new[] { "content", "action", "press", "fill", "choose" });
            if (s.Kind is "fill" or "choose") Assert.False(string.IsNullOrEmpty(s.Value));
        });
        Assert.All(script.Skipped, s => Assert.False(string.IsNullOrWhiteSpace(s.Value)));   // every skip says why
    }

    [Fact]
    public void The_invite_code_typed_in_the_demo_fits_the_real_field()
    {
        var code = StudentSimulatorScripts.For("my-work")!.Steps.Single(s => s.Target == "#inviteCode").Value!;

        Assert.Equal(6, code.Length);                       // maxlength="6" in _JoinClassModal
    }

    [Fact]
    public void The_class_chosen_in_the_demo_is_one_of_the_sample_classes()
    {
        var chosen = StudentSimulatorScripts.For("my-work")!.Steps.Single(s => s.Kind == "choose").Value;
        var (classes, _) = StudentSimulatorSamples.CreateClasses(DateTime.UtcNow);

        Assert.Contains(classes, c => c.Id.ToString() == chosen);
    }

    [Fact]
    public void An_unknown_page_has_no_script()
        => Assert.Null(StudentSimulatorScripts.For("teacher-dashboard"));
}
