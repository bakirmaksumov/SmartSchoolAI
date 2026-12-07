import { expect, test, type Browser, type Locator, type Page } from "@playwright/test";
import { copyFileSync, existsSync, mkdirSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { accounts, assignTo, createClass, createDraftAssignment, unique } from "./helpers";

// Real handwriting against a real examiner: Cambridge's "Example Candidate Responses" for 9709 (November 2020, papers 12
// and 22) are scans of real candidates' answer pages with the examiner's marks. With the real AI only
// (E2E_JOURNEY_REAL_AI=1) and E2E_ECR_DIR holding the original QP/MS (9709_w20_qp_12.pdf …) and the answer pages
// (p1-q1-high.png …), which are not in the repository: a teacher imports both papers, three students (the high, middle
// and low candidates) hand in each page as the photo of their working with the final answer they wrote, and what the AI
// read and marked is written to E2E_SHOT_DIR/ecr-summary.json next to the examiner's marks. Nothing here asserts a mark.
test.describe.configure({ mode: "serial" });
const dir = process.env.E2E_ECR_DIR;
test.skip(!process.env.E2E_JOURNEY_REAL_AI || !dir, "Needs the real AI and the Example Candidate Responses (E2E_ECR_DIR).");

type Level = "high" | "middle" | "low";
const levels: Level[] = ["high", "middle", "low"];
interface Item { question: string; outOf: number; examiner: Record<Level, number>; final: Record<Level, string> }
const papers: { key: "p1" | "p2"; code: string; items: Item[] }[] = [
  { key: "p1", code: "9709/12", items: [
    { question: "1", outOf: 4, examiner: { high: 3, middle: 2, low: 1 }, final: { high: "-3/2", middle: "1/2", low: "1/6" } },
    { question: "2", outOf: 5, examiner: { high: 4, middle: 2, low: 1 }, final: { high: "25.2", middle: "", low: "" } },
    { question: "4", outOf: 5, examiner: { high: 4, middle: 3, low: 2 }, final: { high: "98.5", middle: "28.9", low: "13" } },
  ] },
  { key: "p2", code: "9709/22", items: [
    { question: "1", outOf: 3, examiner: { high: 3, middle: 1, low: 0 }, final: { high: "64.6", middle: "25.4", low: "" } },
    { question: "2", outOf: 5, examiner: { high: 5, middle: 3, low: 2 }, final: { high: "1.809", middle: "1.710", low: "1.280" } },
  ] },
];

const shots = process.env.E2E_SHOT_DIR ?? resolve(__dirname, "..", "test-results", "ecr-handwriting");
const stamp = unique("ecr").replace(/\s/g, "").slice(-6);
const className = `ECR ${stamp}`;
const students = Object.fromEntries(levels.map(l => [l, { name: `Candidate ${l} ${stamp}`, email: `ecr.${l}.${stamp}@example.test`, password: "Ecr-Pass-1234" }]));
const assignments: Record<string, string> = {};
const summary: Record<string, unknown> = {};

let browserRef: Browser;
let teacher: Page;
const studentPages: Partial<Record<Level, Page>> = {};

async function newPage(): Promise<Page> {
  const page = await (await browserRef.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  page.on("dialog", d => void d.accept());
  return page;
}
/** Signs in through the reCAPTCHA; when Google's widget does not load or tick, the page is loaded again (5 tries). */
async function signIn(page: Page, email: string, password: string): Promise<void> {
  for (let n = 1; ; n++) {
    try {
      await page.goto("/Auth/Login");
      await page.getByLabel("Email").fill(email);
      await page.getByLabel("Password").fill(password);
      const box = page.frameLocator('iframe[title="reCAPTCHA"]').locator("#recaptcha-anchor");
      await box.click({ timeout: 30_000 });
      await expect(box).toHaveAttribute("aria-checked", "true", { timeout: 20_000 });
      await page.getByRole("button", { name: "Sign in" }).click();
      await expect(page).not.toHaveURL(/\/Auth\/Login/i);
      return;
    } catch (error) {
      if (n >= 5) throw error;
      await page.waitForTimeout(15_000);
    }
  }
}
/** Waits for an AI reading; "Try again" when the reply could not be used (twice at most). */
async function awaitReading(ready: Locator): Promise<void> {
  const retry = teacher.getByRole("button", { name: "Try again" });
  for (let n = 0; ; n++) {
    await expect(ready.or(retry)).toBeVisible({ timeout: 900_000 });
    if (!(await retry.isVisible())) return;
    if (n >= 2) throw new Error("the AI reading failed three times");
    await retry.click();
  }
}

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await newPage();
  await signIn(teacher, accounts.teacher.email, accounts.teacher.password);
});
/** Saves the summary and a copy of the test database (removed after the run): the AI's own marks, before any
 *  teacher, stay for the report even when a later step fails or times out. */
