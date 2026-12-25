import { expect, test, type Browser, type BrowserContext, type Locator, type Page } from "@playwright/test";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { resolve } from "node:path";
import { accounts, assignTo, createClass, createDraftAssignment, joinClass, stubRecaptchaV3, unique } from "./helpers";
import { answerRules, expectedTotal, mainStudent, paper, paperReply, parts, schemeReply, secrets, sketchPaper, sketchPaperReply, sketchSchemeReply } from "./data/past-paper-9709-12-fm26";

// A student solves and hands in a Cambridge past paper — 9709/12 February/March 2026 (Paper 1), all 21 subparts —
// and the teacher sees the hand-in. Everything a person does goes through the browser: the login form with its
// reCAPTCHA v3 (siteverify is the mock's stand-in on this instance, see playwright.config.ts), the import of the
// question paper and mark scheme, the assignment, the student's answers (typed maths, written working, a photo of
// working, a drawing), the AI tutor, losing the connection, Submit, and the teacher's counters, review and marks.
// The AI is the deterministic mock (E2E/scripts/mock-ai.mjs): the paper readings, the tutor's replies, the photo
// reading and the marking of typed answers are scripted; which marks each answer gets is in the test data.
// Real Cambridge PDFs: set E2E_PAST_PAPER_DIR to a folder with qp.pdf and ms.pdf; otherwise generated stand-ins.
test.describe.configure({ mode: "serial" });

// E2E_JOURNEY_REAL_AI=1: the same journey with the REAL AI (OpenRouter, paid; the journey instance gets
// E2E_OPENROUTER_API_KEY). Nothing is scripted: what the AI read and how it marked is recorded in
// E2E_SHOT_DIR/real-ai-summary.json, and the checks that depend on the AI's wording or marks are soft (reported, not
// stopping the run). The synthetic drawing question needs a scripted reading, so that part is skipped.
const real = Boolean(process.env.E2E_JOURNEY_REAL_AI);
const strict = real ? expect.soft : expect;
const record: Record<string, unknown> = {};
let seenLabels: string[] = [];

const mockAi = process.env.E2E_MOCK_AI_URL ?? `http://127.0.0.1:${process.env.E2E_MOCK_AI_PORT ?? 5199}`;
const shots = process.env.E2E_SHOT_DIR ?? resolve(__dirname, "..", "test-results", "past-paper-journey");
const fixtures = resolve(__dirname, "..", "fixtures");
const realDir = process.env.E2E_PAST_PAPER_DIR;
const stamp = unique("ppj").replace(/\s/g, "");
const className = unique("AS Maths");
const title = `9709/12 F/M 2026 past paper ${stamp.slice(-4)}`;
const second = { name: `Dilnoza ${stamp.slice(-4)}`, email: `${stamp}.second@example.test`, password: "Second-Pass-123" };

let browserRef: Browser;
let teacher: Page;
let importId = "";
let assignmentId = "";
let invite = "";
let resultUrl = "";

// ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────
async function mock(path: string, body?: unknown): Promise<void> {
  if (real) return;
  const r = await fetch(`${mockAi}${path}`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) });
  expect(r.ok, `mock AI ${path}`).toBe(true);
}
async function mockRequests(kind: string): Promise<{ system: string; user: string }[]> {
  if (real) return [];
  return (await fetch(`${mockAi}/__requests?kind=${kind}`)).json();
}
async function shot(page: Page, name: string, fullPage = true): Promise<void> {
  mkdirSync(shots, { recursive: true });
  await page.waitForTimeout(300);
  await page.screenshot({ path: resolve(shots, `${name}.png`), fullPage });
}
async function newPage(width = 1360, height = 900): Promise<Page> {
  const page = await (await browserRef.newContext({ viewport: { width, height } })).newPage();
  page.on("dialog", d => void d.accept());
  return page;
}

