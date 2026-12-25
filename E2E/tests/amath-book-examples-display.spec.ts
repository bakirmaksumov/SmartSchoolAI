import { expect, test, type Browser, type Page } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { resolve } from "node:path";
import { signIn, unique } from "./helpers";

// The coursebook's worked examples inside the Math materials chapters (Data/AMath/<book>/examples), in the browser:
//  * a section with worked examples in the book gets a slide "Worked examples from the coursebook" after its own
//    worked example; every example of the book is on the slide of its section, in order;
//  * each example is the book's box: the question, then the answer behind "Answer", the notes beside their lines,
//    tables and cropped figures; all of it typeset, no KaTeX error, nothing wider than the screen;
//  * one example at a time (its number, Previous / Next); en, uz and ru; light, dark and phone, with screenshots.
test.describe.configure({ mode: "serial" });

const shots = process.env.E2E_SHOT_DIR;
const password = "Book-Examples-123";
const stamp = unique("we").replace(/\s/g, "");
const email = `${stamp}.teacher@example.test`;
let browserRef: Browser;

// The chapters with the book's worked examples, and how many examples each section shows.
const chapters: Record<string, { url: string; sections: Record<string, string[]> }> = {
  "ps1-variation": {
    url: "/AMath/ps1/Variation",
    sections: {
      "3.1": ["3.1"],
      "3.2": ["3.2", "3.3", "3.4", "3.5"],
      "3.3": ["3.6", "3.7", "3.8", "3.9", "3.10", "3.11", "3.12", "3.13", "3.14", "3.15"],
    },
  },
  "ps2-hypothesis-testing": {
    url: "/AMath/ps2/HypothesisTesting",
    sections: { "1.1": ["1.1", "1.2", "1.3", "1.4", "1.5"], "1.2": ["1.6"], "1.3": ["1.7", "1.8"] },
  },
  "ps2-poisson": {
    url: "/AMath/ps2/PoissonDistribution",
    sections: { "2.1": ["2.1", "2.2"], "2.2": ["2.3", "2.4"], "2.3": ["2.5"], "2.4": ["2.6"], "2.5": ["2.7", "2.8"] },
  },
  "ps2-linear-combinations": {
    url: "/AMath/ps2/LinearCombinations",
    sections: { "3.1": ["3.1", "3.2", "3.3"], "3.2": ["3.4", "3.5"], "3.3": ["3.6", "3.7", "3.8", "3.9"], "3.4": ["3.10", "3.11"] },
  },
  "ps2-continuous-random-variables": {
    url: "/AMath/ps2/ContinuousRandomVariables",
    sections: { "4.1": ["4.1", "4.2"], "4.2": ["4.3", "4.4", "4.5"], "4.3": ["4.6", "4.7"] },
  },
  "ps2-sampling": {
    url: "/AMath/ps2/Sampling",
    sections: { "5.2": ["5.1", "5.2", "5.3", "5.4", "5.5", "5.6"] },
  },
  "ps2-estimation": {
    url: "/AMath/ps2/Estimation",
    sections: { "6.1": ["6.1", "6.2"], "6.2": ["6.3", "6.4", "6.5"], "6.3": ["6.6", "6.7", "6.8"], "6.4": ["6.9", "6.10"] },
  },
};

async function shot(page: Page, file: string, fullPage = true): Promise<void> {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.waitForTimeout(300);
  await page.screenshot({ path: resolve(shots, `${file}.png`), fullPage });
}
async function language(page: Page, lang: string, returnUrl: string): Promise<void> {
  await page.goto(`/Language/Choose?lang=${lang}&returnUrl=${encodeURIComponent(returnUrl)}`);
  await expect(page.locator("html")).toHaveAttribute("lang", lang);
}
const overflow = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
/** The elements that reach past the right edge of the screen, to say what is too wide. */
const tooWide = (page: Page) => page.evaluate(() => [...document.querySelectorAll("body *")]
  .filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth + 1 && e.getClientRects().length)
  .slice(0, 3).map(e => `${e.tagName.toLowerCase()}.${[...e.classList].join(".")} ${Math.round(e.getBoundingClientRect().right)} in ${e.closest("[id]")?.id} ${e.closest(".am-we-note,.am-we-work,.am-we-q,.am-we-text")?.className ?? ""} «${(e.closest(".am-we-note,.am-we-work,.am-we-q")?.textContent ?? "").slice(0, 80)}»`).join(", "));
