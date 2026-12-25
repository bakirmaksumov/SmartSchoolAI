import { defineConfig, devices } from "@playwright/test";
import { resolve } from "node:path";

// Two ways to run:
//  - `npm test` (default): starts the app from a fresh build on an isolated E2E database,
//    plus a second instance of it wired to the mock AI for the "display" project.
//  - Container mode (E2E_BASE_URL set): only the "display" project runs, against an app that is
//    already running, e.g. the Docker container in CI. Only the mock AI is started here.
const externalBaseUrl = process.env.E2E_BASE_URL;
const e2eDatabase = process.env.E2E_DB_PATH;
const buildDirectory = process.env.E2E_BUILD_DIR;

if (!externalBaseUrl && (!e2eDatabase || !buildDirectory)) {
  throw new Error("E2E setup is missing. Run the suite with `npm test`.");
}

const baseURL = "http://127.0.0.1:5197";
const mockAiPort = Number(process.env.E2E_MOCK_AI_PORT ?? 5199);
const mockAiHost = process.env.E2E_MOCK_AI_HOST ?? "127.0.0.1";
const mockAiUrl = `http://127.0.0.1:${mockAiPort}`;
const displayBaseURL = externalBaseUrl ?? "http://127.0.0.1:5198";
// The student journeys (*.journey.spec.ts) sign in through the ordinary login form WITH its reCAPTCHA v3, so they get
// an instance of their own whose siteverify is the mock's stand-in (Google has no v3 test keys; Production refuses a
// VerifyUrl other than Google's, see ReCaptchaGuard), the browser's grecaptcha a stub (helpers.ts), and the mock AI. E2E_JOURNEY_BASE_URL points them at a container configured the same way
// (compose.e2e-journey.yml).
const journeyBaseURL = process.env.E2E_JOURNEY_BASE_URL ?? "http://127.0.0.1:5196";
const recaptchaTestKeys = {
  ReCaptcha__SiteKey: "e2e-recaptcha-site-key",
  ReCaptcha__SecretKey: "e2e-recaptcha-secret",
  ReCaptcha__VerifyUrl: `${mockAiUrl}/recaptcha/siteverify`
};

const repositoryDirectory = resolve(process.cwd(), "..");
const applicationAssembly = buildDirectory
  ? resolve(buildDirectory, "app", "Debug", "net8.0", "SmartSchoolAI.dll")
  : "";

const logs = process.env.E2E_SERVER_LOG ? "pipe" : "ignore";

// The application under test. `extraEnv` points the second instance at the mock AI.
function appServer(url: string, extraEnv: Record<string, string>) {
  return {
    command: `dotnet "${applicationAssembly}"`,
    cwd: repositoryDirectory,
    url,
    reuseExistingServer: false,
    // Set E2E_SERVER_LOG=1 to print the application's console log (useful for AI import failures).
    stdout: logs as "pipe" | "ignore",
    stderr: logs as "pipe" | "ignore",
    timeout: 180_000,
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: "Development",
      DOTNET_ENVIRONMENT: "Development",
      ASPNETCORE_URLS: url,
      ConnectionStrings__Default: `Data Source=${e2eDatabase}`,
      ReCaptcha__SiteKey: "",
      ReCaptcha__SecretKey: "",
      OpenRouter__ApiKey: process.env.E2E_OPENROUTER_API_KEY ?? "",
      RateLimit__LoginPermitLimit: "1000",
      // The tests register their own teachers; the live site does not allow it (Auth:AllowTeacherSignup).
      Auth__AllowTeacherSignup: "true",
      // The AI limiter ends up keyed by IP (see Program.cs), so every test user shares one bucket.
      RateLimit__AiPermitLimit: "1000",
      // The tests import the syllabus themselves; no bundled editions (see SyllabusSeed).
      Syllabus__SeedOnStart: "false",
      ...extraEnv
    } as Record<string, string>
  };
}

const mockAi = {
  command: "node scripts/mock-ai.mjs",
  url: `${mockAiUrl}/health`,
  reuseExistingServer: false,
  stdout: logs as "pipe" | "ignore",
  stderr: logs as "pipe" | "ignore",
  timeout: 30_000,
  env: { ...process.env, E2E_MOCK_AI_PORT: String(mockAiPort), E2E_MOCK_AI_HOST: mockAiHost } as Record<string, string>
};

export default defineConfig({
  testDir: "./tests",
  fullyParallel: false,
  forbidOnly: Boolean(process.env.CI),
  retries: 0,
  workers: 1,
  timeout: 120_000,
  expect: { timeout: 10_000 },
  reporter: "list",
  use: {
    ...devices["Desktop Chrome"],
    baseURL,
    trace: "retain-on-failure",
    launchOptions: { slowMo: Number(process.env.PW_SLOWMO ?? 0) }
  },
  projects: [
    // Everything except the display tests runs against the normal instance (real AI when a key is present).
    { name: "default", testIgnore: /(display\.spec\.ts|system-[\w-]+\.spec\.ts|\.journey\.spec\.ts)$/ },
    // The whole-system checks (access matrix, page crawl, cross-role journey) use the seeded accounts and never call
    // the AI. They run on the normal instance, or on the container when E2E_BASE_URL is set.
    { name: "system", testMatch: /system-[\w-]+\.spec\.ts$/, use: { baseURL: externalBaseUrl ?? baseURL } },
    // The tutor/OCR display tests run against an instance whose AI provider is the deterministic mock,
    // whatever E2E_AI is, so they never depend on a live provider.
    { name: "display", testMatch: /display\.spec\.ts$/, use: { baseURL: displayBaseURL } },
    // Whole student journeys through the real login form (reCAPTCHA v3 against the mock's siteverify) with the mock AI.
    { name: "journey", testMatch: /\.journey\.spec\.ts$/, use: { baseURL: journeyBaseURL } }
  ],
  webServer: externalBaseUrl
    ? [mockAi]
    : [
        appServer(baseURL, {}),
        appServer(displayBaseURL, {
          OpenRouter__ApiKey: "e2e-mock-key",
          OpenRouter__BaseUrl: mockAiUrl
        }),
        // E2E_JOURNEY_REAL_AI=1: the journey instance talks to the real AI with E2E_OPENROUTER_API_KEY (paid).
        appServer(journeyBaseURL, process.env.E2E_JOURNEY_REAL_AI
          ? { OpenRouter__ApiKey: process.env.E2E_OPENROUTER_API_KEY ?? "", ...recaptchaTestKeys }
          : { OpenRouter__ApiKey: "e2e-mock-key", OpenRouter__BaseUrl: mockAiUrl, ...recaptchaTestKeys }),
        mockAi
      ]
});