/** The ordinary login form: email, password, Sign in — reCAPTCHA v3 gives its token on the press (nothing to tick). */
async function signInWithCaptcha(page: Page, email: string, password: string): Promise<void> {
  await stubRecaptchaV3(page);
  await page.goto("/Auth/Login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page).not.toHaveURL(/\/Auth\/Login/i);
}

// Generated stand-ins when the real documents are not provided: the cover lines the import checks, nothing more.
function pdf(pages: string[]): Buffer {
  const esc = (t: string) => t.replace(/\\/g, "\\\\").replace(/\(/g, "\\(").replace(/\)/g, "\\)");
  const objects = ["<< /Type /Catalog /Pages 2 0 R >>", "", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"];
  const kids: number[] = [];
  for (const page of pages) {
    let content = "BT /F1 12 Tf 16 TL 50 790 Td\n";
    for (const line of page.split("\n")) content += `(${esc(line)}) Tj T*\n`;
    content += "ET";
    objects.push(`<< /Length ${content.length} >>\nstream\n${content}\nendstream`);
    objects.push(`<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents ${objects.length} 0 R >>`);
    kids.push(objects.length);
  }
  objects[1] = `<< /Type /Pages /Count ${kids.length} /Kids [${kids.map(k => `${k} 0 R`).join(" ")}] >>`;
  let out = "%PDF-1.4\n";
  const offsets: number[] = [];
  objects.forEach((o, i) => { offsets.push(out.length); out += `${i + 1} 0 obj\n${o}\nendobj\n`; });
  const xref = out.length;
  out += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n` + offsets.map(o => `${String(o).padStart(10, "0")} 00000 n \n`).join("");
  out += `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`;
  return Buffer.from(out, "latin1");
}
const cover = `Cambridge International AS & A Level\nMATHEMATICS ${paper.code}\nPaper 1 Pure Mathematics 1 ${paper.session} ${paper.year}`;
function paperFile(kind: "qp" | "ms") {
  if (realDir && existsSync(resolve(realDir, `${kind}.pdf`))) return resolve(realDir, `${kind}.pdf`);
  const pages = kind === "qp"
    ? [`TEST DATA - stand-in for the Cambridge question paper\n${cover}\n1 hour 50 minutes`, ...Array.from({ length: 15 }, (_, i) => `page ${i + 2}`)]
    : [`TEST DATA - stand-in for the Cambridge mark scheme\n${cover}\nMARK SCHEME\nMaximum Mark: 75`, "Question Answer Marks Guidance"];
  return { name: `TEST-${paper.code.replace("/", "_")}_m26_${kind}.pdf`, mimeType: "application/pdf", buffer: pdf(pages) };
}

// The student sees the paper's numbers in the assignment's style: 2(a) → "2a", 10(b) → "10b".
const label = (part: string) => part.replace(/[()]/g, "");
const panel = (page: Page, part: string) => page.locator(`.question-panel[data-label="${label(part)}"]`);
/** Opens the page of a subpart with the numbered buttons, like a student. */
async function goTo(page: Page, part: string): Promise<Locator> {
  const p = panel(page, part);
  const lead = await p.getAttribute("data-page");
  await page.locator(`.question-nav .nav-btn[data-idx="${lead}"]`).first().click();
  await expect(p).toBeVisible();
  return p;
}
/** Types into a subpart's math field; "→" leaves a power, root or fraction. */
async function typeAnswer(page: Page, p: Locator, keys: string[], clear = false): Promise<void> {
  const field = p.locator("math-field.answer-textarea");
  await field.click();
  // Type once the field has the focus, as a person does after clicking into it.
  await expect.poll(() => field.evaluate(el => el === document.activeElement || el.matches(":focus-within"))).toBe(true);
  if (clear) { await page.keyboard.press("Control+A"); await page.keyboard.press("Backspace"); }
  for (const k of keys) {
    if (k === "→") await page.keyboard.press("ArrowRight");
    else await page.keyboard.type(k, { delay: 15 });
  }
}
async function answerOf(p: Locator): Promise<string> {
  return p.locator("math-field.answer-textarea").evaluate(el => (el as unknown as { value: string }).value);
}
/** "Show your work" → "Type solution": one step per line. */
async function writeWork(page: Page, p: Locator, lines: string[]): Promise<void> {
  const i = await p.getAttribute("data-qindex");
  const toggle = p.locator(`#workToggle_${i}`);
  if (!(await toggle.isChecked())) await toggle.check();
  await p.locator('.work-tab-btn[data-work-tab="type"]').click();
  for (let n = 0; n < lines.length; n++) {
    const inputs = p.locator(".type-step-input");
    if ((await inputs.count()) <= n) await p.locator(`.type-step-add[data-qindex="${i}"]`).click();
    await inputs.nth(n).fill(lines[n]);
  }
}

/** Waits for a reading; when the AI's reply could not be used the teacher presses "Try again" (twice at most). */
async function awaitReading(ready: Locator, timeout: number): Promise<void> {
  const retry = teacher.getByRole("button", { name: "Try again" });
  for (let n = 0; ; n++) {
    await expect(ready.or(retry)).toBeVisible({ timeout });
    if (!(await retry.isVisible())) return;
    expect(real, "only the real AI can send an unusable reply").toBe(true);
    record.readingRetries = n + 1;
    if (n >= 2) throw new Error("the AI reading failed three times");
    await retry.click();
  }
}

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await newPage();
});
test.afterAll(async () => {
  await teacher?.context().close();
  await mock("/__reset");
  if (real) { mkdirSync(shots, { recursive: true }); writeFileSync(resolve(shots, "real-ai-summary.json"), JSON.stringify(record, null, 2)); }
});

// ── 1. Sign-in ─────────────────────────────────────────────────────────────────────────────────────────────────
test("the login form keeps its reCAPTCHA v3: a low score is refused; a wrong password is still wrong; then the teacher is in", async () => {
  // The mock's siteverify scores the sign-in (set directly: also when the AI is real).
  const score = async (s: number) => expect((await fetch(`${mockAi}/__script`, { method: "POST",
    headers: { "Content-Type": "application/json" }, body: JSON.stringify({ recaptchaScore: s }) })).ok).toBe(true);
  await stubRecaptchaV3(teacher);
  await teacher.goto("/Auth/Login");
  await expect(teacher.locator(".g-recaptcha, iframe[title='reCAPTCHA']")).toHaveCount(0);   // nothing to tick
  await expect(teacher.locator("#recaptchaToken")).toHaveCount(1);

  // Google scores this sign-in as a bot: refused, even with the right password.
  await score(0.1);
  await teacher.getByLabel("Email").fill(accounts.teacher.email);
  await teacher.getByLabel("Password").fill(accounts.teacher.password);
  await teacher.getByRole("button", { name: "Sign in" }).click();
  await expect(teacher.getByText("We couldn't confirm the sign-in was made by a person. Please try again.")).toBeVisible();
  await expect(teacher).toHaveURL(/\/Auth\/Login/i);
  await score(0.9);

  // A person with a wrong password is still told the password is wrong.
  await teacher.getByLabel("Email").fill(accounts.teacher.email);
  await teacher.getByLabel("Password").fill("not-the-password");
  await teacher.getByRole("button", { name: "Sign in" }).click();
  await expect(teacher.getByText("Invalid email or password.")).toBeVisible();

  await signInWithCaptcha(teacher, accounts.teacher.email, accounts.teacher.password);
  await expect(teacher.locator("body")).toContainText(/Dashboard|Classes/);
});

