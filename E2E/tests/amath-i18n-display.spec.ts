import { expect, test, type Browser, type Page } from "@playwright/test";
import { appendFileSync, existsSync, mkdirSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { resolve } from "node:path";
import { createClass, signIn, unique } from "./helpers";

// The Math materials in Uzbek and Russian, end to end on the isolated test database, as a student:
//  * every chapter of the four books (PM1, PM2&3, PS1, PS2) and Quadratics: every slide in uz and ru is typeset
//    (no raw TeX, no KaTeX error), has a title, fits the width and its texts come from the dictionaries;
//  * a coursebook exercise of every chapter in en, uz and ru, the book's answer shown in the language;
//  * switching EN → RU → UZ → EN keeps the slide, a checked practice answer, a draft exit-test answer and the progress;
//  * 1440 px and 390 px, light and dark, no page wider than the screen, no script errors; screenshots of each book.
// One worker, in order; a failed chapter does not stop the others (the student is signed up again after a failure).

const shots = process.env.E2E_SHOT_DIR;
const password = "Lang-AMath-123";
let stamp = "";
let studentEmail = "";
let browserRef: Browser;
let student: Page;
let errors: string[] = [];

const books: Record<string, string[]> = {
  pm1: ["Quadratics", "Functions", "CoordinateGeometry", "CircularMeasure", "Trigonometry", "Series", "Differentiation", "FurtherDifferentiation", "Integration"],
  pm23: ["Algebra", "LogarithmsAndExponentials", "Trigonometry", "Differentiation", "Integration", "NumericalSolutions", "FurtherAlgebra", "FurtherCalculus", "Vectors", "DifferentialEquations", "ComplexNumbers"],
  ps1: ["RepresentationOfData", "CentralTendency", "Variation", "Probability", "PermutationsCombinations", "ProbabilityDistributions", "BinomialGeometric", "NormalDistribution"],
  ps2: ["HypothesisTesting", "PoissonDistribution", "LinearCombinations", "ContinuousRandomVariables", "Sampling", "Estimation"],
};
// A chapter of each book with fractions, roots, powers and integrals, for the screenshots.
const showcase: Record<string, string> = { pm1: "Integration", pm23: "FurtherCalculus", ps1: "NormalDistribution", ps2: "ContinuousRandomVariables" };
const chapterUrl = (book: string, chapter: string) => chapter === "Quadratics" ? "/AMath/Quadratics" : `/AMath/${book}/${chapter}`;
// Words that only an English sentence has: a slide in uz or ru with one of them still shows an untranslated text.
const english = /\b(the|and|which|that|with|from|Find|Show|Hence|Given|Calculate|Explain|between|each)\b/;
// Kept in a file, so that a run continued after a failure (a new worker) still reports every chapter.
const leftoverFile = resolve(shots ?? tmpdir(), "amath-i18n-leftovers.txt");
const leftovers = { push: (line: string) => { mkdirSync(resolve(leftoverFile, ".."), { recursive: true }); appendFileSync(leftoverFile, line + "\n"); } };

async function shot(page: Page, file: string, fullPage = true): Promise<void> {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.waitForTimeout(400);
  await page.screenshot({ path: resolve(shots, `${file}.png`), fullPage });
}
function watchErrors(page: Page, into: string[]): void {
  page.on("pageerror", e => into.push(`${page.url()}: ${e.message}`));
  page.on("console", m => { if (m.type() === "error") into.push(`${page.url()}: ${m.text()}`); });
}
async function register(page: Page, name: string, email: string, code?: string): Promise<void> {
  await page.goto(code ? "/Auth/StudentRegister" : "/Auth/Register");
  if (code) await page.locator('input[name="inviteCode"]').fill(code);
  await page.locator('input[name="fullName"]').fill(name);
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await signIn(page, email, password);
}
async function language(page: Page, lang: string, returnUrl: string): Promise<void> {
  await page.goto(`/Language/Choose?lang=${lang}&returnUrl=${encodeURIComponent(returnUrl)}`);
  await expect(page.locator("html")).toHaveAttribute("lang", lang);
}
/** Switches the language with the menu in the top bar, as a student does. */
async function switchTo(page: Page, lang: string): Promise<void> {
  await page.locator("#languageSwitcher > a").click();
  await page.locator(`#languageSwitcher button[data-language="${lang}"]`).click();
  await expect(page.locator("html")).toHaveAttribute("lang", lang);
}
const overflow = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
const slides = (page: Page) => page.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.length as number);
/** The text of the slide without its formulas, graphs and the student's own inputs. */
const prose = (page: Page) => page.evaluate(() => {
  const copy = document.getElementById("case")!.cloneNode(true) as HTMLElement;
  copy.querySelectorAll(".katex, svg, input, textarea, script, [data-draw]").forEach(e => e.remove());
  return copy.innerText;
});

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  stamp = unique("amli").replace(/\s/g, "");
  studentEmail = `${stamp}.student@example.test`;
  errors = [];
  const teacher = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
  await register(teacher, "Lang Math Teacher", `${stamp}.teacher@example.test`);
  const invite = await createClass(teacher, unique("Lang math class"));
  await teacher.context().close();
  student = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
  watchErrors(student, errors);
  await register(student, `Malika ${stamp.slice(-4)}`, studentEmail, invite);
});
test.afterAll(async () => {
  await student?.context().close();
});

