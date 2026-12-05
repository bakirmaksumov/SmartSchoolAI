namespace SmartSchoolAI.Services;

/// <summary>
/// Google's published reCAPTCHA v2 test keys pass every check, so the browser tests can sign in through the ordinary
/// login form (the widget, the token and the server's siteverify call all run). They must never reach a real site:
/// in Production the application refuses to start with them.
/// </summary>
public static class ReCaptchaGuard
{
    /// <summary>Google's documented test keys ("I'm not a robot" always passes; the widget says it is for testing).</summary>
    public const string TestSiteKey   = "6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI";
    public const string TestSecretKey = "6LeIxAcTAAAAAGG-vFI1TnRWxMZNFuojJ4WifJWe";

    /// <summary>Throws when a Production configuration carries a test key.</summary>
    public static void EnsureProductionKeys(IConfiguration config, IHostEnvironment env)
    {
        if (!env.IsProduction()) return;
        var site = config["ReCaptcha:SiteKey"]?.Trim();
        var secret = config["ReCaptcha:SecretKey"]?.Trim();
        if (site == TestSiteKey || secret == TestSecretKey)
            throw new InvalidOperationException(
                "ReCaptcha is configured with Google's test keys, which accept every visitor. They are for automated tests only; " +
                "set the site's own ReCaptcha:SiteKey and ReCaptcha:SecretKey for Production.");
    }
}
