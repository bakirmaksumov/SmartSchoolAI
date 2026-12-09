import { expect, test, type Browser, type Page } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { resolve } from "node:path";
import { createClass, signIn, unique } from "./helpers";

// Cambridge Mathematics 9709 (A* Math), end to end on the isolated test database:
//  * the course page: two groups, four books, every chapter of each book in its printed order, ready or in preparation;
//  * the Functions chapter on the shared lesson engine: slides, true graphs, practice checked in the page;
//  * its exit test: a typed answer and a sketch of a transformed graph over the question's figure (keyboard and mouse,
//    undo and redo), the draft restored after a reload, handed in as "Submitted · Needs review";
//  * the teacher marks the sketch, seeing the figure and the student's drawing together; the student then sees the result;
//  * the teacher's preview: the drawing tool works, nothing is saved; a phone; the old Quadratics address.
test.describe.configure({ mode: "serial" });

const shots = process.env.E2E_SHOT_DIR;
const password = "Course-Pass-123";
const stamp = unique("c9709").replace(/\s/g, "");
const studentEmail = `${stamp}.student@example.test`;
let browserRef: Browser;
let teacher: Page;
let student: Page;
let invite = "";
let exitSlide = 0;

async function shot(page: Page, file: string, fullPage = true): Promise<void> {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.evaluate(() => window.scrollTo(0, 0));
  await page.waitForTimeout(500);
  await page.screenshot({ path: resolve(shots, `${file}.png`), fullPage });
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
function watchErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("console", m => { if (m.type() === "error") errors.push(m.text()); });
  return errors;
}
const editor = (p: Page) => p.locator('[data-draw="q2a:sketch"]');
const objectsDrawn = (p: Page) => editor(p).locator(".am-student > *:not(.am-s-pending)");

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
});
test.afterAll(async () => { for (const p of [teacher, student]) await p?.context().close(); });

