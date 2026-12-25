import { expect, test, type Browser, type Page } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { mkdirSync } from "node:fs";
import { resolve } from "node:path";
import { accounts, assignTo, createClass, createDraftAssignment, signIn, signInAs, submitAssignment, unique } from "./helpers";

// The administrator's workspace, end to end, against the mock AI:
//  * an admin lands on Admin Overview after signing in and on "/", with the admin menu; teachers and students cannot
//    open /Admin or its actions by a direct link;
//  * a student copies 30 times, pastes (blocked), asks two hints (one given, one failing) and hands in while the AI is
//    slow and then fails: the work is saved "being marked", then "awaiting teacher review";
//  * repeating the very same Submit request is the same attempt; a second attempt is a new submission;
//  * the admin finds the work from Overview, the student's card and Student Activity, and the activity agrees with the
//    teacher's journal of the attempt; filters and pages; an empty class; phone width;
//  * deactivating the student ends their open session; restoring lets them back in; both are in the audit list.
test.describe.configure({ mode: "serial" });
// The admin workspace needs the seeded admin; the container run registers its accounts through the UI and has none
// (the "system" job runs on a seeded database instead).
test.skip(!process.env.E2E_ADMIN_PASSWORD, "Needs the seeded admin account (E2E_ADMIN_PASSWORD).");

const mockAi = process.env.E2E_MOCK_AI_URL ?? `http://127.0.0.1:${process.env.E2E_MOCK_AI_PORT ?? 5199}`;
const shots = process.env.E2E_SHOT_DIR;
const password = "Admin-View-123";
const stamp = unique("adm").replace(/\s/g, "");
const className = unique("Admin Algebra");
const emptyClassName = unique("Empty class");
const studentName = `Bekzod ${stamp.slice(-4)}`;
const studentEmail = `${stamp}.student@example.test`;

let browserRef: Browser;
let admin: Page;
let teacher: Page;
let student: Page;
let assignmentId = "";
let resultId = "";
let studentId = "";
let classId = "";
let emptyClassId = "";

async function mock(path: string, body?: unknown): Promise<void> {
  const r = await fetch(`${mockAi}${path}`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) });
  expect(r.ok, `mock AI ${path}`).toBe(true);
}
async function shot(page: Page, file: string, fullPage = true): Promise<void> {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.waitForTimeout(500);
  await page.screenshot({ path: resolve(shots, `${file}.png`), fullPage });
}
async function register(page: Page, name: string, email: string, invite?: string): Promise<void> {
  await page.goto(invite ? "/Auth/StudentRegister" : "/Auth/Register");
  if (invite) await page.locator('input[name="inviteCode"]').fill(invite);
  await page.locator('input[name="fullName"]').fill(name);
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await signIn(page, email, password);
}
const nav = (i: number) => student.locator(`.question-nav .nav-btn[data-idx="${i}"]`);
async function noSideScroll(page: Page): Promise<void> {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
}

test.beforeAll(async ({ browser }) => {
  browserRef = browser;
  teacher = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  teacher.on("dialog", d => void d.accept());
  admin = await (await browser.newContext({ viewport: { width: 1440, height: 900 } })).newPage();
  admin.on("dialog", d => void d.accept());
});
test.afterAll(async () => {
  await mock("/__reset");
  for (const p of [admin, teacher, student]) await p?.context().close();
});