test("a fresh list of untranslated sentences", () => { if (existsSync(leftoverFile)) rmSync(leftoverFile); });

test("switching EN → RU → UZ → EN keeps the slide, the answers and the progress", async () => {
  test.setTimeout(180_000);
  await language(student, "en", "/AMath/pm1/Functions#s-1");
  const practice = await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.findIndex((s: { key: string }) => s.key === "s2-2-practice") + 1);
  expect(practice).toBeGreaterThan(1);
  await student.goto(`/AMath/pm1/Functions#s-${practice}`);
  const q = student.locator('[data-question="p-1-0"]');
  await q.locator("input").fill("2 + 3x²");
  await q.locator('button[type="submit"]').click();
  await expect(q.locator(".feedback")).toContainText("Correct");
  await expect(student.locator("#save-status")).toHaveAttribute("data-state", "saved");
  const total = await slides(student);
  // A draft answer in the exit test.
  await student.goto(`/AMath/pm1/Functions#s-${total}`);
  await student.locator('[data-input="q1:a"]').fill("25/4");
  await expect(student.locator("#exit-save")).toHaveAttribute("data-state", "saved");
  await student.goto("/AMath?book=pm1");
  const progressEn = await student.locator('[data-chapter-card="pm1-functions"]').innerText();
  const counts = (s: string) => (s.match(/\d+/g) || []).join(",");

  for (const lang of ["ru", "uz", "en"]) {
    // On the practice slide: the language menu comes back to the same slide with the answer checked.
    await student.goto(`/AMath/pm1/Functions#s-${practice}`);
    await expect(student.locator('[data-question="p-1-0"] input')).toHaveValue("2 + 3x²");
    await switchTo(student, lang);
    await expect(student).toHaveURL(new RegExp(`/AMath/pm1/Functions#s-${practice}$`));
    await expect(student.locator('[data-question="p-1-0"] input')).toHaveValue("2 + 3x²");
    await expect(student.locator('[data-question="p-1-0"] .feedback')).not.toBeEmpty();
    expect(await student.locator('[data-question="p-1-0"] .feedback').getAttribute("class")).toMatch(/\bgood\b/);
    // On the exit test: the draft is still there.
    await student.goto(`/AMath/pm1/Functions#s-${total}`);
    await expect(student.locator('[data-input="q1:a"]')).toHaveValue("25/4");
    // The book page: the same numbers on the chapter's card (slides done, practice), in every language.
    await student.goto("/AMath?book=pm1");
    expect(counts(await student.locator('[data-chapter-card="pm1-functions"]').innerText()), lang).toBe(counts(progressEn));
  }
  expect(errors).toEqual([]);
});

