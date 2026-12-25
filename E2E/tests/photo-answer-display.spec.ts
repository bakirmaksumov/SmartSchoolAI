import { expect, test, type Browser, type Page } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { assignTo, createClass, createDraftAssignment, signIn, submitAssignment, unique } from "./helpers";

// The answer the student typed and the photo of the working are two things. A real-AI run of 9709/12 Q2 showed the
// teacher "r = −2/3" (the last line read from the photo) where the student had typed 25.2. Now the typed answer stays
// the student's, also when it is changed while the photo is still being read or marked; the reading is shown to the
// teacher beside the photo; an empty answer box is offered the last line with "Insert into answer".
// The AI is the deterministic mock (scripts/mock-ai.mjs).
test.describe.configure({ mode: "serial" });

const mockAi = process.env.E2E_MOCK_AI_URL ?? `http://127.0.0.1:${process.env.E2E_MOCK_AI_PORT ?? 5199}`;
const fixtures = resolve(process.cwd(), "fixtures");
const password = "Photo-Pass-123";
const stamp = unique("photoans").replace(/\s/g, "");
const className = unique("E2E Photo answer");
const reading = { detectedProblem: "", steps: [{ number: 1, text: "ar^2 = 3.2" }, { number: 2, text: "r = −2/3" }] };

let browserRef: Browser;
let teacher: Page;
let assignmentId = "";
let inviteCode = "";
const pupils: Record<string, Page> = {};
const results: Record<string, string> = {};

async function mock(path: string, body?: unknown): Promise<void> {
  const r = await fetch(`${mockAi}${path}`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) });
  expect(r.ok, `mock AI ${path}`).toBe(true);
}

async function student(key: string): Promise<Page> {
  const page = await (await browserRef.newContext()).newPage();
  page.on("dialog", d => void d.accept());
  const email = `${stamp}.${key}@example.test`;
  await page.goto("/Auth/StudentRegister");
  await page.locator('input[name="inviteCode"]').fill(inviteCode);
  await page.locator('input[name="fullName"]').fill(`Pupil ${key}`);
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await signIn(page, email, password);
  return page;
}

async function open(key: string): Promise<Page> {
  const page = pupils[key];
  await page.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
  await expect(page.locator("#assignmentForm")).toBeVisible();
  return page;
}

const box = (page: Page) => page.locator('math-field[data-qkey="q_0"]');
const answerIn = (page: Page) => box(page).evaluate(el => String((el as unknown as { value: string }).value));

/** What the student types (the math field's value, with the input event its own keyboard sends). */
async function type(page: Page, value: string): Promise<void> {
  await box(page).evaluate((el, v) => {
    (el as unknown as { value: string }).value = v;
    el.dispatchEvent(new Event("input", { bubbles: true }));
  }, value);
}

/** Opens the photo dialog for question 0 and sends a new photo to be read. */
async function sendPhoto(page: Page): Promise<void> {
  const block = page.locator('.question-panel[data-qindex="0"] .work-block');
  if (!(await block.locator("#workToggle_0").isChecked())) await block.locator("#workToggle_0").check();
  await block.locator('.work-tab-btn[data-work-tab="upload"]').click();
  await page.evaluate(() => {
    (window as unknown as { __hw: boolean }).__hw = false;
    document.getElementById("hwModal")!.addEventListener("shown.bs.modal", () => { (window as unknown as { __hw: boolean }).__hw = true; }, { once: true });
  });
  await block.locator('[data-hw-open][data-qindex="0"]').click();
  await page.waitForFunction(() => (window as unknown as { __hw: boolean }).__hw);
  await page.locator("#hwFileInput").setInputFiles({
    name: "q2.jpg", mimeType: "image/jpeg",
    buffer: Buffer.concat([readFileSync(resolve(fixtures, "solution-correct.jpg")), Buffer.from(randomUUID())])
  });
  await page.locator("#hwCropUseFullBtn").click();
  await page.locator("#hwAnalyzeBtn").click();
}

async function checkWork(page: Page): Promise<void> {
  await expect(page.locator("#hwStage-edit")).toBeVisible({ timeout: 60_000 });
  await page.locator("#hwSubmitBtn").click();
  await expect(page.locator("#hwStage-results")).toBeVisible({ timeout: 60_000 });
}

async function handIn(key: string, page: Page): Promise<void> {
  const close = page.locator("#hwModal .btn-close");
  if (await close.isVisible()) await close.click();
  await submitAssignment(page);
  await expect(page).toHaveURL(/AssignmentResult/i, { timeout: 30_000 });
  results[key] = new URL(page.url()).searchParams.get("resultId")!;
  await page.context().close();
}

/** The teacher's page after a reload: the typed answer, the photo and the reading, each in its own place. */
async function teacherSees(key: string, answer: string): Promise<void> {
  await teacher.goto(`/Assignments/SubmissionDetail?resultId=${results[key]}`);
  await teacher.reload();
  const q = teacher.locator("#q0");
  await expect(q.locator("[data-student-answer]")).toHaveText(answer);
  await expect(q.locator('img[alt="Solution photo"]')).toBeVisible();
  await expect(q.locator("[data-step-text]").last()).toHaveText("r = −2/3");
}

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
});