// ── 2. The teacher prepares the work ───────────────────────────────────────────────────────────────────────────
test("teacher: imports the question paper and mark scheme, saves the 21 subparts, sets and assigns the homework", async () => {
  test.setTimeout(real ? 1_800_000 : 300_000);
  const wait = real ? 900_000 : 60_000;
  await mock("/__reset");
  await mock("/__script", { cambridgePaperReply: paperReply, cambridgeSchemeReply: schemeReply, answerRules });

  invite = await createClass(teacher, className);

  await teacher.goto("/CambridgeImport");
  await teacher.locator('#paperUploadForm input[type="file"]').setInputFiles(paperFile("qp"));
  await teacher.locator('#paperUploadForm button[type="submit"]').click();
  await teacher.waitForURL(/CambridgeImport\/[0-9a-f-]+\/Paper/);
  importId = teacher.url().match(/CambridgeImport\/([0-9a-f-]+)/)![1];
  const result = teacher.locator("#importGameModal [data-game-result]");
  await awaitReading(teacher.locator("[data-part]").first().or(result), wait);
  if (await result.isVisible()) await result.click();
  if (real) {
    await expect.poll(() => teacher.locator("[data-part]").count(), { timeout: wait }).toBeGreaterThan(10);
    record.partsRead = await teacher.locator("[data-part]").evaluateAll(l => l.map(e => e.getAttribute("data-part")));
    strict(record.partsRead, "subparts read by the AI").toEqual(parts.map(p => p.number));
  } else await expect(teacher.locator("[data-part]")).toHaveCount(parts.length, { timeout: wait });
  // The figures of questions 2 and 11 are cut out of the paper in the teacher's browser and uploaded.
  for (const key of ["q2", "q11"]) {
    const figure = () => teacher.request.get(`/CambridgeImport/${importId}/Figure/${key}`).then(r => r.status());
    if (real) { await expect.poll(figure, { timeout: 30_000 }).toBe(200).catch(() => undefined); record[`figure ${key}`] = await figure(); }
    else await expect.poll(figure, { timeout: 30_000 }).toBe(200);
  }

  await teacher.locator("#continueToMarkScheme").click();
  await teacher.locator('#schemeUploadForm input[type="file"]').setInputFiles(paperFile("ms"));
  await teacher.locator("#uploadScheme").click();
  const schemeResult = teacher.locator("#importGameModal [data-game-result]");
  await awaitReading(teacher.locator("#schemeSummary").or(schemeResult), wait);
  if (await schemeResult.isVisible()) await schemeResult.click();
  await expect(teacher.locator("#schemeSummary")).toBeVisible({ timeout: wait });
  if (real) record.schemeMatched = await teacher.locator("#schemeSummary [data-matched]").innerText();
  else await expect(teacher.locator("#schemeSummary [data-matched]")).toHaveText(String(parts.length));

  await teacher.locator("#continueToReview").click();
  if (real) {
    // What the AI could not settle is looked at part by part, as a teacher does, and confirmed.
    if (await teacher.locator("#selectAllMatched").count()) {
      await teacher.locator("#selectAllMatched").check();
      await teacher.locator("#confirmSelected").click();
    }
    const reasons: Record<string, string> = {};
    for (const number of await teacher.locator("#partList tr[data-row]").evaluateAll(l => l.map(e => e.getAttribute("data-row")!))) {
      const row = teacher.locator(`#partList tr[data-row="${number}"]`);
      if ((await row.getAttribute("data-status")) === "Confirmed") continue;
      await row.locator("a").click();
      reasons[number] = (await teacher.locator("#reviewReason").innerText().catch(() => "")).trim();
      if (await teacher.locator("#formatQuestion").count()) await teacher.locator("#saveFormat").click();
      if (await teacher.locator("#confirmPart").isEnabled()) await teacher.locator("#confirmPart").click();
    }
    record.needsReview = reasons;
    await teacher.locator("#saveConfirmed").click();
    record.saved = await teacher.locator("#finishCounts").innerText();
  } else {
    await teacher.locator("#selectAllMatched").check();
    await expect(teacher.locator("#confirmSelected")).toContainText(`Confirm ${parts.length} selected`);
    await teacher.locator("#confirmSelected").click();
    await teacher.locator("#saveConfirmed").click();
    await expect(teacher.locator("#finishCounts")).toHaveText(`${parts.length} parts saved · 0 waiting for review`);
  }

  // Homework, one attempt; the AI tutor may help but never give the final answer (the default).
  assignmentId = await createDraftAssignment(teacher, title, className);
  await teacher.goto(`/Assignments/Edit/${assignmentId}?tab=settings`);
  await teacher.locator("#settingsTypeSelect").selectOption("1");
  await teacher.locator("#settingsDeadlineInput").fill("2099-01-01T12:00");     // homework needs a deadline
  await teacher.locator('#settingsForm input[name="maxAttempts"]').fill("1");
  await expect(teacher.locator('#settingsForm input[name="allowSolutionReveal"]')).not.toBeChecked();
  await teacher.locator('#settingsForm button[type="submit"]').click();
  await expect(teacher).toHaveURL(/\/Assignments\/?(\?.*)?$/);
  await teacher.goto(`/Assignments/Edit/${assignmentId}?tab=settings`);
  await expect(teacher.locator("#settingsTypeSelect"), "saved as homework").toHaveValue("1");

  // Import from Content Library: this paper, all of it.
  await teacher.goto(`/Assignments/Edit/${assignmentId}`);
  await teacher.locator('button[onclick="openAddPanel()"]:visible').first().click();
  await teacher.locator('#addPanel button[onclick="openLibraryModal()"]').click();
  await expect(teacher.locator("#libraryModal .lib-question-item").first()).toBeVisible();
  await teacher.locator("#libPaper").selectOption(paper.code);
  await teacher.locator("#libYear").selectOption(String(paper.year));
  if (real) await expect(teacher.locator("#libCounter")).not.toHaveText("0 questions");
  else await expect(teacher.locator("#libCounter")).toHaveText(`${parts.length} questions`);
  await teacher.locator("#libSelectAll").check();
  await teacher.locator("#libAddBtn").click();
  await expect(teacher).toHaveURL(new RegExp(`/Assignments/Edit/${assignmentId}`, "i"));
  await expect.poll(() => teacher.locator(".question-card").count(), { timeout: 30_000 }).toBeGreaterThanOrEqual(parts.length);
  await shot(teacher, "01-teacher-assignment-editor");
});

