using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using SmartSchoolAI.Services;
using Xunit;

namespace SmartSchoolAI.Tests.Services;

/// <summary>The E2E sign-in uses Google's reCAPTCHA test keys; Production refuses to start with them.</summary>
public class ReCaptchaGuardTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "SmartSchoolAI";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Config(string? site, string? secret) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ReCaptcha:SiteKey"] = site, ["ReCaptcha:SecretKey"] = secret }).Build();

    [Theory]
    [InlineData(ReCaptchaGuard.TestSiteKey, ReCaptchaGuard.TestSecretKey)]
    [InlineData(ReCaptchaGuard.TestSiteKey, "the-site-secret")]
    [InlineData("the-site-key", ReCaptchaGuard.TestSecretKey)]
    public void Production_refuses_the_test_keys(string site, string secret) =>
        Assert.Throws<InvalidOperationException>(() => ReCaptchaGuard.EnsureProductionKeys(Config(site, secret), new Env("Production")));

    [Fact]
    public void Production_refuses_a_siteverify_other_than_googles()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReCaptcha:SiteKey"] = "the-site-key", ["ReCaptcha:SecretKey"] = "the-site-secret",
            ["ReCaptcha:VerifyUrl"] = "http://127.0.0.1:5199/recaptcha/siteverify"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => ReCaptchaGuard.EnsureProductionKeys(config, new Env("Production")));
        ReCaptchaGuard.EnsureProductionKeys(config, new Env("E2E"));
    }

    [Fact]
    public void Production_keeps_its_own_keys() =>
        ReCaptchaGuard.EnsureProductionKeys(Config("the-site-key", "the-site-secret"), new Env("Production"));

    [Theory]
    [InlineData("Development")]
    [InlineData("E2E")]
    public void Tests_may_use_the_test_keys(string environment) =>
        ReCaptchaGuard.EnsureProductionKeys(Config(ReCaptchaGuard.TestSiteKey, ReCaptchaGuard.TestSecretKey), new Env(environment));
}