test("an admin lands on Admin Overview with the admin menu; a page asked for before signing in opens after it", async () => {
  await admin.goto("/Admin/Users?role=Teacher");
  await expect(admin).toHaveURL(/\/Auth\/Login/);
  await admin.getByLabel("Email").fill(accounts.admin.email);
  await admin.getByLabel("Password").fill(accounts.admin.password);
  await admin.getByRole("button", { name: "Sign in" }).click();
  await expect(admin).toHaveURL(/\/Admin\/Users\?role=Teacher/);           // back to the page that was asked for

  await admin.goto("/");
  await expect(admin).toHaveURL(/\/Admin\/?$/);
  await expect(admin.getByRole("heading", { name: "Administration" })).toBeVisible();
  for (const item of ["Index", "Users", "Classes", "Activity", "Reports", "System", "Syllabus"])
    await expect(admin.locator(`[data-admin-menu="${item}"]`)).toBeVisible();
  // Only pages an administrator may open: no teacher pages (they are the Teacher role's), and A* Math to preview.
  const menu = admin.locator("#layout-menu");
  for (const href of ["/Classes", "/Classes/Students", "/Assignments", "/ContentLibrary", "/Analytics"])
    await expect(menu.locator(`a[href="${href}"]`)).toHaveCount(0);
  await expect(menu.locator('[data-menu="amath-pm1"] a')).toHaveAttribute("href", "/AMath?book=pm1");
  await expect(menu.locator('[data-menu="amath-ps1"] a')).toHaveAttribute("href", "/AMath?book=ps1");
  // Every item of the menu opens its own page, not the Overview again.
  for (const [item, path] of [["Users", /\/Admin\/Users$/], ["Classes", /\/Admin\/Classes$/], ["Activity", /\/Admin\/Activity$/],
                              ["Reports", /\/Admin\/Reports$/], ["System", /\/Admin\/System$/], ["Syllabus", /\/Syllabus$/]] as const) {
    await admin.locator(`[data-admin-menu="${item}"] a`).click();
    await expect(admin).toHaveURL(path);
  }
  await menu.locator('[data-menu="amath"] > a').click();                      // opens the Math materials group
  await menu.locator('[data-menu="amath-pm1"] a').click();
  await expect(admin).toHaveURL(/\/AMath\?book=pm1$/);
  await admin.goto("/");
  await expect(admin.locator("#adminMetrics [data-metric]")).toHaveCount(4);
  await expect(admin.locator("#adminScope")).toContainText("Tashkent time");
});

