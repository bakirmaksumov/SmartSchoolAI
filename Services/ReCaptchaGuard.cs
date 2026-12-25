namespace SmartSchoolAI.Services;

/// <summary>
/// The browser tests sign in through the ordinary login form with a stand-in for Google's siteverify
/// (ReCaptcha:VerifyUrl), and older test set-ups used Google's published v2 test keys. Both accept every visitor, so
/// they must never reach a real site: in Production the application refuses to start with them.
/// </summary>
public static class ReCaptchaGuard
{
    /// <summary>Google's documented v2 test keys (every check passes).</summary>
    public const string TestSiteKey   = "6LeIxAcTAAAAAJcZVRqyHh71UMIEGNQ_MXjiZKhI";
    public const string TestSecretKey = "6LeIxAcTAAAAAGG-vFI1TnRWxMZNFuojJ4WifJWe";

    /// <summary>Throws when a Production configuration carries a test key or verifies tokens anywhere but at Google.</summary>
    public static void EnsureProductionKeys(IConfiguration config, IHostEnvironment env)
    {
        if (!env.IsProduction()) return;
        var site = config["ReCaptcha:SiteKey"]?.Trim();
        var secret = config["ReCaptcha:SecretKey"]?.Trim();
        if (site == TestSiteKey || secret == TestSecretKey)
            throw new InvalidOperationException(
                "ReCaptcha is configured with Google's test keys, which accept every visitor. They are for automated tests only; " +
                "set the site's own ReCaptcha:SiteKey and ReCaptcha:SecretKey for Production.");
        var verify = config["ReCaptcha:VerifyUrl"]?.Trim();
        if (!string.IsNullOrEmpty(verify) && verify != ReCaptchaService.GoogleVerifyUrl)
            throw new InvalidOperationException(
                "ReCaptcha:VerifyUrl points away from Google's siteverify. It is for automated tests only; remove it for Production.");
    }
}