test("students: the seeded student and a second student join the class; the homework is assigned to both", async () => {
  const student = await newPage();
  await signInWithCaptcha(student, accounts.student.email, accounts.student.password);
  await joinClass(student, invite, className);
  await student.context().close();

  const other = await newPage();
  await other.goto("/Auth/StudentRegister");
  await other.locator('input[name="inviteCode"]').fill(invite);
  await other.locator('input[name="fullName"]').fill(second.name);
  await other.locator('input[name="email"]').fill(second.email);
  await other.locator('input[name="password"]').fill(second.password);
  await other.locator('input[name="confirmPassword"]').fill(second.password);
  await other.locator('button[type="submit"]').click();
  await other.context().close();

  await teacher.goto(`/Assignments/Edit/${assignmentId}`);          // the class now has its two students
  expect(await assignTo(teacher, assignmentId)).toContain("Assigned to 2 students");
});

// ── 3. The student works on the paper ──────────────────────────────────────────────────────────────────────────
let student: Page;

test("student: opens the work from the assigned list; formulas, numbering, marks, shared text and figures; no answers", async () => {
  student = await newPage();
  await signInWithCaptcha(student, accounts.student.email, accounts.student.password);
  await student.goto("/Student/Assignments");
  const item = student.locator(`[data-work-item][data-assignment="${assignmentId}"]`);
  await expect(item).toContainText(title);
  await item.locator("[data-primary]").click();
  await expect(student).toHaveURL(/TakeAssignment/i);
  await expect(student.locator("#assignmentForm")).toBeVisible();

  // Every subpart is there with its Cambridge label and its marks, in paper order.
  const labels = await student.locator('.question-panel[data-header="false"]').evaluateAll(list => list.map(el => el.getAttribute("data-label")));
  seenLabels = labels.map(String);
  strict(labels, "numbering on the student's page").toEqual(parts.map(p => label(p.number)));
  for (const p of parts) {
    if (real && !(await panel(student, p.number).count())) continue;
    await strict(panel(student, p.number).locator(".question-header")).toContainText(`[${p.marks} mark${p.marks === 1 ? "" : "s"}]`);
  }
  // Formulas are typeset (no $…$ or LaTeX left), the shared text and figure of question 2 come with it.
  for (const lead of await student.locator(".question-nav .nav-btn[data-idx]").evaluateAll(list => list.map(el => el.getAttribute("data-idx")))) {
    await student.locator(`.question-nav .nav-btn[data-idx="${lead}"]`).first().click();
    const text = await student.locator(".question-panel.active, .question-panel:visible").allInnerTexts();
    expect(text.join("\n"), `page ${lead}`).not.toMatch(/\$|\\frac|\\sqrt|\\begin|\\theta/);
  }
  const q2 = await goTo(student, "2(a)");
  await expect(student.locator(`.question-panel[data-page="${await q2.getAttribute("data-page")}"]`).first()).toContainText("An arc with centre");
  const figure = student.locator('.question-panel img[alt="Diagram"]:visible');
  await expect(figure).toHaveCount(1);
  expect(await figure.evaluate(img => (img as HTMLImageElement).naturalWidth), "the figure loads").toBeGreaterThan(50);
  await expect(student.locator(".katex:visible").first()).toBeVisible();
  // Nothing of the answer key or the mark scheme is in the page before hand-in.
  const html = await student.content();
  if (!real) for (const s of secrets) expect(html, `answer key text "${s}"`).not.toContain(s);
  else for (const s of ["Expected answer", "markScheme", "answerKey"]) expect(html, `"${s}" in the page`).not.toContain(s);
  await shot(student, "02-student-workspace");
});

test("student: answers every subpart — typed maths, written working, a photo of working; moves around and changes an answer", async () => {
  test.setTimeout(300_000);
  await mock("/__script", { ocr: { detectedProblem: "", steps: [{ number: 1, text: "$3x^{2} - 6x = 0$" }, { number: 2, text: "$x = 0$ or $x = 2$" }] } });
  for (const a of mainStudent) {
    if (real && !(await panel(student, a.part).count())) { (record.notFound ??= [] as string[]) && (record.notFound as string[]).push(a.part); continue; }
    const p = await goTo(student, a.part);
    if (a.keys) await typeAnswer(student, p, a.keys);
    if (a.work) await writeWork(student, p, a.work);
  }
  // What was typed is in each box before anything else happens.
  for (const a of mainStudent.filter(x => x.keys)) {
    if (real && !(await panel(student, a.part).count())) continue;
    expect((await answerOf(panel(student, a.part))).length, `${a.part} typed`).toBeGreaterThan(0);
  }
  // Change of mind on 2(b): first a slip, then the right value.
  const b = await goTo(student, "2(b)");
  await typeAnswer(student, b, ["6.43"], true);
  await typeAnswer(student, b, ["6.34"], true);
  // A photo of the working for question 1 (a synthetic picture of the working, E2E/fixtures/solution-9709-12-q1.png).
  const one = await goTo(student, "1");
  const i = await one.getAttribute("data-qindex");
  const toggle = one.locator(`#workToggle_${i}`);
  if (!(await toggle.isChecked())) await toggle.check();
  await one.locator('.work-tab-btn[data-work-tab="upload"]').click();
  await student.evaluate(() => {
    const w = window as unknown as { __hw: boolean };
    w.__hw = false;
    document.getElementById("hwModal")!.addEventListener("shown.bs.modal", () => { w.__hw = true; }, { once: true });
  });
  await one.locator(`[data-hw-open][data-qindex="${i}"]`).click();
  await student.waitForFunction(() => (window as unknown as { __hw: boolean }).__hw);
  await student.locator("#hwFileInput").setInputFiles(resolve(fixtures, "solution-9709-12-q1.png"));
  await student.locator("#hwCropUseFullBtn").click();
  await student.locator("#hwAnalyzeBtn").click();
  await expect(student.locator("#hwStage-edit")).toBeVisible({ timeout: 30_000 });
  // The photo is read into steps the student can check and correct before they are marked.
  const read = student.locator("#hwStepsList .hw-step-input");
  if (!real) await expect(read).toHaveCount(2);
  if (real) {
    await expect.poll(() => read.count()).toBeGreaterThan(0);
    record.photoReadAs = await read.evaluateAll(list => list.map(el => (el as HTMLInputElement).value));
  } else expect(await read.evaluateAll(list => list.map(el => (el as HTMLInputElement).value))).toEqual(["3x² − 6x = 0", "x = 0 or x = 2"]);
  await student.locator("#hwSubmitBtn").click();
  await expect(student.locator("#hwStage-results")).toBeVisible({ timeout: 60_000 });
  await student.locator("#hwModal .btn-close").click();

  await expect(student.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 20_000 });
  await shot(student, "03-student-answers");
});