function keep(): void {
  mkdirSync(shots, { recursive: true });
  writeFileSync(resolve(shots, "ecr-summary.json"), JSON.stringify(summary, null, 2));
  const db = process.env.E2E_DB_PATH;
  if (db) for (const ext of ["", "-wal", "-shm"]) if (existsSync(db + ext)) copyFileSync(db + ext, resolve(shots, "ecr-db.sqlite" + ext));
}

test.afterAll(async () => {
  keep();
  await teacher?.context().close();
});

test("teacher: imports 9709/12 and 9709/22 (November 2020) and sets each paper as homework for the class", async () => {
  test.setTimeout(3_600_000);
  const invite = await createClass(teacher, className);
  summary.invite = invite;
  for (const p of papers) {
    const suffix = p.code.slice(-2);
    await teacher.goto("/CambridgeImport");
    await teacher.locator('#paperUploadForm input[type="file"]').setInputFiles(resolve(dir!, `9709_w20_qp_${suffix}.pdf`));
    await teacher.locator('#paperUploadForm button[type="submit"]').click();
    await teacher.waitForURL(/CambridgeImport\/[0-9a-f-]+\/Paper/);
    const result = teacher.locator("#importGameModal [data-game-result]");
    await awaitReading(teacher.locator("[data-part]").first().or(result));
    if (await result.isVisible()) await result.click();
    await expect.poll(() => teacher.locator("[data-part]").count(), { timeout: 900_000 }).toBeGreaterThan(5);
    await teacher.locator("#continueToMarkScheme").click();
    await teacher.locator('#schemeUploadForm input[type="file"]').setInputFiles(resolve(dir!, `9709_w20_ms_${suffix}.pdf`));
    await teacher.locator("#uploadScheme").click();
    const schemeResult = teacher.locator("#importGameModal [data-game-result]");
    await awaitReading(teacher.locator("#schemeSummary").or(schemeResult));
    if (await schemeResult.isVisible()) await schemeResult.click();
    await expect(teacher.locator("#schemeSummary")).toBeVisible({ timeout: 900_000 });
    await teacher.locator("#continueToReview").click();
    if (await teacher.locator("#selectAllMatched").count()) {
      await teacher.locator("#selectAllMatched").check();
      await teacher.locator("#confirmSelected").click();
    }
    for (const number of await teacher.locator("#partList tr[data-row]").evaluateAll(l => l.map(e => e.getAttribute("data-row")!))) {
      const row = teacher.locator(`#partList tr[data-row="${number}"]`);
      if ((await row.getAttribute("data-status")) === "Confirmed") continue;
      await row.locator("a").click();
      if (await teacher.locator("#formatQuestion").count()) await teacher.locator("#saveFormat").click();
      if (await teacher.locator("#confirmPart").isEnabled()) await teacher.locator("#confirmPart").click();
    }
    await teacher.locator("#saveConfirmed").click();
    summary[`${p.code} saved`] = await teacher.locator("#finishCounts").innerText();

    const id = await createDraftAssignment(teacher, `${p.code} November 2020 ${stamp}`, className);
    await teacher.goto(`/Assignments/Edit/${id}?tab=settings`);
    await teacher.locator("#settingsTypeSelect").selectOption("1");
    await teacher.locator("#settingsDeadlineInput").fill("2099-01-01T12:00");
    await teacher.locator('#settingsForm button[type="submit"]').click();
    await expect(teacher).toHaveURL(/\/Assignments\/?(\?.*)?$/);
    await teacher.goto(`/Assignments/Edit/${id}`);
    await teacher.locator('button[onclick="openAddPanel()"]:visible').first().click();
    await teacher.locator('#addPanel button[onclick="openLibraryModal()"]').click();
    await expect(teacher.locator("#libraryModal .lib-question-item").first()).toBeVisible();
    await teacher.locator("#libPaper").selectOption(p.code);
    await teacher.locator("#libYear").selectOption("2020");
    await expect(teacher.locator("#libCounter")).not.toHaveText("0 questions");
    await teacher.locator("#libSelectAll").check();
    await teacher.locator("#libAddBtn").click();
    await expect.poll(() => teacher.locator(".question-card").count(), { timeout: 30_000 }).toBeGreaterThan(5);
    assignments[p.key] = id;
  }
});

test("the three candidates register with the invite code; both papers are assigned to them", async () => {
  for (const l of levels) {
    const page = await newPage();
    await page.goto("/Auth/StudentRegister");
    await page.locator('input[name="inviteCode"]').fill(String(summary.invite));
    await page.locator('input[name="fullName"]').fill(students[l].name);
    await page.locator('input[name="email"]').fill(students[l].email);
    await page.locator('input[name="password"]').fill(students[l].password);
    await page.locator('input[name="confirmPassword"]').fill(students[l].password);
    await page.locator('button[type="submit"]').click();
    await expect(page).not.toHaveURL(/StudentRegister/i);
    await signIn(page, students[l].email, students[l].password);
    studentPages[l] = page;
  }
  for (const p of papers) expect(await assignTo(teacher, assignments[p.key])).toContain("Assigned to 3 students");
});