test("setup: a class, a student, two questions with pasting blocked and two attempts allowed", async () => {
  test.setTimeout(180_000);
  await mock("/__reset");
  await register(teacher, "Admin View Teacher", `${stamp}.teacher@example.test`);
  const invite = await createClass(teacher, className);
  await createClass(teacher, emptyClassName);
  student = await (await browserRef.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  student.on("dialog", d => void d.accept());
  await register(student, studentName, studentEmail, invite);

  assignmentId = await createDraftAssignment(teacher, `Admin quadratics ${stamp.slice(-4)}`, className);
  const token = await teacher.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  for (const q of [{ title: "Solve $x + 3 = 5$.", answerKey: "2" }, { title: "Solve $x^2 = 9$ for $x > 0$.", answerKey: "3" }]) {
    const r = await teacher.request.post(`/Assignments/AddQuestion/${assignmentId}`, {
      form: { questionJson: JSON.stringify({ id: randomUUID(), type: 0, difficulty: "Medium", ...q }), __RequestVerificationToken: token }
    });
    expect(r.ok()).toBe(true);
  }
  await teacher.goto(`/Assignments/Edit/${assignmentId}?tab=settings`);
  await teacher.locator("#settingsPasteCheck").check();
  await teacher.locator('#settingsForm input[name="maxAttempts"]').fill("2");
  await teacher.locator('#settingsForm button[type="submit"]').click();
  await expect(teacher.locator(".alert-success").first()).toBeVisible();
  await teacher.goto(`/Assignments/Edit/${assignmentId}`);
  expect(await assignTo(teacher, assignmentId)).toContain("Assigned to 1 student");
});

test("teachers and students cannot open the admin pages or use its actions by a direct link", async () => {
  for (const page of [teacher, student]) {
    for (const path of ["/Admin", "/Admin/Users", "/Admin/Account/" + randomUUID(), "/Admin/Activity", "/Admin/Reports", "/Admin/System", "/Admin/Submissions", "/Admin/Classes"]) {
      const r = await page.request.get(path, { maxRedirects: 0 });
      expect([302, 403], `${path}`).toContain(r.status());
      if (r.status() === 302) expect(r.headers()["location"]).toMatch(/\/Auth\/Login/);
    }
  }
  // A valid anti-forgery token from the student's own page does not make the action theirs.
  await student.goto("/Student");
  const token = await student.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  for (const path of ["/Admin/Deactivate", "/Admin/ResetPassword"]) {
    const r = await student.request.post(path, { form: { userId: randomUUID(), newPassword: "Hacked-Pass-123", __RequestVerificationToken: token }, maxRedirects: 0 });
    expect([302, 403]).toContain(r.status());
    if (r.status() === 302) expect(r.headers()["location"]).toMatch(/\/Auth\/Login/);
  }
  // The teacher keeps their own menu.
  await teacher.goto("/");
  await expect(teacher.locator("#adminMenu")).toHaveCount(0);
});

test("the student works and hands in while the AI is slow: the work is saved and shown as being marked, then awaiting review", async () => {
  test.setTimeout(180_000);
  await student.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
  // 30 copies in question 1 (as the browser reports them), then a blocked paste in question 2.
  await student.locator('.question-panel[data-qindex="0"]').evaluate(el => {
    for (let i = 0; i < 30; i++) el.dispatchEvent(new ClipboardEvent("copy", { bubbles: true, cancelable: true }));
  });
  await student.locator('.question-panel[data-qindex="0"] .answer-textarea').first().fill("2");
  await nav(1).click();
  await student.locator('.question-panel[data-qindex="1"] .answer-textarea').first().evaluate(el =>
    el.dispatchEvent(new ClipboardEvent("paste", { bubbles: true, cancelable: true, composed: true })));
  await expect(student.locator('.question-panel[data-qindex="1"] .paste-blocked-note')).toBeVisible();
  // A hint that is given (Q2), then one that fails (Q1).
  await student.locator('button[onclick="openTutorial()"]').first().click();
  await expect(student.locator("#tutorialMessages")).not.toBeEmpty({ timeout: 20_000 });
  await student.waitForTimeout(800);
  await student.evaluate(() => (window as unknown as { closeTutorial: () => void }).closeTutorial());
  await mock("/__script", { tutorStatus: 503 });
  await nav(0).click();
  await student.locator('button[onclick="openTutorial()"]').first().click();
  await expect(student.locator("#tutorialMessages")).toContainText(/unavailable|couldn't|error/i, { timeout: 20_000 });
  await student.evaluate(() => (window as unknown as { closeTutorial: () => void }).closeTutorial());
  await nav(1).click();
  await student.locator('.question-panel[data-qindex="1"] .answer-textarea').first().fill("x = 3 because 3 squared is 9");

  // The AI checks Q2 slowly and then fails: the hand-in is saved first, the marks after.
  await mock("/__script", { tutorStatus: null, answerDelayMs: 12_000, answerStatus: 500 });
  let submitBody: Buffer | null = null, submitType = "", submitUrl = "";
  student.on("request", r => {
    if (r.method() === "POST" && /\/Student\/Submit/i.test(r.url()) && !submitBody) {
      submitBody = r.postDataBuffer(); submitType = r.headers()["content-type"] ?? ""; submitUrl = r.url();
    }
  });
  await submitAssignment(student);
  await expect(student).toHaveURL(/AssignmentResult/i, { timeout: 30_000 });
  resultId = new URL(student.url()).searchParams.get("resultId")!;

  // While the AI works: saved, "being marked", not yet visible to the student.
  await admin.goto(`/Admin/Submissions?state=marking`);
  const marking = admin.locator(`#submissionTable tr[data-result="${resultId}"]`);
  await expect(marking).toBeVisible();
  await expect(marking.locator("[data-review-state]")).toHaveText("Being marked by AI");
  await expect(marking.locator("[data-visible]")).toHaveAttribute("data-visible", "no");
  studentId = (await marking.locator('a[href*="/Admin/Account/"]').first().getAttribute("href"))!.match(/Account\/([0-9a-f-]+)/)![1];

  // The AI failed: the work waits for the teacher.
  await expect.poll(async () => {
    await admin.goto(`/Admin/Submissions?state=review&studentId=${studentId}`);
    return admin.locator(`#submissionTable tr[data-result="${resultId}"]`).count();
  }, { timeout: 40_000 }).toBe(1);
  await expect(admin.locator(`#submissionTable tr[data-result="${resultId}"] [data-review-state]`)).toHaveText("Awaiting teacher review");

  // The very same Submit request again (a retry after a lost answer): the same attempt, nothing new.
  expect(submitBody, "the Submit request was seen").not.toBeNull();
  const replay = await student.request.post(submitUrl, {
    headers: { "content-type": submitType, "X-Requested-With": "fetch", Accept: "application/json" }, data: submitBody!
  });
  expect(replay.ok()).toBe(true);
  expect((await replay.json()).resultUrl).toContain(resultId);
  await mock("/__reset");
});

test("a second attempt is a second submission; the repeated request was not", async () => {
  test.setTimeout(120_000);
  await student.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
  await student.locator('.question-panel[data-qindex="0"] .answer-textarea').first().fill("2");
  await nav(1).click();
  await student.locator('.question-panel[data-qindex="1"] .answer-textarea').first().fill("3");
  await submitAssignment(student);
  await expect(student).toHaveURL(/AssignmentResult/i, { timeout: 30_000 });

  await admin.goto(`/Admin/Submissions?studentId=${studentId}`);
  await expect(admin.locator("#submissionTable tbody tr")).toHaveCount(2);
  await expect(admin.locator("#submissionTable tbody tr").filter({ hasText: "#1" })).toHaveCount(1);
  await expect(admin.locator("#submissionTable tbody tr").filter({ hasText: "#2" })).toHaveCount(1);
});

test("Overview: the numbers, the chart and Needs attention open the matching lists", async () => {
  await admin.goto("/Admin");
  classId = (await admin.locator("#classId option", { hasText: className }).getAttribute("value"))!;
  emptyClassId = (await admin.locator("#classId option", { hasText: emptyClassName }).getAttribute("value"))!;
  await admin.locator("#classId").selectOption(classId);
  await expect(admin).toHaveURL(new RegExp(`classId=${classId}`));
  const value = (k: string) => admin.locator(`[data-metric="${k}"] [data-metric-value]`);
  await expect(value("students")).toHaveText("1");
  await expect(value("active")).toHaveText("1");
  await expect(value("submissions")).toHaveText("2");
  await expect(value("review")).toHaveText("1");
  await expect(admin.locator("#reviewByTeacher")).toContainText("Admin View Teacher");
  await expect(admin.locator("#recentActivity [data-recent-row]").first()).toContainText(studentName);
  await expect(admin.locator("#dayChart")).toBeVisible();
  await shot(admin, "admin-overview");

  // Each card opens its list, filtered the same way.
  await admin.locator('[data-metric="submissions"]').click();
  await expect(admin).toHaveURL(/\/Admin\/Submissions\?/);
  await expect(admin.locator("#submissionTable tbody tr")).toHaveCount(2);
  await admin.goBack();
  await admin.locator('[data-metric="review"]').click();
  await expect(admin.locator("#submissionTable tbody tr")).toHaveCount(1);
  await admin.goBack();
  await admin.locator('[data-metric="active"]').click();
  await expect(admin.locator("#userTable tbody tr")).toHaveCount(1);
  await expect(admin.locator("#userTable")).toContainText(studentEmail);
  // Today's bar opens today's hand-ins (the table lists the chart's numbers).
  await admin.goto(`/Admin?period=today&classId=${classId}`);
  await admin.locator("#submissionsByDay details summary").click();
  await admin.locator("#dayTable tbody tr").last().locator("a").click();
  await expect(admin.locator("#submissionTable tbody tr")).toHaveCount(2);

  // A class with no work at all: "no data", not a chart of zeros.
  await admin.goto(`/Admin?classId=${emptyClassId}`);
  await expect(admin.locator('[data-chart-state="no-data"]')).toBeVisible();
  await expect(admin.locator('[data-metric="submissions"] [data-metric-value]')).toHaveText("0");
});

test("Users → the student's card: classes, last sign-in, and hand-in, review and visibility as separate facts", async () => {
  await admin.goto("/Admin/Users");
  await admin.locator("#q").fill(studentEmail);
  await admin.locator('#userFilters button[type="submit"]').click();
  await expect(admin.locator("#userTable tbody tr")).toHaveCount(1);
  await admin.locator("#userTable tbody tr a").first().click();
  await expect(admin).toHaveURL(new RegExp(`/Admin/Account/${studentId}`));
  await expect(admin.locator("#accountClasses")).toContainText(className);
  await expect(admin.locator('[data-fact="last-login"]')).not.toHaveText("Never");
  await expect(admin.locator('[data-fact="submitted"]')).toHaveText("2");
  await expect(admin.locator('[data-fact="review"]')).toHaveText("1");
  await shot(admin, "admin-student-card");

  await admin.locator('#accountTabs [data-tab="work"]').click();
  const first = admin.locator(`#accountWork tr[data-attempt="1"]`);
  await expect(first.locator("[data-submitted]")).toHaveAttribute("data-submitted", "yes");
  await expect(first.locator("[data-review-state]")).toHaveText("Awaiting teacher review");
  await expect(first.locator("[data-visible]")).toHaveAttribute("data-visible", "no");
  await expect(admin.locator(`#accountWork tr[data-attempt="2"] [data-visible]`)).toHaveAttribute("data-visible", "yes");
  await shot(admin, "admin-student-work");

  // Role and class filters, and the role counts.
  await admin.goto(`/Admin/Users?role=Teacher&classId=${classId}`);
  await expect(admin.locator("#userTable tbody tr")).toHaveCount(1);
  await expect(admin.locator("#userTable")).toContainText("Admin View Teacher");
});

test("Student Activity: every action once, with its source; filters and pages; it matches the teacher's journal", async () => {
  await admin.goto(`/Admin/Activity?studentId=${studentId}`);
  await expect(admin.locator("#studentFilter")).toContainText(studentName);
  await expect(admin.locator('[data-total="copy"]')).toHaveText("30");
  await expect(admin.locator('[data-total="paste"]')).toHaveText("1");
  await expect(admin.locator('[data-total="hints"]')).toHaveText("1 given / 2 requested");
  await expect(admin.locator('[data-total="submissions"]')).toHaveText("2");
  // 30 copies + paste + 2 tutor openings + 2 hints + 2 hand-ins = 37 rows over two pages.
  await expect(admin.locator("[data-pager-summary]")).toContainText("of 37");
  await expect(admin.locator("#activityTable [data-activity-row]")).toHaveCount(25);
  const page1 = await admin.locator("#activityTable [data-activity-row] td:first-child").allInnerTexts();
  await shot(admin, "admin-student-activity");
  await admin.locator('.pagination a[rel="next"]').click();
  await expect(admin.locator("#activityTable [data-activity-row]")).toHaveCount(12);
  expect(page1.length + 12).toBe(37);

  // Sources: the browser observes copy and paste; the server records hints and hand-ins.
  await admin.goto(`/Admin/Activity?studentId=${studentId}&kind=paste`);
  const paste = admin.locator("#activityTable [data-activity-row]");
  await expect(paste).toHaveCount(1);
  await expect(paste.locator("[data-outcome]")).toHaveText("Blocked");
  await expect(paste).toHaveAttribute("data-source", "browser");
  await admin.goto(`/Admin/Activity?studentId=${studentId}&kind=hint`);
  await expect(admin.locator("#activityTable [data-activity-row]")).toHaveCount(2);
  await expect(admin.locator('#activityTable [data-activity-row][data-source="server"] [data-outcome]', { hasText: "Hint given" })).toHaveCount(1);
  await admin.goto(`/Admin/Activity?studentId=${studentId}&kind=submission`);
  await expect(admin.locator('#activityTable [data-activity-row][data-source="submission"]')).toHaveCount(2);
  await admin.goto(`/Admin/Activity?studentId=${studentId}&outcome=error`);
  await expect(admin.locator("#activityTable [data-activity-row]")).toHaveCount(1);

  // The same attempt in the teacher's journal: the same counts.
  await teacher.goto(`/Assignments/SubmissionDetail?resultId=${resultId}&tab=activity`);
  await expect(teacher.locator('#activityCards [data-count="copy"]')).toHaveText("30");
  await expect(teacher.locator('#activityCards [data-count="paste"]')).toHaveText("1");
  await expect(teacher.locator('#activityCards [data-count="hints"]')).toContainText("1 / 2 requested");

  // Nothing for a date range with no work: the page says how far the journal goes back.
  await admin.goto(`/Admin/Activity?studentId=${studentId}&from=2020-01-01&to=2020-01-31`);
  await expect(admin.locator("#journalWindow")).toContainText("collected since");

  await admin.setViewportSize({ width: 390, height: 844 });
  for (const path of ["/Admin", `/Admin/Activity?studentId=${studentId}`, `/Admin/Account/${studentId}?tab=work`, "/Admin/Users", "/Admin/System"]) {
    await admin.goto(path);
    await noSideScroll(admin);
  }
  await admin.goto("/Admin");
  await shot(admin, "admin-overview-phone");
  await admin.setViewportSize({ width: 1440, height: 900 });
});

test("Classes, Reports and System", async () => {
  await admin.goto(`/Admin/Classes?q=${encodeURIComponent(className)}`);
  const row = admin.locator(`#classTable tr[data-class="${classId}"]`);
  await expect(row).toContainText("Admin View Teacher");
  await expect(row.locator("td").nth(2)).toHaveText("1");

  await admin.goto(`/Admin/Reports?classId=${classId}`);
  await expect(admin.locator("[data-given-total]")).toContainText("1 piece of work");
  await expect(admin.locator('#statusLegend [data-status="ai"] [data-status-count]')).toHaveText("1");   // the newest attempt decides
  await expect(admin.locator("#reportSource")).toContainText("Source");

  await admin.goto("/Admin/System");
  await expect(admin.locator('#readiness [data-ready="yes"]')).toBeVisible();
  await expect(admin.locator("#imports")).toBeVisible();
  await expect(admin.locator("#aiSummary")).toBeVisible();
  await shot(admin, "admin-system");
});

test("deactivating the student ends their open session; restoring lets them back; both are audited", async () => {
  await student.goto("/Student");
  await expect(student).toHaveURL(/\/Student\/?$/);

  await admin.goto(`/Admin/Account/${studentId}`);
  await admin.locator("#deactivateButton").click();
  await expect(admin.locator('[data-account-status="inactive"]')).toBeVisible();
  await expect(admin.locator('#accountAudit [data-audit="DEACTIVATE"]')).toBeVisible();

  await student.goto("/Student");                                              // the open session
  await expect(student).toHaveURL(/\/Auth\/Login/);
  await signIn(student, studentEmail, password);
  await expect(student).toHaveURL(/\/Auth\/Login/);                             // cannot sign in either

  await admin.locator("#restoreButton").click();
  await expect(admin.locator('[data-account-status="active"]')).toBeVisible();
  await expect(admin.locator('#accountAudit [data-audit="RESTORE"]')).toBeVisible();
  await signIn(student, studentEmail, password);
  await expect(student).toHaveURL(/\/Student\/?$/);
  // The records are kept.
  await admin.goto(`/Admin/Submissions?studentId=${studentId}`);
  await expect(admin.locator("#submissionTable tbody tr")).toHaveCount(2);
});