test("student: after a reload every answer, the working and the photo come back as saved", async () => {
  await student.reload();
  await expect(student.locator("#assignmentForm")).toBeVisible();
  for (const a of mainStudent.filter(x => x.keys)) {
    if (real && !(await panel(student, a.part).count())) continue;
    const p = panel(student, a.part);
    const value = (await answerOf(p)).replace(/\\left|\\right|\s/g, "");
    expect(value.length, `${a.part} restored`).toBeGreaterThan(0);
  }
  expect((await answerOf(panel(student, "2(b)"))).trim()).toBe("6.34");
  const proof = await goTo(student, "5(a)");
  await expect(proof.locator(".type-step-input").first()).toHaveValue(mainStudent.find(x => x.part === "5(a)")!.work![0]);
  await expect(panel(student, "10(b)").locator("math-field.answer-textarea")).toHaveJSProperty("value", "");
});

test("student: the AI tutor gives a hint and the work carries on; it is told never to give the final answer", async () => {
  await mock("/__script", { tutorChunks: ["Start by expanding ", "the bracket and then ", "set the derivative to zero."] });
  await goTo(student, "8(a)");
  await student.locator('button[onclick="openTutorial()"]').first().click();
  await student.locator('#tutorialPanel .mode-btn[data-mode="hint"]').click();
  if (real) {
    // A real hint arrives (streamed) and is not the "couldn't reach the tutor" fallback.
    await expect.poll(() => student.locator("#tutorialMessages").innerText(), { timeout: 90_000 }).toMatch(/\w{4,}[\s\S]{40,}/);
    await student.waitForTimeout(4000);
    record.hint = await student.locator("#tutorialMessages").innerText();
    expect(String(record.hint)).not.toContain("couldn't reach the tutor");
  } else {
    await expect(student.locator("#tutorialMessages")).toContainText("set the derivative to zero.", { timeout: 20_000 });
    const asked = await mockRequests("tutor");
    expect(asked.length).toBeGreaterThan(0);
    expect(asked.at(-1)!.system).toContain("Do NOT reveal the answer");
    // The tutor is told the question by the number the student sees, with its shared text — not "Q22".
    expect(asked.at(-1)!.system).toContain("The student is working on question 8a:");
    expect(asked.at(-1)!.system).not.toMatch(/Q(1[2-9]|2\d)/);
  }
  await student.locator("#tutorialPanel .close-btn").click();
  // Back to the paper: an answer can still be typed after the hint.
  const p = await goTo(student, "8(b)");
  await expect(p.locator("math-field.answer-textarea")).toBeVisible();
});

test("student: the connection drops after a save — the change waits on the device and reaches the account when back", async () => {
  // The page was reloaded: it says it continues the saved work.
  await expect(student.locator("#draftStatus")).toContainText(/Continuing your saved work|Saved to your account/);
  const context: BrowserContext = student.context();
  await context.setOffline(true);
  const p = await goTo(student, "10(a)");
  await typeAnswer(student, p, ["38"], true);       // the same value, typed again while offline
  await typeAnswer(student, p, ["38.0"], true);
  await expect(student.locator("#draftStatus")).toContainText("Offline", { timeout: 15_000 });
  await shot(student, "04-student-offline", false);
  await context.setOffline(false);
  await expect(student.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 20_000 });
  await student.reload();
  expect((await answerOf(panel(student, "10(a)"))).trim()).toBe("38.0");
  // Back to the planned answer.
  await typeAnswer(student, await goTo(student, "10(a)"), ["38"], true);
  await expect(student.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 20_000 });
});

test("second student: answers two subparts and leaves without handing in", async () => {
  const other = await newPage();
  await signInWithCaptcha(other, second.email, second.password);
  await other.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
  await typeAnswer(other, await goTo(other, "1"), ["(0,9) max"]);
  await typeAnswer(other, await goTo(other, "2(a)"), ["18.8"]);
  await expect(other.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 20_000 });
  await other.context().close();
});

