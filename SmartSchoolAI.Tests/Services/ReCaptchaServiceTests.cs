using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>reCAPTCHA v3 on the login form: Google's answer must be a success, for "login", with a score ≥ MinScore.</summary>
public class ReCaptchaServiceTests
{
    private sealed class Google(string reply) : HttpMessageHandler
    {
        public string? Sent;
        public Uri? Url;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri;
            Sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (ReCaptchaService, Google) Service(string reply, string? secret = "the-secret", string? minScore = null)
    {
        var google = new Google(reply);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReCaptcha:SiteKey"] = "the-site-key", ["ReCaptcha:SecretKey"] = secret, ["ReCaptcha:MinScore"] = minScore
        }).Build();
        return (new ReCaptchaService(new Factory(google), config, NullLogger<ReCaptchaService>.Instance), google);
    }

    [Fact]
    public async Task A_person_signing_in_passes_and_the_token_goes_to_google()
    {
        var (service, google) = Service("""{"success":true,"score":0.9,"action":"login"}""");
        Assert.True(await service.VerifyAsync("a-token", "10.0.0.1"));
        Assert.Equal(ReCaptchaService.GoogleVerifyUrl, google.Url!.ToString());
        Assert.Contains("secret=the-secret", google.Sent);
        Assert.Contains("response=a-token", google.Sent);
        Assert.Contains("remoteip=10.0.0.1", google.Sent);
    }

    [Theory]
    [InlineData("""{"success":true,"score":0.3,"action":"login"}""")]       // scored as a bot
    [InlineData("""{"success":true,"score":0.9,"action":"homepage"}""")]    // a token made for another action
    [InlineData("""{"success":false,"error-codes":["timeout-or-duplicate"]}""")]
    [InlineData("""{"success":true,"action":"login"}""")]                   // no score: a v2 answer
    [InlineData("not json")]
    public async Task Anything_else_is_refused(string reply)
    {
        var (service, _) = Service(reply);
        Assert.False(await service.VerifyAsync("a-token", null));
    }

    [Fact]
    public async Task No_token_is_refused_without_asking_google()
    {
        var (service, google) = Service("""{"success":true,"score":0.9,"action":"login"}""");
        Assert.False(await service.VerifyAsync("", null));
        Assert.Null(google.Sent);
    }

    [Fact]
    public async Task The_threshold_is_a_setting()
    {
        var (strict, _) = Service("""{"success":true,"score":0.6,"action":"login"}""", minScore: "0.7");
        Assert.False(await strict.VerifyAsync("a-token", null));
        var (lenient, _) = Service("""{"success":true,"score":0.6,"action":"login"}""", minScore: "0.5");
        Assert.True(await lenient.VerifyAsync("a-token", null));
    }

    [Fact]
    public async Task Without_a_secret_key_the_check_is_skipped()
    {
        var (service, google) = Service("""{"success":false}""", secret: null);
        Assert.True(await service.VerifyAsync(null, null));
        Assert.Null(google.Sent);
    }
}