test.afterAll(async () => { await teacher.context().close(); });

test("setup: 9709/12 Q2 as homework for four students", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  const email = `${stamp}.teacher@example.test`;
  await teacher.goto("/Auth/Register");
  await teacher.locator('input[name="fullName"]').fill("Photo Teacher");
  await teacher.locator('input[name="email"]').fill(email);
  await teacher.locator('input[name="password"]').fill(password);
  await teacher.locator('input[name="confirmPassword"]').fill(password);
  await teacher.locator('button[type="submit"]').click();
  await signIn(teacher, email, password);
  inviteCode = await createClass(teacher, className);
  for (const k of ["a", "b", "c", "d"]) pupils[k] = await student(k);

  assignmentId = await createDraftAssignment(teacher, `Geometric progression ${stamp}`, className);
  const token = await teacher.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const r = await teacher.request.post(`/Assignments/AddQuestion/${assignmentId}`, {
    form: {
      questionJson: JSON.stringify({ id: randomUUID(), type: 0, answerKey: "25.2", marks: 5, difficulty: "Medium",
                                     title: "The third term of a geometric progression is 3.2 and the sum to infinity is … Find the first term." }),
      __RequestVerificationToken: token
    }
  });
  expect(r.ok()).toBe(true);
  expect(await assignTo(teacher, assignmentId)).toContain("Assigned to 4 students");
});

test("Q2: 25.2 typed, the photo reads “r = −2/3”: the teacher sees 25.2 as the answer, and the photo and the reading apart", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  await mock("/__script", { ocr: reading });

  const a = await open("a");
  await type(a, "25.2");
  await sendPhoto(a);
  await checkWork(a);
  await expect(a.locator("[data-hw-insert]")).toHaveCount(0);                 // the box is not empty: nothing offered
  await a.locator("#hwModal .btn-close").click();
  expect(await answerIn(a)).toBe("25.2");

  // The page is reloaded before handing in: the typed answer comes back beside the saved photo.
  await a.evaluate(() => localStorage.clear());
  await a.waitForTimeout(2_500);                                              // the autosave has run
  await open("a");
  await expect.poll(() => answerIn(a)).toBe("25.2");
  await handIn("a", a);

  await teacherSees("a", "25.2");
});

test("a late reading: the answer changed while the photo was read stays as changed", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  await mock("/__script", { ocr: reading, ocrDelayMs: 5_000, evalDelayMs: 3_000 });

  const b = await open("b");
  await type(b, "25.2");
  await sendPhoto(b);
  await b.waitForTimeout(1_000);
  await type(b, "10.8");                                                      // changed while the photo is read
  await checkWork(b);
  expect(await answerIn(b)).toBe("10.8");
  await handIn("b", b);

  await teacherSees("b", "10.8");
});

test("an empty answer box: the last line of the reading is offered with “Insert into answer”", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  await mock("/__script", { ocr: reading });

  const c = await open("c");
  await sendPhoto(c);
  await checkWork(c);
  expect(await answerIn(c)).toBe("");                                         // nothing goes in by itself
  const offer = c.locator("#hwStage-results .hw-insert-offer");
  await expect(offer.locator("[data-hw-insert-text]")).toHaveText("r = −2/3");
  await offer.locator("[data-hw-insert]").click();
  await expect(offer).toContainText("Inserted into your answer");
  expect(await answerIn(c)).toContain("2/3");
  await handIn("c", c);

  await teacher.goto(`/Assignments/SubmissionDetail?resultId=${results.c}`);
  await expect(teacher.locator("#q0 [data-student-answer]")).toContainText("2/3");
});

test("the marking does not finish: the steps stay, and an empty answer box is still offered the last line", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  await mock("/__script", { ocr: reading, evalStatus: 503 });

  const d = await open("d");
  await sendPhoto(d);
  await expect(d.locator("#hwStage-edit")).toBeVisible({ timeout: 60_000 });
  const offer = d.locator("#hwStage-edit .hw-insert-offer");
  await expect(offer.locator("[data-hw-insert-text]")).toHaveText("r = −2/3");     // offered before the marking too
  await d.locator("#hwSubmitBtn").click();
  await expect(d.locator("#hwStage-edit")).toBeVisible({ timeout: 60_000 });        // "Marking did not finish": back to the steps
  await expect(offer).toBeVisible();
  await offer.locator("[data-hw-insert]").click();
  await expect(offer).toContainText("Inserted into your answer");
  expect(await answerIn(d)).toContain("2/3");
  await handIn("d", d);

  await teacher.goto(`/Assignments/SubmissionDetail?resultId=${results.d}`);
  await expect(teacher.locator("#q0 [data-student-answer]")).toContainText("2/3");
  await expect(teacher.locator('#q0 img[alt="Solution photo"]')).toBeVisible();
});
