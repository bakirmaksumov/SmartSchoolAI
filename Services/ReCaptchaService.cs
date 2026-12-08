using System.Globalization;
using System.Text.Json;

namespace SmartSchoolAI.Services;

/// <summary>
/// Google reCAPTCHA v3 on the login form: no box to tick. The page asks Google for a token when "Sign in" is pressed
/// (action "login"); the server sends it to siteverify, which answers with a score from 0.0 (a bot) to 1.0 (a person).
/// The sign-in goes on when the token is valid, was made for "login" and the score reaches ReCaptcha:MinScore (0.5).
/// </summary>
public class ReCaptchaService
{
    public const string LoginAction = "login";
    public const string GoogleVerifyUrl = "https://www.google.com/recaptcha/api/siteverify";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<ReCaptchaService> _logger;

    public ReCaptchaService(
        IHttpClientFactory httpClientFactory, IConfiguration config, ILogger<ReCaptchaService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
        _logger = logger;
    }

    /// <summary>The v3 site key the page asks Google with. Empty until configured.</summary>
    public string SiteKey => _config["ReCaptcha:SiteKey"] ?? "";

    /// <summary>
    /// When no secret key is configured, verification is skipped (returns true) so local/dev environments keep working
    /// before the keys are registered with Google.
    /// </summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_config["ReCaptcha:SecretKey"]);

    /// <summary>The lowest score accepted (0.0 … 1.0; Google suggests 0.5).</summary>
    public double MinScore => double.TryParse(_config["ReCaptcha:MinScore"], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0.5;

    /// <summary>Google's siteverify; the browser tests point it at their stand-in (refused in Production, see ReCaptchaGuard).</summary>
    public string VerifyUrl => string.IsNullOrWhiteSpace(_config["ReCaptcha:VerifyUrl"]) ? GoogleVerifyUrl : _config["ReCaptcha:VerifyUrl"]!;

    public async Task<bool> VerifyAsync(string? token, string? remoteIp, string expectedAction = LoginAction)
    {
        if (!IsConfigured)
            return true;

        if (string.IsNullOrWhiteSpace(token))
            return false;

        var form = new Dictionary<string, string>
        {
            ["secret"]   = _config["ReCaptcha:SecretKey"]!,
            ["response"] = token
        };
        if (!string.IsNullOrWhiteSpace(remoteIp))
            form["remoteip"] = remoteIp;

        try
        {
            var response = await _httpClientFactory.CreateClient().PostAsync(VerifyUrl, new FormUrlEncodedContent(form));
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;
            var score = root.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 0;
            var passed = success && action == expectedAction && score >= MinScore;
            if (!passed)
                _logger.LogInformation("reCAPTCHA refused a sign-in: success {Success}, action {Action}, score {Score} (min {Min}).",
                    success, action, score, MinScore);
            return passed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "reCAPTCHA verification request failed.");
            return false;
        }
    }
}
