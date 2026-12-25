using System.Text.Json;
using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>The JSON a model sends back is used even when it comes wrapped in a fence or a sentence.</summary>
public class CleanJsonTests
{
    [Theory]
    [InlineData("{\"rows\":[]}")]
    [InlineData("```json\n{\"rows\":[]}\n```")]
    // A real-AI run of the Cambridge import failed once with "The AI reply could not be used": a reply that does not
    // start with the JSON (a sentence before it, or after it) is now cut to the object.
    [InlineData("Here is the reading of the mark scheme:\n```json\n{\"rows\":[]}\n```\nLet me know if you need more.")]
    [InlineData("Here is the reading: {\"rows\":[]}")]
    public void The_object_is_found(string raw) =>
        Assert.Equal(JsonValueKind.Array, JsonDocument.Parse(OpenRouterClient.CleanJson(raw)).RootElement.GetProperty("rows").ValueKind);

    [Fact]
    public void Backslashes_of_LaTeX_are_kept_valid() =>
        Assert.Equal(@"$\frac{1}{2}$", JsonDocument.Parse(OpenRouterClient.CleanJson(@"{""a"":""$\frac{1}{2}$""}")).RootElement.GetProperty("a").GetString());

    [Fact]
    public void An_array_reply_stays_an_array() =>
        Assert.Equal(2, JsonDocument.Parse(OpenRouterClient.CleanJson("Graded:\n[{\"index\":0},{\"index\":1}]")).RootElement.GetArrayLength());
}