for (const l of levels) {
  test(`${l} candidate: each answer page as the photo of the working, with the final answer the candidate wrote`, async () => {
    test.setTimeout(1_800_000);
    const page = studentPages[l]!;
    for (const p of papers) {
      await page.goto(`/Student/TakeAssignment?assignmentId=${assignments[p.key]}`);
      await expect(page.locator("#assignmentForm")).toBeVisible();
      for (const item of p.items) {
        const panel = page.locator(`.question-panel[data-label="${item.question}"]`);
        const lead = await panel.getAttribute("data-page");
        await page.locator(`.question-nav .nav-btn[data-idx="${lead}"]`).first().click();
        await expect(panel).toBeVisible();
        const key = `${p.code} Q${item.question} ${l}`;
        summary[key] = { qindex: await panel.getAttribute("data-qindex"), examiner: `${item.examiner[l]}/${item.outOf}`, typedFinal: item.final[l] };
        if (item.final[l]) {
          const field = panel.locator("math-field.answer-textarea");
          await field.click();
          await expect.poll(() => field.evaluate(el => el === document.activeElement || el.matches(":focus-within"))).toBe(true);
          await page.keyboard.type(item.final[l], { delay: 20 });
        }
        const i = await panel.getAttribute("data-qindex");
        const toggle = panel.locator(`#workToggle_${i}`);
        if (!(await toggle.isChecked())) await toggle.check();
        await panel.locator('.work-tab-btn[data-work-tab="upload"]').click();
        await page.evaluate(() => {
          const w = window as unknown as { __hw: boolean };
          w.__hw = false;
          document.getElementById("hwModal")!.addEventListener("shown.bs.modal", () => { w.__hw = true; }, { once: true });
        });
        await panel.locator(`[data-hw-open][data-qindex="${i}"]`).click();
        await page.waitForFunction(() => (window as unknown as { __hw: boolean }).__hw);
        await page.locator("#hwFileInput").setInputFiles(resolve(dir!, `${p.key}-q${item.question}-${l}.png`));
        await page.locator("#hwCropUseFullBtn").click();
        await page.locator("#hwAnalyzeBtn").click();
        await expect(page.locator("#hwStage-edit")).toBeVisible({ timeout: 300_000 });
        const read = await page.locator("#hwStepsList .hw-step-input").evaluateAll(list => list.map(el => (el as HTMLInputElement).value));
        await page.locator("#hwSubmitBtn").click();
        await expect(page.locator("#hwStage-results")).toBeVisible({ timeout: 300_000 });
        const check = (await page.locator("#hwStage-results").innerText()).replace(/\s+/g, " ").slice(0, 600);
        await page.locator("#hwModal .btn-close").click();
        Object.assign(summary[key] as object, { readAs: read, checkMyWork: check });
      }
      await expect(page.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 30_000 });
      await page.getByRole("button", { name: "Submit Assignment" }).click();
      await page.locator("#confirmSubmitBtn").click();
      await expect(page).toHaveURL(/AssignmentResult|WorkSubmitted/i, { timeout: 60_000 });
    }
    await page.context().close();
  });
}

test("teacher: the AI's marks for every answer page, beside the examiner's", async () => {
  test.setTimeout(3_000_000);
  keep();                                                          // everything handed in: keep it before waiting
  for (const p of papers) {
    for (const l of levels) {
      await teacher.goto(`/Assignments/Details/${assignments[p.key]}?tab=students`);
      await teacher.locator("#recipientTable tbody.recipient", { hasText: students[l].email }).getByRole("link", { name: /^(Review|Open) work$/ }).click();   // "Open work" when nothing waits for review
      await expect(teacher).toHaveURL(/SubmissionDetail/i);
      // The AI may still be marking (a photo whose marking did not finish is marked again after the hand-in).
      const marking = teacher.locator("#aiStillMarking, #aiMarkingSlow");
      const started = Date.now();
      for (let n = 0; n < 36 && await marking.count(); n++) {
        await teacher.waitForTimeout(10_000);
        await teacher.reload();
      }
      summary[`${p.code} ${l} marking wait (s)`] = Math.round((Date.now() - started) / 1000);
      summary[`${p.code} ${l} still marking after 6 min`] = (await marking.count()) > 0;
      for (const item of p.items) {
        const key = `${p.code} Q${item.question} ${l}`;
        const idx = (summary[key] as { qindex: string }).qindex;
        const input = teacher.locator(`.grade-points[data-idx="${idx}"]`);
        const ai = await input.inputValue().catch(() => "?");
        // This question's own block only (the card holds every question of the paper).
        const block = teacher.locator(`#q${idx}`);
        const review = (await block.locator("[data-needs-review]").count()) > 0;
        const answer = (await block.locator("[data-student-answer]").innerText().catch(() => "")).trim();
        const note = (await block.innerText().catch(() => "")).replace(/\s+/g, " ").trim().slice(0, 700);
        Object.assign(summary[key] as object, { ai: ai === "" ? "not marked (teacher)" : `${ai}/${item.outOf}`,
                                                needsReview: review, studentAnswer: answer, teacherView: note });
        keep();
      }
    }
  }
});
