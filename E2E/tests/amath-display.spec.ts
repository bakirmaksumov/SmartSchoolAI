import { expect, test, type Browser, type Page } from "@playwright/test";
import { mkdirSync } from "node:fs";
import { resolve } from "node:path";
import { createClass, signIn, unique } from "./helpers";

// A* Math · Quadratics, end to end in the browser, on the isolated test database:
//  * a student signs in the usual way, finds A* Math in the menu and opens Quadratics;
//  * all 51 slides in the original order, #s-N and #case-<id> addresses, Back / Forward, a wrong address;
//  * the garden investigation (width 4 m → length 6 m, area 24 m², the graph point) and the exit test's first attempt;
//  * progress on the server: another browser continues where the student left off; another student sees nothing;
//  * a lost connection shows "Couldn't save · Retry", and Retry saves; two tabs; no request per slider movement;
//  * signing in from a link to a slide opens that slide; a teacher previews without saving; phone and keyboard.
test.describe.configure({ mode: "serial" });

const shots = process.env.E2E_SHOT_DIR;
const password = "AMath-Pass-123";
const stamp = unique("am").replace(/\s/g, "");
const studentEmail = `${stamp}.student@example.test`;
let browserRef: Browser;
let teacher: Page;
let student: Page;
let invite = "";

async function shot(page: Page, file: string, fullPage = true): Promise<void> {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.evaluate(() => window.scrollTo(0, 0));     // fixed and sticky parts drawn where they belong
  await page.waitForTimeout(400);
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
const position = (p: Page) => p.locator("#position");
const title = (p: Page) => p.locator("#case h1");
const saveState = (p: Page) => p.locator("#save-status");
async function newStudentPage(width = 1360, height = 900): Promise<Page> {
  const page = await (await browserRef.newContext({ viewport: { width, height } })).newPage();
  const errors: string[] = [];
  page.on("pageerror", e => errors.push(e.message));
  page.on("console", m => { if (m.type() === "error") errors.push(m.text()); });
  (page as unknown as { errors: string[] }).errors = errors;
  return page;
}
const errorsOf = (p: Page) => (p as unknown as { errors: string[] }).errors;

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
});
test.afterAll(async () => { for (const p of [teacher, student]) await p?.context().close(); });