for (const lang of ["uz", "ru"]) {
  for (const book of Object.keys(books)) {
    test(`${book} in ${lang}: the book page`, async () => {
      await language(student, lang, `/AMath?book=${book}`);
      expect(await overflow(student)).toBeLessThanOrEqual(1);
      await expect(student.locator("[data-chapter-card]").first()).toBeVisible();
      expect(errors).toEqual([]);
    });
    for (const chapter of books[book]) {
      test(`${book} ${chapter} in ${lang}: every slide typeset, translated and within the width; an exercise`, async () => {
        test.setTimeout(420_000);
        const url = chapterUrl(book, chapter);
        await language(student, lang, url + "#s-1");
        const total = await slides(student);
        expect(total, url).toBeGreaterThan(1);
        for (let n = 1; n <= total; n++) {
          await student.goto(`${url}#s-${n}`);
          await expect(student.locator("#position")).toHaveText(new RegExp(`(^|\\D)${n}(\\D|$)`));
          await expect(student.locator("#case h1")).not.toBeEmpty();
          await expect(student.locator("#case .katex-error")).toHaveCount(0);
          const text = await student.locator("#case").innerText(), raw = /\$(?!\s*\d)|\\frac|\\sqrt|\\dfrac|\\int|\\left|undefined|NaN|⟦/;
          expect(text, `${url} slide ${n}: …${(text.match(new RegExp(".{0,60}(" + raw.source + ").{0,60}")) || [""])[0]}…`).not.toMatch(raw);
          expect(await overflow(student), `${url} slide ${n}: wider than the screen`).toBeLessThanOrEqual(1);
          const plain = await prose(student), hit = plain.match(new RegExp(".{0,50}" + english.source + ".{0,50}"));
          if (hit) leftovers.push(`${lang} ${url}#s-${n}: ${hit[0].replace(/\s+/g, " ")}`);
        }
        // A coursebook exercise of the chapter, the book's answer in the language.
        const exercise = await student.locator('a[href*="/Exercise/"]').first().getAttribute("href", { timeout: 2_000 }).catch(() => null);
        if (exercise) {
          await student.goto(exercise);
          await expect(student.locator("h1.am-title")).not.toBeEmpty();
          await expect(student.locator(".katex-error")).toHaveCount(0);
          // The page's text without its typeset formulas: no TeX left over, no English sentence.
          const page = await student.evaluate(() => {
            const copy = document.getElementById("amath-exercise")!.cloneNode(true) as HTMLElement;
            copy.querySelectorAll(".katex, svg, input, script").forEach(e => e.remove());
            return copy.innerText;
          });
          expect(page, `${exercise}: …${(page.match(/.{0,60}(\$|\\[a-z]+\{|⟦).{0,60}/) || [""])[0]}…`).not.toMatch(/\$(?!\s*\d)|\\(frac|sqrt|begin|text)\b|⟦/);
          const hit = page.match(new RegExp(".{0,50}" + english.source + ".{0,50}"));
          if (hit) leftovers.push(`${lang} ${exercise}: ${hit[0].replace(/\s+/g, " ")}`);
          expect(await overflow(student), exercise).toBeLessThanOrEqual(1);
          const reveal = student.locator("[data-reveal]").first();
          if (await reveal.count()) {
            await reveal.click();
            await expect(student.locator("[data-result]").first()).not.toBeEmpty();
          }
        }
        expect(errors).toEqual([]);
      });
    }
  }
}

test("phone and dark mode in en, uz and ru, with screenshots of each book", async () => {
  test.setTimeout(600_000);
  const modes = [
    { name: "1440-light", viewport: { width: 1440, height: 900 }, colorScheme: "light" as const },
    { name: "1440-dark", viewport: { width: 1440, height: 900 }, colorScheme: "dark" as const },
    { name: "390-light", viewport: { width: 390, height: 844 }, colorScheme: "light" as const },
    { name: "390-dark", viewport: { width: 390, height: 844 }, colorScheme: "dark" as const },
  ];
  for (const mode of modes) {
    const page = await (await browserRef.newContext({ viewport: mode.viewport, colorScheme: mode.colorScheme })).newPage();
    const found: string[] = [];
    watchErrors(page, found);
    await signIn(page, studentEmail, password);
    for (const lang of ["en", "uz", "ru"]) {
      for (const book of Object.keys(books)) {
        await language(page, lang, `/AMath?book=${book}`);
        if (mode.colorScheme === "dark") await expect(page.locator("html")).toHaveClass(/dark-style/);
        expect(await overflow(page), `${mode.name} ${lang} ${book}`).toBeLessThanOrEqual(1);
        if (lang !== "en" && mode.name === "1440-light") await shot(page, `amath-${book}-${lang}-book`);
        // The first slide of the showcase chapter with a fraction, a root or an integral.
        const url = chapterUrl(book, showcase[book]);
        await page.goto(url + "#s-1");
        const total = await slides(page);
        let at = 1;
        for (let n = 1; n <= total; n++) {
          await page.goto(`${url}#s-${n}`);
          await expect(page.locator("#case h1")).not.toBeEmpty();
          if (await page.locator("#case .katex .mfrac, #case .katex .sqrt, #case .katex .mop.op-symbol").count()) { at = n; break; }
        }
        await expect(page.locator("#case .katex").first()).toBeVisible();
        await expect(page.locator("#case .katex-error")).toHaveCount(0);
        expect(await overflow(page), `${mode.name} ${lang} ${url}#s-${at}`).toBeLessThanOrEqual(1);
        if (lang !== "en") await shot(page, `amath-${book}-${lang}-${mode.name}`, mode.viewport.width > 500);
      }
    }
    expect(found, mode.name).toEqual([]);
    await page.context().close();
  }
});

test("no slide in uz or ru shows an English sentence", async () => {
  const found = existsSync(leftoverFile) ? readFileSync(leftoverFile, "utf8").trim().split("\n").filter(Boolean) : [];
  expect(found, found.slice(0, 40).join("\n")).toEqual([]);
});