test("the course page: two groups, four books, every chapter in the order of its book", async () => {
  test.setTimeout(120_000);
  await register(teacher, "Course Teacher", `${stamp}.teacher@example.test`);
  invite = await createClass(teacher, unique("9709 class"));
  student = await (await browserRef.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  await register(student, `Nodira ${stamp.slice(-4)}`, studentEmail, invite);

  // The menu has one item per book; each opens a page with that book only.
  await expect(student.locator('[data-menu="amath-pm1"] a')).toContainText("Pure Mathematics 1");
  await expect(student.locator('[data-menu="amath-ps1"] a')).toContainText("Probability and Statistics 1");
  await expect(student.locator('[data-menu="amath-pm23"] a')).toContainText("Pure Mathematics 2 & 3");
  await expect(student.locator('[data-menu="amath-ps2"] a')).toContainText("Probability and Statistics 2");
  // One "Math materials" group; its sub-items are the books. Closed elsewhere, open on any A* Math page.
  await expect(student.locator('[data-menu="amath"] > a')).toContainText("Math materials");
  await expect(student.locator('[data-menu="amath-ps2"] a')).toBeHidden();
  await student.locator('[data-menu="amath"] > a').click();
  await student.locator('[data-menu="amath-ps2"] a').click();
  await expect(student.locator('[data-menu="amath"]')).toHaveClass(/open/);
  await expect(student.locator("[data-book]")).toHaveCount(1);
  await expect(student.locator('[data-book="ps2"] [data-chapter-card]')).toHaveCount(6);
  await student.locator('[data-menu="amath-ps1"] a').click();
  await expect(student.locator("h1")).toHaveText("Probability & Statistics 1");
  await expect(student.locator("[data-book]")).toHaveCount(1);
  await expect(student.locator('[data-book="ps1"] [data-chapter-card]')).toHaveCount(8);
  await expect(student.locator('[data-menu="amath-ps1"]')).toHaveClass(/active/);
  await student.locator('[data-menu="amath-pm1"] a').click();
  await expect(student.locator("h1")).toHaveText("Pure Mathematics 1");
  await expect(student.locator("[data-book]")).toHaveCount(1);
  // The whole course (all four books) stays at /AMath.
  await student.goto("/AMath");
  await expect(student.locator("h1")).toHaveText("Cambridge Mathematics 9709");
  await expect(student.locator("[data-group]")).toHaveCount(2);
  await expect(student.locator('[data-group="pure"] [data-book]')).toHaveCount(2);
  await expect(student.locator('[data-group="stats"] [data-book]')).toHaveCount(2);
  const pm1 = student.locator('[data-book="pm1"] [data-chapter-card]');
  await expect(pm1).toHaveCount(9);
  expect(await pm1.locator(".fw-semibold").allInnerTexts()).toEqual([
    "Chapter 1 · Quadratics", "Chapter 2 · Functions", "Chapter 3 · Coordinate geometry", "Chapter 4 · Circular measure",
    "Chapter 5 · Trigonometry", "Chapter 6 · Series", "Chapter 7 · Differentiation", "Chapter 8 · Further differentiation", "Chapter 9 · Integration"]);
  await expect(student.locator('[data-book="pm23"] [data-chapter-card]')).toHaveCount(11);
  await expect(student.locator('[data-book="ps1"] [data-chapter-card]')).toHaveCount(8);
  await expect(student.locator('[data-book="ps2"] [data-chapter-card]')).toHaveCount(6);
  await expect(student.locator('[data-chapter-card="pm23-further-algebra"] [data-syllabus]')).toHaveText("3.1");
  await expect(student.locator('[data-chapter-card] [data-status="planned"]')).toHaveCount(0);
  await expect(student.locator('[data-chapter-card="ps2-estimation"] [data-start]')).toHaveText(/Start lesson/);
  await expect(student.locator('[data-chapter-card="pm1-functions"] [data-start]')).toHaveText(/Start lesson/);
  await shot(student, "course-catalog");
});

test("Functions: slides with true graphs, practice checked in the page, Back and Forward", async () => {
  const errors = watchErrors(student);
  await student.locator('[data-chapter-card="pm1-functions"] [data-start]').click();
  await expect(student).toHaveURL(/\/AMath\/pm1\/Functions#s-1$/);
  await expect(student.locator("#case h1")).toHaveText("Functions");
  exitSlide = await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.length);
  // Theory of 2.5 from the contents: the graph is drawn from its equations, with axes and labels.
  await student.locator('.am-body [data-contents] summary', { hasText: "2.5" }).click();
  await student.locator('.am-body [data-contents] a', { hasText: "Theory" }).filter({ visible: true }).last().click();
  await expect(student.locator("#case h1")).toHaveText("Transformations of functions");
  await expect(student.locator("#case svg.am-graph .am-curve")).toHaveCount(2);
  await expect(student.locator("#case svg.am-graph .am-axis")).toHaveCount(2);
  await expect(student.locator("#case .katex").first()).toBeVisible();                  // formulas typeset, not raw TeX
  expect(await student.locator("#case").innerText()).not.toContain("$");
  await shot(student, "course-functions-theory");
  // Practice of 2.2: a typed expression is checked as maths.
  await student.goto(`/AMath/pm1/Functions#s-${await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.findIndex((s: { key: string }) => s.key === "s2-2-practice") + 1)}`);
  const q = student.locator('[data-question="p-1-0"]');
  await q.locator("input").fill("2 + 3x²");
  await q.locator('button[type="submit"]').click();
  await expect(student.locator('[data-question="p-1-0"] .feedback')).toContainText("Correct");
  await expect(student.locator("#save-status")).toHaveAttribute("data-state", "saved");
  await student.locator("#next").click();
  await student.goBack();
  await expect(student.locator('[data-question="p-1-0"] .feedback')).toContainText("Correct");
  expect(errors).toEqual([]);
});

test("the exit test: a sketch over the question's figure by keyboard and mouse, undo and redo, restored after a reload", async () => {
  await student.goto(`/AMath/pm1/Functions#s-${exitSlide}`);
  await expect(student.locator("#case h1")).toHaveText("Exit test · Functions");
  await expect(student.locator("#case")).toContainText("End-of-chapter review exercise 2");
  // A typed part.
  await student.locator('[data-input="q1:a"]').fill("25/4");
  await student.locator('[data-input="q1:b"]').fill("9");
  await student.locator('[data-input="q1:c"]').fill("7/6");
  // The figure is there (the given curve) and no answer is shown.
  await expect(editor(student).locator(".am-curve")).toHaveCount(1);
  // Keyboard: the curve tool, three points, Finish.
  const svg = editor(student).locator("svg");
  await svg.focus();
  await student.keyboard.press("3");                                                     // tool 3 of this part's toolbar: Curve
  await expect(editor(student).locator('[data-tool="curve"]')).toHaveAttribute("aria-pressed", "true");
  await svg.focus();
  for (let i = 0; i < 8; i++) await student.keyboard.press("ArrowLeft");                // (−4, 0)
  await student.keyboard.press("Enter");
  for (let i = 0; i < 12; i++) await student.keyboard.press("ArrowRight");              // (2, −2)
  for (let i = 0; i < 4; i++) await student.keyboard.press("ArrowDown");
  await student.keyboard.press("Enter");
  for (let i = 0; i < 12; i++) await student.keyboard.press("ArrowRight");              // (8, 0)
  for (let i = 0; i < 4; i++) await student.keyboard.press("ArrowUp");
  await student.keyboard.press("Enter");
  await editor(student).locator('[data-act="finish"]').click();
  await expect(editor(student).locator(".am-editor-status")).toHaveText("Curve from (−4, 0) to (8, 0) added.");
  await expect(objectsDrawn(student)).toHaveCount(1);
  // Mouse: a point, then undo and redo.
  await editor(student).locator('[data-tool="point"]').click();
  const box = (await editor(student).locator("svg").boundingBox())!;
  await student.mouse.click(box.x + box.width * 0.4, box.y + box.height * 0.7);
  await expect(objectsDrawn(student)).toHaveCount(2);
  await editor(student).locator('[data-act="undo"]').click();
  await expect(objectsDrawn(student)).toHaveCount(1);
  await editor(student).locator('[data-act="redo"]').click();
  await expect(objectsDrawn(student)).toHaveCount(2);
  // Freehand with the mouse.
  await editor(student).locator('[data-tool="curve"]').click();
  await student.mouse.move(box.x + box.width * 0.2, box.y + box.height * 0.3);
  await student.mouse.down();
  for (let i = 1; i <= 10; i++) await student.mouse.move(box.x + box.width * (0.2 + i * 0.03), box.y + box.height * (0.3 + i * 0.01));
  await student.mouse.up();
  await expect(objectsDrawn(student)).toHaveCount(3);
  await expect(student.locator("#exit-save")).toHaveAttribute("data-state", "saved");
  await shot(student, "course-exit-editor", false);

  // After a reload: the figure and every object of the student's drawing, and the typed answers.
  await student.reload();
  await expect(objectsDrawn(student)).toHaveCount(3);
  await expect(editor(student).locator(".am-curve")).toHaveCount(1);
  await expect(student.locator('[data-input="q1:a"]')).toHaveValue("25/4");
});

test("handing in: typed answers marked, the sketch waits — Submitted · Needs review", async () => {
  student.once("dialog", d => void d.accept());
  await student.locator("#exit-submit").click();
  await expect(student.locator("#exit-waiting")).toContainText("Submitted · Needs review");
  await expect(student.locator('[data-attempt="1"]')).toHaveAttribute("data-status", "Submitted · Needs review");
  // No marks or solutions before the teacher's review.
  await expect(student.locator("[data-result]")).toHaveCount(0);
  // The page (and the data it was given) has no key or solution: e.g. the answer to 8iii, 3 − ½√(x + 25), never appears.
  const html = await student.content();
  for (const secret of ['5-4/x', '3-sqrt(x+25)/2', '"criteria"', '(x^2-3)/2', '2-sqrt((x-2)/2)', '3+sqrt(4-x)']) expect(html).not.toContain(secret);
});

test("the teacher marks the sketch, seeing the figure and the drawing together; the student then sees the result", async () => {
  await teacher.goto("/AMath/Review");
  const row = teacher.locator("#review-table tr", { hasText: studentEmail });
  await expect(row).toContainText("Submitted · Needs review");
  await row.locator("a").click();
  const part = teacher.locator('[data-part="q2a"]');
  await expect(part.locator("svg .am-curve")).toHaveCount(1);                           // the question's figure
  await expect(part.locator("svg .am-student > *")).toHaveCount(3);                      // the student's drawing over it
  await expect(teacher.locator('[data-part="q1"]')).toContainText("Correct");
  await shot(teacher, "course-teacher-review");
  await part.locator('input[name="mark-q2a"]').fill("2");
  await teacher.locator("#save-review").click();
  await expect(teacher.locator("#review-status")).toContainText("Marked");

  await student.reload();
  await expect(student.locator('[data-attempt="1"]')).toHaveAttribute("data-status", "Reviewed");
  await expect(student.locator('[data-part="q2a"] [data-result]')).toHaveAttribute("data-result", "reviewed");
  await expect(student.locator('[data-part="q1"] [data-result]')).toHaveAttribute("data-result", "correct");
  await expect(student.locator('[data-part="q1"] .am-solution')).toBeVisible();
});

test("the teacher's preview: the drawing tool works, answers are checked with the solutions, nothing is saved or handed in", async () => {
  const posts: string[] = [];
  teacher.on("request", r => { if (r.method() === "POST" && r.url().includes("/AMath/")) posts.push(r.url()); });
  await teacher.goto(`/AMath/pm1/Functions#s-${exitSlide}`);
  await expect(teacher.locator("[data-exit-preview]")).toBeVisible();
  await expect(teacher.locator("#exit-submit")).toHaveText("Check answers");
  await editor(teacher).locator('[data-tool="point"]').click();
  const box = (await editor(teacher).locator("svg").boundingBox())!;
  await teacher.mouse.click(box.x + box.width * 0.5, box.y + box.height * 0.5);
  await expect(objectsDrawn(teacher)).toHaveCount(1);
  await teacher.locator('[data-input="q1:a"]').fill("1");
  await teacher.waitForTimeout(2000);
  expect(posts).toEqual([]);
  // "Check answers": marked on the server, with the solutions; no draft and no attempt.
  await teacher.locator("#exit-submit").click();
  await expect(teacher.locator("#exit-checked")).toContainText("Checked:");
  await expect(teacher.locator('[data-part="q1"] [data-result]')).toHaveAttribute("data-result", "incorrect");
  await expect(teacher.locator('[data-part="q1"] .am-solution')).toBeVisible();
  await expect(teacher.locator('[data-part="q2a"] [data-result]')).toHaveAttribute("data-result", "review");
  expect(posts.map(u => new URL(u).pathname)).toEqual(["/AMath/exit/pm1-functions/check"]);
  // A student may not use it.
  const token = await student.locator('#amath-token input[name="__RequestVerificationToken"]').inputValue().catch(() => "");
  const r = await student.request.post("/AMath/exit/pm1-functions/check", { headers: { "X-CSRF-TOKEN": token, "Content-Type": "application/json" }, data: { userId: "x", answers: {} }, maxRedirects: 0 });
  expect([302, 400, 403]).toContain(r.status());
});

test("every ready chapter on the lesson engine: all its slides open, graphs drawn, no errors", async () => {
  test.setTimeout(240_000);
  const errors = watchErrors(student);
  for (const path of ["/AMath/pm1/Functions", "/AMath/pm1/CoordinateGeometry", "/AMath/pm1/CircularMeasure", "/AMath/pm1/Trigonometry", "/AMath/pm1/Series", "/AMath/pm1/Differentiation", "/AMath/pm1/FurtherDifferentiation", "/AMath/pm1/Integration", "/AMath/pm23/Algebra", "/AMath/pm23/LogarithmsAndExponentials", "/AMath/pm23/Trigonometry", "/AMath/pm23/Differentiation", "/AMath/pm23/Integration", "/AMath/pm23/NumericalSolutions", "/AMath/pm23/FurtherAlgebra", "/AMath/pm23/FurtherCalculus", "/AMath/pm23/Vectors", "/AMath/pm23/DifferentialEquations", "/AMath/pm23/ComplexNumbers", "/AMath/ps1/RepresentationOfData", "/AMath/ps1/CentralTendency", "/AMath/ps1/Variation", "/AMath/ps1/Probability", "/AMath/ps1/PermutationsCombinations", "/AMath/ps1/ProbabilityDistributions", "/AMath/ps1/BinomialGeometric", "/AMath/ps1/NormalDistribution", "/AMath/ps2/HypothesisTesting", "/AMath/ps2/PoissonDistribution", "/AMath/ps2/LinearCombinations", "/AMath/ps2/ContinuousRandomVariables", "/AMath/ps2/Sampling", "/AMath/ps2/Estimation"]) {
    await student.goto(path + "#s-1");
    const total = await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.length);
    // The chapter's Key Points from the coursebook, as printed, on its formula sheet (PM2&3 ch. 6 has none in the book).
    const keyPoints = await student.evaluate(() => (JSON.parse(document.getElementById("lesson-data")!.textContent!).keyPoints || []).length);
    if (!path.endsWith("/NumericalSolutions")) expect(keyPoints, `${path}: Key Points`).toBeGreaterThan(0);
    let graphs = 0, shown = 0;
    for (let n = 1; n <= total; n++) {
      await student.goto(`${path}#s-${n}`);
      await expect(student.locator("#position")).toHaveText(`Slide ${n} of ${total}`);
      await expect(student.locator("#case h1")).not.toBeEmpty();
      // A dollar sign followed by a digit is money ($1000), not an unrendered formula.
      const text = await student.locator("#case").innerText(), raw = /\$(?!\s*\d)|\\frac|\\sqrt|\\dfrac|undefined|NaN/;
      expect(text, `${path} slide ${n}: …${(text.match(new RegExp(".{0,60}(" + raw.source + ").{0,60}")) || [""])[0]}…`).not.toMatch(raw);
      graphs += await student.locator("#case .am-graph path.am-curve").count();
      shown += await student.locator("#case [data-keypoint]").count();
      await expect(student.locator("#case .katex-error")).toHaveCount(0);
    }
    expect(shown, `${path}: every Key Point shown once`).toBe(keyPoints);
    expect(graphs, `${path}: curves drawn across its slides`).toBeGreaterThan(0);
  }
  // Statistics questions carry data tables, drawn as real tables under the question (not raw text).
  await student.goto("/AMath/ps1/RepresentationOfData#s-1");
  const last = await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).slides.length);
  await student.goto(`/AMath/ps1/RepresentationOfData#s-${last}`);
  await expect(student.locator('#case [data-question="q1"] table.am-table th', { hasText: "Cumulative frequency" })).toBeVisible();
  await expect(student.locator('#case [data-question="q4"] table.am-table caption')).toHaveText("Key: 1 | 5 represents 15 messages");
  expect(await student.locator("#case table.am-table").count()).toBe(5);
  // Quadratics (its own engine) shows Key Points 1.1–1.5 on its formula and method sheet.
  let quadratic = 0;
  for (let n = 1; n <= 51; n++) {
    await student.goto(`/AMath/Quadratics#s-${n}`);
    await expect(student.locator("#position")).toContainText(`Slide ${n} of`);
    quadratic += await student.locator("#case [data-keypoint]").count();
  }
  expect(quadratic).toBe(5);
  await expect(student.locator(".katex-error")).toHaveCount(0);
  expect(errors).toEqual([]);
});

test("a phone, and the old Quadratics address", async () => {
  const phone = await (await browserRef.newContext({ viewport: { width: 390, height: 844 } })).newPage();
  const errors = watchErrors(phone);
  await signIn(phone, studentEmail, password);
  await phone.goto(`/AMath/pm1/Functions#s-${exitSlide}`);
  await expect(editor(phone).locator("svg")).toBeVisible();
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
  await shot(phone, "course-exit-phone");
  await phone.goto("/AMath");
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
  await phone.goto("/AMath/pm1/Quadratics");
  await expect(phone).toHaveURL(/\/AMath\/Quadratics/);
  await phone.goto("/AMath/Quadratics#s-51");
  await expect(phone.locator("#case h1")).toHaveText("Exit test · Quadratics");
  expect(errors).toEqual([]);
  await phone.context().close();
});