test("setup and sign-in: the student finds A* Math in the menu and starts Quadratics", async () => {
  test.setTimeout(120_000);
  await register(teacher, "A Math Teacher", `${stamp}.teacher@example.test`);
  invite = await createClass(teacher, unique("A Math class"));
  student = await newStudentPage();
  await register(student, `Lola ${stamp.slice(-4)}`, studentEmail, invite);

  await student.locator('[data-menu="amath"] > a').click();                   // opens the Math materials group
  await student.locator('[data-menu="amath-pm1"] a').click();
  await expect(student).toHaveURL(/\/AMath\?book=pm1$/);
  const card = student.locator('[data-chapter-card="pm1-quadratics"]');
  await expect(card).toContainText("Quadratics");
  await expect(card).toContainText("0 of");
  await expect(card.locator("[data-start]")).toContainText("Start lesson");
  await card.locator("[data-start]").click();
  await expect(student).toHaveURL(/\/AMath\/Quadratics#s-1$/);
  await expect(position(student)).toHaveText("Slide 1 of 51");
  await expect(title(student)).toHaveText("Quadratics");
  await expect(student.locator(".am-crumbs")).toContainText("Cambridge Mathematics 9709 / Pure Mathematics 1 / Quadratics");
});

test("all 51 slides in the original order, with their addresses; the formulas are maths", async () => {
  test.setTimeout(180_000);
  const seen: string[] = [];
  for (let n = 1; n <= 51; n++) {
    await expect(position(student)).toHaveText(`Slide ${n} of 51`);
    seen.push(`${new URL(student.url()).hash} ${await title(student).innerText()}`);
    if (n < 51) await student.locator("#next").click();
  }
  expect(seen[0]).toBe("#s-1 Quadratics");
  expect(seen[3]).toMatch(/^#s-4 /);
  expect(seen[5]).toBe("#case-garden Can you fence a 24 m² garden?");
  expect(seen[49]).toMatch(/^#case-fountain /);
  expect(seen[50]).toBe("#s-51 Exit test · Quadratics");
  expect(new Set(seen).size).toBe(51);
  await expect(student.locator("#exit-submit")).toHaveText("Hand in the exit test");
  await expect(student.locator("#next")).toContainText("Chapter overview");
  // Formulas are MathML (rendered by the browser), not raw TeX.
  expect(await student.locator("#case math").count()).toBeGreaterThan(5);
  expect(await student.locator("#case").innerText()).not.toMatch(/\\frac|\\sqrt|\$/);
  expect(errorsOf(student)).toEqual([]);
});

test("addresses: #s-51 and #case-garden open their slides; Back and Forward; a wrong address is handled", async () => {
  await student.goto("/AMath/Quadratics#case-garden");
  await expect(position(student)).toHaveText("Slide 6 of 51");
  await student.locator("#next").click();
  await expect(student).toHaveURL(/#s-7$/);
  await student.locator("#next").click();
  await expect(student).toHaveURL(/#s-8$/);
  await student.goBack();
  await expect(position(student)).toHaveText("Slide 7 of 51");
  await student.goBack();
  await expect(position(student)).toHaveText("Slide 6 of 51");
  await student.goForward();
  await expect(position(student)).toHaveText("Slide 7 of 51");
  // A link inside a slide (the formula sheet's "Revisit the theory") is followed too.
  await student.goto("/AMath/Quadratics#s-49");
  await student.locator('#case a[href="#s-9"]').click();
  await expect(position(student)).toHaveText("Slide 9 of 51");

  await student.goto("/AMath/Quadratics#s-51");
  await expect(title(student)).toHaveText("Exit test · Quadratics");
  // Not a slide of this chapter, typed while it is open: the slide shown stays and the address is corrected.
  await student.goto("/AMath/Quadratics#s-999");
  await expect(position(student)).toHaveText("Slide 51 of 51");
  await expect(student).toHaveURL(/#s-51$/);
  // Opening the page with one: the saved slide (51, the last one moved to) and a corrected address.
  await expect(saveState(student)).toHaveAttribute("data-state", "saved");
  await student.goto("/AMath");
  await student.goto("/AMath/Quadratics#s-0");
  await expect(position(student)).toHaveText("Slide 51 of 51");
  await expect(student).toHaveURL(/#s-51$/);
  await student.goto("/AMath/Quadratics#<img src=x onerror=alert(1)>");
  await expect(student).toHaveURL(/#s-51$/);
  expect(errorsOf(student)).toEqual([]);
});

test("the garden: the slider moves the plan, the readings and the graph together; no save per movement", async () => {
  await student.goto("/AMath/Quadratics#case-garden");
  await expect(saveState(student)).toHaveAttribute("data-state", /saved|idle/);
  const posts: string[] = [];
  student.on("request", r => { if (r.method() === "POST" && r.url().includes("/Progress")) posts.push(r.url()); });

  const slider = student.locator("#v-w");
  await slider.focus();
  for (let i = 0; i < 4; i++) await student.keyboard.press("ArrowRight");      // keyboard: 2 → 6
  await expect(slider).toHaveValue("6");
  for (let i = 0; i < 2; i++) await student.keyboard.press("ArrowLeft");       // 6 → 4
  await expect(slider).toHaveValue("4");
  await expect(student.locator("#readings")).toContainText("Length6 m");
  await expect(student.locator("#readings")).toContainText("Planted area24 m²");
  await expect(student.locator("[data-garden-point]")).toHaveText("(4, 24)");
  await expect(slider).toHaveAttribute("aria-valuetext", "4 m");
  expect(posts.length, "no request per slider movement").toBe(0);

  await student.locator("#test").click();                                      // completing the experiment saves
  await expect(student.locator("#model-feedback")).toContainText("gives exactly 24 m²");
  await expect(saveState(student)).toHaveAttribute("data-state", "saved");
  expect(posts.length).toBe(1);
  // The reasoning step: the factorised equation.
  await student.locator('#response [data-pick="0"]').click();
  await expect(student.locator("#reason-earned")).toHaveText("Reasoning complete");
  await expect(saveState(student)).toHaveAttribute("data-state", "saved");
  await expect(student.locator("#done-count")).toContainText("1 of");
  await shot(student, "amath-garden-desktop");
});

test("a record from before the update keeps the first exit test; the new exit test is drafted, restored and handed in", async () => {
  // Progress as saved before the exit test changed: answers to the first version (exam-0 wrong first, exam-1 right).
  await student.goto("/AMath/Quadratics#s-51");
  const token = await student.locator('#amath-token input[name="__RequestVerificationToken"]').inputValue();
  const userId = await student.evaluate(() => JSON.parse(document.getElementById("amath-config")!.textContent!).userId);
  const old = await student.request.post("/AMath/Quadratics/Progress", {
    headers: { "X-CSRF-TOKEN": token, "Content-Type": "application/json" },
    data: { userId, sessionId: crypto.randomUUID(), sequence: 1, slide: "exit-test",
      state: { answers: { "exam-0": { inputs: ["1", "1"], pick: -1, status: "wrong", first: false, show: false },
                          "exam-1": { inputs: ["-2", "-1"], pick: -1, status: "ok", first: true, show: false } } } }
  });
  expect(old.ok()).toBe(true);
  await student.reload();
  await expect(student.locator("#exit-v1")).toContainText("first-attempt score 1 / 9 · 2 of 9 answered");

  // The new exit test: an answer is saved as a draft and comes back after a reload.
  const x = student.locator('[data-input="q1:x"]'), y = student.locator('[data-input="q1:y"]');
  await x.fill("1/2");
  await y.fill("0");
  await expect(student.locator("#exit-save")).toHaveAttribute("data-state", "saved");
  await student.reload();
  await expect(student.locator('[data-input="q1:x"]')).toHaveValue("1/2");
  await student.locator('[data-input="q3:roots"]').fill("2, -2, 3/2, -3/2");
  student.once("dialog", d => void d.accept());
  await student.locator("#exit-submit").click();
  await expect(student.locator("#exit-attempts")).toContainText("Attempt 1");
  await expect(student.locator('[data-attempt="1"]')).toHaveAttribute("data-status", "Marked");
  await expect(student.locator('[data-part="q1"] [data-result]')).toHaveAttribute("data-result", "correct");
  await expect(student.locator('[data-part="q3"] [data-result]')).toHaveAttribute("data-result", "correct");
  await expect(student.locator("#exit-v1")).toBeVisible();                                  // the first version is still there
  await shot(student, "amath-exit-test");
});

test("another browser continues where the student left off; a second student sees only their own progress", async () => {
  const other = await newStudentPage();
  await signIn(other, studentEmail, password);
  await other.goto("/AMath");
  await expect(other.locator('[data-chapter-card="pm1-quadratics"] [data-start]')).toContainText("Continue lesson");
  await expect(other.locator('[data-chapter-card="pm1-quadratics"] [data-last-slide]')).toContainText("slide 51 of 51");
  await other.locator('[data-chapter-card="pm1-quadratics"] [data-start]').click();
  await expect(position(other)).toHaveText("Slide 51 of 51");                 // the saved slide (no address)
  await expect(other.locator("#exit-attempts")).toContainText("Attempt 1");
  await other.goto("/AMath/Quadratics#case-garden");
  await expect(other.locator("#v-w")).toHaveValue("4");
  await expect(other.locator("#model-earned")).toHaveText("Experiment complete");
  await other.context().close();

  const second = await newStudentPage();
  await register(second, `Bobur ${stamp.slice(-4)}`, `${stamp}.second@example.test`, invite);
  await second.goto("/AMath/Quadratics");
  await expect(position(second)).toHaveText("Slide 1 of 51");
  await second.goto("/AMath/Quadratics#case-garden");
  await expect(second.locator("#v-w")).toHaveValue("2");
  await expect(second.locator("#model-earned")).toHaveText("Experiment");
  await second.goto("/AMath/Quadratics#s-3");
  await expect(second.locator("#done-count")).toContainText("0 of");
  await second.context().close();
});

test("a lost connection shows the error; Retry saves once it is back", async () => {
  await student.goto("/AMath/Quadratics#s-2");
  await student.route("**/AMath/Quadratics/Progress", r => r.abort("internetdisconnected"));
  await student.locator("#next").click();
  await expect(saveState(student)).toHaveAttribute("data-state", "error");
  await expect(saveState(student)).toContainText("Couldn’t save");
  await student.unroute("**/AMath/Quadratics/Progress");
  await student.locator("#save-retry").click();
  await expect(saveState(student)).toHaveAttribute("data-state", "saved");
  await student.goto("/AMath/Quadratics");
  await expect(position(student)).toHaveText("Slide 3 of 51");
});

test("two tabs: the later move wins the position; neither undoes what the other completed", async () => {
  const tabA = student, tabB = await student.context().newPage();
  await tabA.goto("/AMath/Quadratics#s-3");
  await tabB.goto("/AMath/Quadratics#s-3");
  // Tab B answers warm-up question 1 correctly.
  const warm = tabB.locator('[data-study-question="warm-0"]');
  const answers: string[] = await tabB.evaluate(() => JSON.parse(document.getElementById("study-data")!.textContent!).warmup[0].answers);
  for (let i = 0; i < answers.length; i++) await warm.locator("input").nth(i).fill(answers[i]);
  await warm.locator('button[type="submit"]').click();
  await expect(tabB.locator('[data-study-question="warm-0"] .feedback')).toContainText("Correct");
  await expect(saveState(tabB)).toHaveAttribute("data-state", "saved");
  // Tab A (opened before, never saw that answer) moves on.
  await tabA.locator("#next").click();
  await expect(saveState(tabA)).toHaveAttribute("data-state", "saved");
  await tabB.close();

  const check = await newStudentPage();
  await signIn(check, studentEmail, password);
  await check.goto("/AMath/Quadratics");
  await expect(position(check)).toHaveText("Slide 4 of 51");                  // tab A's move, the later one
  await check.goto("/AMath/Quadratics#s-3");
  await expect(check.locator('[data-study-question="warm-0"] .feedback')).toContainText("Correct");
  await expect(check.locator("#done-count")).toContainText("3 of");          // garden, warm-0, the exit test
  await check.context().close();
});

test("signing in from a link to a slide opens that slide", async () => {
  const fresh = await newStudentPage();
  await fresh.goto("/AMath/Quadratics#s-51");
  await expect(fresh).toHaveURL(/\/Auth\/Login/);
  await fresh.getByLabel("Email").fill(studentEmail);
  await fresh.getByLabel("Password").fill(password);
  await fresh.getByRole("button", { name: "Sign in" }).click();
  await expect(fresh).toHaveURL(/\/AMath\/Quadratics#s-51$/);
  await expect(title(fresh)).toHaveText("Exit test · Quadratics");
  await fresh.context().close();
});

test("a teacher previews the chapter: it works, nothing is saved, and saving is refused", async () => {
  const posts: string[] = [];
  teacher.on("request", r => { if (r.method() === "POST" && r.url().includes("/Progress")) posts.push(r.url()); });
  await teacher.goto("/AMath");
  await expect(teacher.locator('[data-chapter-card="pm1-quadratics"] [data-start]')).toContainText("Preview lesson");
  await teacher.goto("/AMath/Quadratics#case-garden");
  await expect(teacher.locator("#preview-note")).toBeVisible();
  await expect(saveState(teacher)).toHaveAttribute("data-state", "preview");
  await teacher.locator("#v-w").fill("4");
  await teacher.locator("#test").click();
  await teacher.locator("#next").click();
  await expect(position(teacher)).toHaveText("Slide 7 of 51");
  expect(posts).toEqual([]);
  const token = await teacher.locator('#amath-token input[name="__RequestVerificationToken"]').inputValue();
  const r = await teacher.request.post("/AMath/Quadratics/Progress", {
    headers: { "X-CSRF-TOKEN": token, "Content-Type": "application/json" }, data: { userId: "x", sessionId: "x", sequence: 1, state: {} }, maxRedirects: 0
  });
  expect([302, 403]).toContain(r.status());
});

test("phone: the contents open from the button and give focus back; nothing is wider than the screen", async () => {
  const phone = await newStudentPage(390, 844);
  await signIn(phone, studentEmail, password);
  await phone.goto("/AMath/Quadratics#case-garden");
  await expect(phone.locator(".am-body > .am-contents")).toBeHidden();
  const toggle = phone.locator("#contents-toggle");
  await toggle.click();
  const panel = phone.locator("#amath-contents-panel");
  await expect(panel).toBeVisible();
  await phone.keyboard.press("Escape");
  await expect(panel).toBeHidden();
  await expect(toggle).toBeFocused();
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
  await shot(phone, "amath-garden-phone");
  await toggle.click();
  await panel.locator('[data-slide-link="50"]').click();                      // Exit test
  await expect(panel).toBeHidden();
  await expect(position(phone)).toHaveText("Slide 51 of 51");
  await expect(phone.locator("#title")).toBeFocused();
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
  await shot(phone, "amath-exit-phone");
  expect(errorsOf(phone)).toEqual([]);
  await phone.context().close();
});