/** The slide number of a slide key ("s3-2-book"), from the page's configuration. */
const slideOf = (page: Page, key: string) => page.evaluate(k => {
  const config = JSON.parse(document.getElementById("amath-config")!.textContent!);
  return (config.slides as { number: number; key: string }[]).find(s => s.key === k)?.number ?? 0;
}, key);
function watch(page: Page, found: string[]): void {
  page.on("pageerror", e => found.push(e.message));
  page.on("console", m => { if (m.type() === "error") found.push(m.text()); });
}

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  const page = await (await browser.newContext()).newPage();
  await page.goto("/Auth/Register");
  await page.locator('input[name="fullName"]').fill("Book Examples Teacher");
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await signIn(page, email, password);
  await page.context().close();
});

// One test per chapter, so each has its own time: every example is opened and photographed.
for (const [key, chapter] of Object.entries(chapters)) test(`${key}: each section shows the book's worked examples as printed, the answer behind Answer`, async () => {
  test.setTimeout(300_000);
  const page = await (await browserRef.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  const found: string[] = [];
  watch(page, found);
  await signIn(page, email, password);
  await language(page, "en", "/AMath");
  {
    await page.goto(chapter.url + "#s-1");
    await expect(page.locator("#case h1")).not.toBeEmpty();
    for (const [section, ids] of Object.entries(chapter.sections)) {
      const sid = section.replace(".", "-");
      const n = await slideOf(page, `s${sid}-book`);
      expect(n, `${key} ${section}: no coursebook slide`).toBeGreaterThan(0);
      expect(n, `${key} ${section}: after the section's own worked example`).toBe(await slideOf(page, `s${sid}-worked`) + 1);
      await page.goto(`${chapter.url}#s-${n}`);
      await expect(page.locator("#case .kicker")).toContainText("Worked examples from the coursebook");
      // One example at a time: the numbers to pick from (when there are several), the first one shown.
      await expect(page.locator("#case .am-we-chip")).toHaveText(ids.length > 1 ? ids : []);
      for (const [i, id] of ids.entries()) {
        if (i > 0) await page.locator("#case .am-we-nav button", { hasText: "Next example" }).click();
        await expect(page.locator("#case .am-we")).toHaveCount(1);
        await expect(page.locator("#case .am-we-tab")).toHaveText(`Worked example ${id}`);
        if (ids.length > 1) await expect(page.locator("#case .am-we-chip[aria-pressed=true]")).toHaveText(id);
        // Typeset (the question may have no formula: the first one can be in the closed answer), nothing left as $…$.
        await expect(page.locator("#case .am-we .katex").first()).toBeAttached();
        await expect(page.locator("#case .katex-error")).toHaveCount(0);
        const leftover = await page.locator("#case .am-we").evaluateAll(els => els.flatMap(e => {
          const c = e.cloneNode(true) as HTMLElement;             // the text outside the typeset formulas
          c.querySelectorAll(".katex").forEach(k => k.remove());
          return (c.textContent ?? "").match(/\$[^$]{0,60}\$?/g) ?? [];
        }));
        expect(leftover, `${key} ${id}: $…$ not typeset`).toEqual([]);
        // The answer starts closed and opens with Answer.
        await expect(page.locator("#case details.am-we-answer")).not.toHaveAttribute("open");
        await page.locator("#case details.am-we-answer > summary").click();
        await expect(page.locator("#case .am-we-work").first()).toBeVisible();
        await expect(page.locator("#case .am-we .katex").first()).toBeVisible();
        for (const img of await page.locator("#case img.am-we-figure").all()) {
          await img.scrollIntoViewIfNeeded();
          expect(await img.evaluate((im: HTMLImageElement) => im.complete && im.naturalWidth > 0), await img.getAttribute("src") ?? "").toBe(true);
        }
        expect(await overflow(page), `${key} ${id}`).toBeLessThanOrEqual(1);
        await shot(page, `book-examples-${key}-${id.replace(".", "-")}-en`);
      }
      if (ids.length > 1) await expect(page.locator("#case .am-we-nav button", { hasText: "Next example" })).toBeHidden();
    }
  }
  expect(found).toEqual([]);
  await page.context().close();
});

test("worked example 3.12 as printed: the totals, the answer 56.16 and the note beside the first line", async () => {
  const page = await (await browserRef.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  const found: string[] = [];
  watch(page, found);
  await signIn(page, email, password);
  await language(page, "en", "/AMath");
  // Worked example 3.12 as printed: the totals, the answer 56.16 and the note beside the first line.
  await page.goto(chapters["ps1-variation"].url + "#s-1");
  await expect(page.locator("#case h1")).not.toBeEmpty();
  await page.goto(`${chapters["ps1-variation"].url}#s-${await slideOf(page, "s3-3-book")}`);
  await page.locator("#case .am-we-chip", { hasText: /^3\.12$/ }).click();
  const ex = page.locator("#we-3-12");
  await expect(ex).toContainText("Eight values of");
  await ex.locator("summary").click();
  // The note is beside the first line of working (same top), and the last line is the result.
  const [work, note] = [ex.locator(".am-we-work").first(), ex.locator(".am-we-note").first()];
  await expect(note).toContainText("We find the totals");
  expect(Math.abs((await work.boundingBox())!.y - (await note.boundingBox())!.y)).toBeLessThan(12);
  expect((await note.boundingBox())!.x).toBeGreaterThan((await work.boundingBox())!.x + 200);
  await expect(ex.locator(".am-we-work").last()).toContainText("56.16");
  expect(found).toEqual([]);
  await page.context().close();
});

// Sections opened in uz and ru: the slide, how many examples it has, English sentences of its first example.
const samples = [
  { chapter: "ps1-variation", slide: "s3-3-book", chips: 10, english: ["For the set of five numbers", "We subtract the square"] },
  { chapter: "ps2-hypothesis-testing", slide: "s1-1-book", chips: 5, english: ["Experience has shown", "Define a random variable", "There is insufficient evidence"] },
  { chapter: "ps2-estimation", slide: "s6-2-book", chips: 3, english: ["The masses of cucumbers", "First set up the test", "One-tailed test"] },
];

test("in uz and ru, light, dark and on a phone", async () => {
  test.setTimeout(600_000);
  const modes = [
    { name: "1440-light", viewport: { width: 1440, height: 900 }, colorScheme: "light" as const },
    { name: "1440-dark", viewport: { width: 1440, height: 900 }, colorScheme: "dark" as const },
    { name: "390-light", viewport: { width: 390, height: 844 }, colorScheme: "light" as const },
  ];
  for (const mode of modes) {
    const page = await (await browserRef.newContext({ viewport: mode.viewport, colorScheme: mode.colorScheme })).newPage();
    const found: string[] = [];
    watch(page, found);
    await signIn(page, email, password);
    for (const lang of ["uz", "ru"]) {
      await language(page, lang, "/AMath");
      for (const t of samples) {
        const url = chapters[t.chapter].url;
        await page.goto(url + "#s-1");
        await page.goto(`${url}#s-${await slideOf(page, t.slide)}`);
        await expect(page.locator("#case .am-we-chip")).toHaveCount(t.chips);
        await expect(page.locator("#case .am-we")).toHaveCount(1);
        await page.locator("#case details.am-we-answer > summary").click();
        // The book's text in the language: no English sentence of the first example left.
        for (const english of t.english) await expect(page.locator("#case .am-we")).not.toContainText(english);
        await expect(page.locator("#case .katex-error")).toHaveCount(0);
        expect(await overflow(page), `${t.chapter} ${mode.name} ${lang}: ${await tooWide(page)}`).toBeLessThanOrEqual(1);
        await shot(page, `book-examples-${t.chapter}-${t.slide}-${lang}-${mode.name}`);
      }
    }
    expect(found, mode.name).toEqual([]);
    await page.context().close();
  }
});