test("student: Submit warns about the empty 10(b); a double click and a reload still make one hand-in", async () => {
  await student.getByRole("button", { name: "Submit Assignment" }).click();
  await expect(student.locator("#submitConfirmModal")).toBeVisible();
  // The empty part is named; 20 of the 21 are answered (written proofs by their working, 1 also by a photo).
  await expect(student.locator("#submitMissing li").filter({ hasText: "has no answer" })).toHaveText(["Question 10b has no answer yet."]);
  const total = real ? seenLabels.length : parts.length;
  await strict(student.locator("#submitSummary")).toContainText(`${total - 1} of ${total} questions answered`);
  await shot(student, "05-student-submit-confirm", false);
  await student.locator("#confirmSubmitBtn").dblclick();
  await expect(student).toHaveURL(/AssignmentResult|WorkSubmitted/i, { timeout: 30_000 });
  resultUrl = student.url();
  await expect(student.locator("body")).toContainText(/submitted|handed in/i);
  await shot(student, "06-student-submitted");
  await student.reload();
  await student.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
  await expect(student.locator("body")).toContainText(/already|submitted|no attempts left|View result/i);
});

// ── 4. The teacher sees the hand-in ────────────────────────────────────────────────────────────────────────────
test("teacher: counters, recipients and review queue agree — Submitted + Needs review, the other student in progress", async () => {
  await teacher.goto(`/Assignments/Details/${assignmentId}`);
  const counter = (key: string) => teacher.locator(`[data-counter="${key}"] .counter-value`);
  await expect(counter("all")).toHaveText("2");
  await expect.poll(() => counter("submitted").innerText(), { timeout: 30_000 }).toBe("1");
  await expect(counter("not-submitted")).toHaveText("1");
  await expect(teacher.locator('[data-counter="submitted"] .counter-note')).toHaveText("1 submitted attempt");
  await expect(teacher.locator('[data-counter="not-submitted"] .counter-note')).toHaveText("1 in progress · 0 not started");

  const me = teacher.locator("#recipientTable tbody.recipient", { hasText: accounts.student.email });
  const other = teacher.locator("#recipientTable tbody.recipient", { hasText: second.email });
  await expect(me.locator(".state-badge")).toHaveText("Submitted");
  await expect(other.locator(".state-badge")).toHaveText("In progress");
  // The written proofs wait for the teacher: the hand-in needs review, never "pending" for ever.
  await expect.poll(() => me.locator(".review-cell").innerText(), { timeout: 60_000 }).toMatch(/Needs review/i);
  await expect(counter("needs-review")).toHaveText("1");
  // The counter cards filter the list in place (hidden rows stay in the page).
  const shown = (email: string) => teacher.locator("#recipientTable tbody.recipient:visible", { hasText: email });
  await teacher.locator('[data-counter="not-submitted"]').click();
  await expect(shown(accounts.student.email)).toHaveCount(0);
  await expect(shown(second.email)).toHaveCount(1);
  await teacher.locator('[data-counter="submitted"]').click();
  await expect(shown(accounts.student.email)).toHaveCount(1);
  await expect(shown(second.email)).toHaveCount(0);
  await teacher.locator('[data-counter="needs-review"]').click();
  await expect(shown(accounts.student.email)).toHaveCount(1);
  await shot(teacher, "07-teacher-assignment-details");
});

test("teacher: the hand-in shows its time, answers, working, photo, the tutor use and the marks; the proofs are marked by hand", async () => {
  await teacher.goto(`/Assignments/Details/${assignmentId}?tab=students`);
  await teacher.locator("#recipientTable tbody.recipient", { hasText: accounts.student.email }).getByRole("link", { name: "Review work" }).click();
  await expect(teacher).toHaveURL(/SubmissionDetail/i);
  const body = teacher.locator("body");
  await expect(body).toContainText("18.8");
  await expect(body).toContainText("6.34");
  await expect(body).toContainText(mainStudent.find(x => x.part === "11(a)")!.work![2]);
  await expect(teacher.locator('img[src*="/"]').filter({ hasNot: teacher.locator("[alt='Diagram']") }).first()).toBeVisible();
  // The marking before the teacher: every typed answer as the plan says, the proofs not marked yet.
  const marks = teacher.locator(".grade-points");
  if (real) {
    // The AI marks in the background after the hand-in: the page says so until it has finished.
    test.setTimeout(900_000);
    for (let i = 0; i < 60 && await teacher.locator("#aiStillMarking").count(); i++) {
      await teacher.waitForTimeout(10_000);
      await teacher.reload();
    }
    await expect(teacher.locator("#aiStillMarking")).toHaveCount(0);
  }
  await strict(marks).toHaveCount(parts.length);
  const auto = await marks.evaluateAll(list => list.map(e => Number((e as HTMLInputElement).value || 0)));
  if (real) record.aiMarks = Object.fromEntries(mainStudent.map((a, i) => [a.part, { planned: a.kind === "teacher" ? "teacher" : a.marks, ai: auto[i], kind: a.kind }]));
  // With the real AI the marks are recorded and compared in the summary, not asserted (its judgement can differ).
  if (!real) expect(auto, "marks per subpart, in paper order").toEqual(mainStudent.map(a => a.kind === "teacher" ? 0 : a.marks));
  await shot(teacher, "08-teacher-submission-before-marking");
  // The Activity tab: the tutor was opened and the one hint asked for is there, with the hand-in.
  await teacher.locator('#submissionTabs [data-tab="activity"]').click();
  await expect(teacher.locator('#activityCards [data-count="tutor-opened"]')).not.toHaveText("0");
  await expect(teacher.locator('#activityCards [data-count="hints"]')).toContainText("1");
  await expect(teacher.locator("#activityTable [data-activity-row]").filter({ hasText: /Hint requested/ })).toHaveCount(1);
  await expect(teacher.locator("#activityTable [data-activity-row].activity-submission")).toHaveCount(1);
  await shot(teacher, "08b-teacher-submission-activity");
  await teacher.locator('#submissionTabs [data-tab="answers"]').click();

  for (const a of mainStudent.filter(x => x.kind === "teacher")) {
    const index = await teacher.locator(`.grade-points`).evaluateAll((list, label) => {
      const el = list.find(x => x.closest("[data-label]")?.getAttribute("data-label") === label);
      return el ? el.getAttribute("data-idx") : null;
    }, a.part);
    const input = index ? teacher.locator(`.grade-points[data-idx="${index}"]`) : teacher.locator(".grade-points").nth(parts.findIndex(p => p.number === a.part));
    await input.fill(String(a.marks));
  }
  await teacher.locator('#gradeForm button[type="submit"]').first().click();
  await expect(teacher.getByText("Grades saved.")).toBeVisible();          // the page has come back with the marks
  const finalTotal = await teacher.locator(".grade-points").evaluateAll(l => l.reduce((s, e) => s + Number((e as HTMLInputElement).value || 0), 0));
  if (real) record.finalTotal = finalTotal;
  if (!real) expect(finalTotal).toBe(expectedTotal);
  await shot(teacher, "09-teacher-submission-marked");
});

test("student: sees the result once the teacher has marked it", async () => {
  await student.goto(resultUrl);
  if (real) record.studentResult = (await student.locator("body").innerText()).match(/Your result is ready: \d+%/)?.[0] ?? "not shown";
  if (real) await expect(student.locator("body")).toContainText("Your result is ready");
  else await expect(student.locator("body")).toContainText(`Your result is ready: ${Math.round(100 * expectedTotal / paper.totalMarks)}%`);
  await shot(student, "10-student-result");
});

// ── 5. Drawing, a phone, and a second attempt ──────────────────────────────────────────────────────────────────
// 9709/12 has no question to draw, so the sketch pad is checked on one synthetic TEST DATA question, imported and
// assigned the same way: practice with two attempts, answered on a phone.
let sketchAssignment = "";
const sketchTitle = `Sketch practice ${stamp.slice(-4)}`;
const standIn = (kind: "qp" | "ms") => ({
  name: `TEST-9709_13_w26_${kind}.pdf`, mimeType: "application/pdf",
  buffer: pdf([`TEST DATA\nCambridge International AS & A Level\nMATHEMATICS ${sketchPaper.code}\nPaper 1 Pure Mathematics 1 ${sketchPaper.session} ${sketchPaper.year}${kind === "ms" ? "\nMARK SCHEME" : ""}`, "page 2"])
});

test("teacher: a drawing question, practice with two attempts, assigned to the class", async () => {
  test.skip(real, "the synthetic drawing question needs a scripted reading");
  test.setTimeout(180_000);
  await mock("/__script", { cambridgePaperReply: sketchPaperReply, cambridgeSchemeReply: sketchSchemeReply,
                            sketchReply: { correct: true, marks: 3, confidence: 0.9, feedback: "Parabola with its vertex at (1, 2)." } });
  await teacher.goto("/CambridgeImport");
  await teacher.locator('#paperUploadForm input[type="file"]').setInputFiles(standIn("qp"));
  await teacher.locator('#paperUploadForm button[type="submit"]').click();
  await teacher.waitForURL(/CambridgeImport\/[0-9a-f-]+\/Paper/);
  const result = teacher.locator("#importGameModal [data-game-result]");
  await expect(teacher.locator("[data-part]").first().or(result)).toBeVisible({ timeout: 60_000 });
  if (await result.isVisible()) await result.click();
  await expect(teacher.locator('[data-part="1"] [data-drawn]')).toHaveText(/drawn answer/);
  await teacher.locator("#continueToMarkScheme").click();
  await teacher.locator('#schemeUploadForm input[type="file"]').setInputFiles(standIn("ms"));
  await teacher.locator("#uploadScheme").click();
  const again = teacher.locator("#importGameModal [data-game-result]");
  await expect(teacher.locator("#schemeSummary").or(again)).toBeVisible({ timeout: 60_000 });
  if (await again.isVisible()) await again.click();
  await teacher.locator("#continueToReview").click();
  // The teacher opens the one part, checks it and confirms it.
  await teacher.locator('#partList tr[data-row="1"] a').click();
  await teacher.locator("#confirmPart").click();
  await expect(teacher.locator('#partList tr[data-row="1"]')).toHaveAttribute("data-status", "Confirmed");
  await teacher.locator("#saveConfirmed").click();
  await expect(teacher.locator("#finishCounts")).toHaveText("1 part saved · 0 waiting for review");

  sketchAssignment = await createDraftAssignment(teacher, sketchTitle, className);
  await teacher.goto(`/Assignments/Edit/${sketchAssignment}?tab=settings`);
  await teacher.locator('#settingsForm input[name="maxAttempts"]').fill("2");
  // A practice without the AI Tutor (the setting a teacher uses for a test).
  await expect(teacher.locator("#settingsAiTutorCheck")).toBeChecked();             // on by default
  await teacher.locator("#settingsAiTutorCheck").uncheck();
  await teacher.locator('#settingsForm button[type="submit"]').click();
  await expect(teacher).toHaveURL(/\/Assignments\/?(\?.*)?$/);
  await teacher.goto(`/Assignments/Edit/${sketchAssignment}`);
  await teacher.locator('button[onclick="openAddPanel()"]:visible').first().click();
  await teacher.locator('#addPanel button[onclick="openLibraryModal()"]').click();
  await expect(teacher.locator("#libraryModal .lib-question-item").first()).toBeVisible();
  await teacher.locator("#libPaper").selectOption(sketchPaper.code);
  await expect(teacher.locator("#libCounter")).toHaveText("1 question");
  await teacher.locator("#libSelectAll").check();
  await teacher.locator("#libAddBtn").click();
  await expect.poll(() => teacher.locator(".question-card").count(), { timeout: 30_000 }).toBeGreaterThanOrEqual(1);
  expect(await assignTo(teacher, sketchAssignment)).toContain("Assigned to 2 students");
});

let phone: Page;
async function draw(page: Page, from: [number, number], to: [number, number]): Promise<void> {
  const canvas = page.locator(".question-panel:visible .sketch-widget canvas").first();
  // The pad is ready once its script has set up the canvas (800 px wide inside, scaled down on screen).
  await expect.poll(() => canvas.evaluate(c => (c as HTMLCanvasElement).width)).toBe(800);
  // In the middle of the screen, not under the sticky top bar; draw once it has stopped moving.
  await canvas.evaluate(el => el.scrollIntoView({ block: "center", behavior: "instant" as ScrollBehavior }));
  let box = (await canvas.boundingBox())!;
  await expect.poll(async () => { const now = (await canvas.boundingBox())!; const same = now.y === box.y; box = now; return same; }).toBe(true);
  const [sx, sy] = [box.x + box.width * from[0], box.y + box.height * from[1]];
  expect(await page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.tagName, [sx, sy]), "the stroke starts on the canvas").toBe("CANVAS");
  await page.mouse.move(sx, sy);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width * 0.5, box.y + box.height * 0.75, { steps: 8 });
  await page.mouse.move(box.x + box.width * to[0], box.y + box.height * to[1], { steps: 8 });
  await page.mouse.up();
  await expect(page.locator('input[id^="sketchpng_"]').first()).toHaveValue(/^data:image\/png;base64,/);
}

test("student on a phone: signs in, opens the work, draws the graph and hands it in; nothing is wider than the screen", async () => {
  test.skip(real, "the synthetic drawing question needs a scripted reading");
  phone = await newPage(390, 844);
  await signInWithCaptcha(phone, accounts.student.email, accounts.student.password);
  await phone.goto("/Student/Assignments");
  await phone.locator(`[data-work-item][data-assignment="${sketchAssignment}"] [data-primary]`).click();
  await expect(phone).toHaveURL(/TakeAssignment/i);
  const pad = phone.locator(".question-panel:visible .sketch-widget");
  await expect(pad).toHaveCount(1);
  // The AI Tutor is off for this work: no button, and a direct request is refused without reaching the AI.
  await expect(phone.locator("#aiTutorOff")).toBeVisible();
  await expect(phone.locator('button[onclick="openTutorial()"]:visible')).toHaveCount(0);
  const asked = (await mockRequests("tutor")).length;
  const token = await phone.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const direct = await phone.request.post("/Student/ChatStream", {
    headers: { "X-CSRF-TOKEN": token, "Content-Type": "application/json" },
    data: { mode: "solution", message: "Give me the answer", assignmentId: sketchAssignment, history: [] }
  });
  expect(direct.status(), "tutor refused").toBe(403);
  expect((await mockRequests("tutor")).length, "no AI call").toBe(asked);
  expect(await phone.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
  await draw(phone, [0.1, 0.2], [0.9, 0.2]);
  await expect(phone.locator('input[id^="sketchpng_"]')).toHaveValue(/^data:image\/png;base64,/);
  await shot(phone, "11-phone-sketch");
  const submit = phone.getByRole("button", { name: "Submit Assignment" });
  await submit.scrollIntoViewIfNeeded();
  await expect(submit).toBeVisible();
  await submit.click();
  await phone.locator("#confirmSubmitBtn").click();
  await expect(phone).toHaveURL(/AssignmentResult|WorkSubmitted/i, { timeout: 60_000 });
  await expect(phone.locator('img[alt^="Your drawing"]')).toBeVisible();
  await shot(phone, "12-phone-submitted");
});

test("a second attempt: while it is in progress the hand-in still counts as submitted; then 1 student, 2 attempts", async () => {
  test.skip(real, "the synthetic drawing question needs a scripted reading");
  // My work: the handed-in practice offers its second attempt.
  const item = phone.locator(`[data-work-item][data-assignment="${sketchAssignment}"]`).first();
  for (const section of ["todo", "feedback", "submitted"]) {
    await phone.goto(`/Student?section=${section}`);
    if (await item.count()) break;
  }
  await expect(item.locator("[data-status]")).toContainText(/Submitted/);           // the drawing waits for review
  await item.getByRole("link", { name: /Start attempt 2/ }).click();
  await expect(phone).toHaveURL(/TakeAssignment/i);
  await draw(phone, [0.15, 0.25], [0.85, 0.25]);
  await expect(phone.locator("#draftStatus")).toContainText("Saved to your account", { timeout: 20_000 });

  await teacher.goto(`/Assignments/Details/${sketchAssignment}`);
  const counter = (key: string) => teacher.locator(`[data-counter="${key}"] .counter-value`);
  const me = teacher.locator("#recipientTable tbody.recipient", { hasText: accounts.student.email });
  await expect(counter("submitted")).toHaveText("1");
  await expect(me.locator(".state-badge")).toHaveText("Submitted");
  await expect(me.locator(".submission-cell")).toContainText("new attempt started");

  await phone.getByRole("button", { name: "Submit Assignment" }).click();
  await phone.locator("#confirmSubmitBtn").click();
  await expect(phone).toHaveURL(/AssignmentResult|WorkSubmitted/i, { timeout: 60_000 });
  await phone.context().close();

  await teacher.reload();
  await expect(counter("submitted")).toHaveText("1");                                         // students
  await expect(teacher.locator('[data-counter="submitted"] .counter-note')).toHaveText("2 submitted attempts");
  await expect(me.locator(".submission-cell")).toContainText("2 attempts");
  await expect(counter("not-submitted")).toHaveText("1");                                     // the other student
  await shot(teacher, "13-teacher-two-attempts");
});
