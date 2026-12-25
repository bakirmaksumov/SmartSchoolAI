import { expect, test, type Page } from "@playwright/test";
import { createHash } from "node:crypto";
import {
  addQuestion,
  createClass,
  createDraftAssignment,
  joinClass,
  publishAndAssignAll,
  signInAs,
  unique
} from "./helpers";

// "Show me how" for the student pages (Services/StudentSimulatorScripts.cs). Every script is played to the end on
// the real page with the sample data, the database is compared before and after, and each real page is checked for
// controls the script neither shows nor lists as skipped.
test.describe.configure({ mode: "serial" });

const pages = [
  { key: "my-work", real: "/Student" },
  { key: "classes", real: "/Student/Classes" },
  { key: "class-assignments", real: "" },       // set in setup: the real class's assignments page
  { key: "take-assignment", real: "" }          // set in setup: the real assignment, as the student opens it
];
const sampleAssignmentId = "64c7b073-df6d-4e51-9d96-c8c1f3a5a01d";   // StudentSimulatorSamples: Linear equations practice
type Step = { target: string; kind: string; caption: string; value?: string; modal?: string; covers?: string };

const className = unique("Simulator class");
const assignmentTitle = unique("Real student assignment");

/** Every row of every table, hashed: the demo must not change one byte of the data. */
async function databaseFingerprint(): Promise<string> {
  const path = process.env.E2E_DB_PATH;
  expect(path, "E2E_DB_PATH (set by scripts/run-e2e.mjs)").toBeTruthy();
  const sqlite = "node:sqlite";
  const { DatabaseSync } = await import(sqlite) as { DatabaseSync: new (p: string, o?: object) => {
    prepare(sql: string): { all(): Record<string, unknown>[] }; close(): void } };
  const db = new DatabaseSync(path!, { readOnly: true });
  try {
    const hash = createHash("sha256");
    const tables = db.prepare("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name").all();
    for (const { name } of tables) {
      hash.update(String(name));
      for (const row of db.prepare(`SELECT * FROM "${name}" ORDER BY rowid`).all())
        hash.update(JSON.stringify(row, (_, v) => typeof v === "bigint" ? v.toString() : v));
    }
    return hash.digest("hex");
  } finally {
    db.close();
  }
}

/** A field's value: inputs and selects, and the page's math fields (<math-field>). */
const valueOf = (page: Page, selector: string) =>
  page.locator(selector).first().evaluate(el => String((el as HTMLInputElement).value ?? ""));

/** Keys the browser keeps for this site (localStorage and sessionStorage). */
const storedKeys = (page: Page) => page.evaluate(() => [...Object.keys(localStorage), ...Object.keys(sessionStorage)]);

async function openDemo(page: Page, realUrl: string, beforeDemo?: () => Promise<void>): Promise<{ steps: Step[]; skipped: string[] }> {
  await page.goto(realUrl);
  await page.waitForLoadState("networkidle");
  if (beforeDemo) await beforeDemo();
  await page.getByRole("link", { name: "Show me how" }).click();
  const player = page.locator("#studentSimulatorPlayer");
  await expect(player).toBeVisible();
  return {
    steps: JSON.parse((await player.getAttribute("data-steps"))!),
    skipped: JSON.parse((await player.getAttribute("data-skipped"))!)
  };
}

test.beforeAll(async ({ browser }) => {
  const teacher = await browser.newPage();
  const student = await browser.newPage();
  try {
    await signInAs(student, "student");
    await signInAs(teacher, "teacher");
    const inviteCode = await createClass(teacher, className);
    await joinClass(student, inviteCode, className);
    const assignmentId = await createDraftAssignment(teacher, assignmentTitle, className);
    await addQuestion(teacher, { kind: "Text/Numeric", text: "What is 2 + 2?", answerKey: "4" });
    await publishAndAssignAll(teacher, assignmentId);

    await student.goto("/Student/Classes");
    pages[2].real = (await student.locator("[data-class-card] [data-open-class]").first().getAttribute("href"))!;
    pages[3].real = `/Student/TakeAssignment?assignmentId=${assignmentId}`;
  } finally {
    await teacher.context().close();
    await student.context().close();
  }
});

for (const p of pages) {
  test(`${p.key}: the script plays to the end on the real page, and nothing is written`, async ({ page }) => {
    test.setTimeout(120_000);
    await signInAs(page, "student");
    let before = "";
    const sent: string[] = [];
    page.on("request", r => sent.push(`${r.method()} ${new URL(r.url()).pathname}`));

    // The fingerprint is taken on the real page, once it has done what it does on opening.
    const { steps } = await openDemo(page, p.real, async () => { before = await databaseFingerprint(); });
    expect(steps.length).toBeGreaterThan(0);
    await expect(page.locator("body")).not.toContainText(className);         // sample data only, no real class
    expect(await page.locator(".layout-wrapper").evaluate(el => (el as HTMLElement).inert)).toBe(true);
    const player = page.locator("#studentSimulatorPlayer");
    await player.locator('[data-simulator-action="play"]').click();           // pause: step through by hand
    await expect(player.locator('[data-simulator-action="play"]')).toHaveText("Play");

    for (let i = 0; i < steps.length; i++) {
      const step = steps[i];
      await expect(page.locator("#simulatorStepCount")).toHaveText(`Step ${i + 1} of ${steps.length}`);
      await expect(page.locator("#simulatorError")).toBeHidden();
      await expect(page.locator("#simulatorCaption")).toHaveText(step.caption);
      const target = page.locator(step.target).first();
      await expect(target).toHaveClass(step.kind === "action" || step.kind === "press" ? /simulator-highlight-action/ : /simulator-highlight-content/);
      // The framed element is on screen, and the player covers at most a corner of it.
      await expect.poll(() => page.evaluate(() => {
        const el = document.querySelector(".simulator-highlight-content, .simulator-highlight-action")!;
        const r = el.getBoundingClientRect(), p = document.getElementById("studentSimulatorPlayer")!.getBoundingClientRect();
        if (r.bottom <= 0 || r.top >= innerHeight) return "off screen";
        const w = Math.max(0, Math.min(r.right, p.right) - Math.max(r.left, p.left));
        const h = Math.max(0, Math.min(r.bottom, p.bottom) - Math.max(r.top, p.top));
        return (w * h) / Math.max(1, r.width * r.height) > 0.3 ? "under the player" : "ok";
      }), { message: `step ${i + 1}: ${step.target}` }).toBe("ok");
      if (step.modal) await expect(page.locator(step.modal)).toBeVisible();
      if (step.kind === "fill" || step.kind === "choose")
        await expect.poll(() => valueOf(page, step.target)).toBe(step.value);   // typed / chosen live
      await player.locator('[data-simulator-action="next"]').click();
    }
    await expect(page.locator("#simulatorStepCount")).toHaveText("Complete");
    if (await page.locator("#draftStatus").count())                          // the page's autosave, answered in the demo
      await expect(page.locator("#draftStatus")).toHaveText(/^(|Saved to your account · [0-9]{2}:[0-9]{2})$/);
    await expect(page.locator("#simulatorComplete")).toBeVisible();

    // Previous puts the page back as it was at that step (the demo is replayed up to it); Restart from the start.
    const previous = async (n: number) => {
      await player.locator('[data-simulator-action="previous"]').click();
      await expect(page.locator("#simulatorStepCount")).toHaveText(`Step ${n} of ${steps.length}`);
    };
    const fill = steps.findIndex(s => s.kind === "fill");
    if (fill >= 0) {
      await previous(steps.length);
      for (let n = steps.length - 1; n >= fill + 1; n--) await previous(n);     // back to the fill step
      await expect.poll(() => valueOf(page, steps[fill].target)).toBe(steps[fill].value);
      if (steps[fill].modal) await expect(page.locator(steps[fill].modal!)).toBeVisible();
      await previous(fill);                                                     // the step before: nothing typed yet
      expect(await valueOf(page, steps[fill].target)).toBe("");
      if (steps[fill].modal) await expect(page.locator(steps[fill].modal!)).toBeHidden();
    }
    await player.locator('[data-simulator-action="restart"]').click();
    await expect(page.locator("#simulatorStepCount")).toHaveText(`Step 1 of ${steps.length}`);
    await player.locator('[data-simulator-action="play"]').click();           // pause again

    // The page cannot be used: a click on it does nothing, and the server refuses what it would send.
    for (const st of steps.filter(x => x.kind === "action" || x.kind === "press")) {
      const button = page.locator(st.target).first();
      if (!(await button.isVisible())) continue;
      await button.click({ force: true });                                   // e.g. Submit, Next, an assignment
      break;
    }
    await expect(page.locator("#simulatorStepCount")).toHaveText(`Step 1 of ${steps.length}`);
    await expect(page).toHaveURL(/\/Student\/Simulator/);
    expect(sent.filter(s => !s.startsWith("GET ")), "the demo page sent no form or data request").toEqual([]);
    expect((await page.request.post("/Student/JoinClass", { form: { inviteCode: "ABC123" } })).status()).toBe(403);
    expect((await page.request.get("/Student/Chat?resultId=96e8660e-32d5-4eab-9d6d-5e1ca79baef3")).status()).toBe(403);

    const after = await databaseFingerprint();
    await player.locator('[data-simulator-action="exit"]').click();
    await expect(page.getByRole("link", { name: "Show me how" })).toBeVisible();   // the real page, fresh
    if (fill >= 0 && await page.locator(steps[fill].target).count()) expect(await valueOf(page, steps[fill].target)).toBe("");
    expect(after, "the database is exactly as before the demo").toBe(before);
    expect((await storedKeys(page)).filter(k => k.includes(sampleAssignmentId)), "nothing of the demo is kept in the browser").toEqual([]);
  });

  test(`${p.key}: every control on the real page is shown by the script or listed as skipped`, async ({ page }) => {
    await signInAs(page, "student");
    const { steps, skipped } = await openDemo(page, p.real);
    const covered = [...steps.flatMap(s => s.covers ? [s.target, s.covers] : [s.target]), ...skipped];
    await page.locator('[data-simulator-action="exit"]').click();
    await page.goto(p.real);

    const missing = await page.locator(".content-wrapper > .container-xxl").evaluate((root, selectors) => {
      const controls = root.querySelectorAll(
        'input:not([type="hidden"]), select, textarea, button, a[href], [contenteditable="true"], math-field');
      return [...controls]
        .filter(el => !selectors.some(sel => el.closest(sel)))
        .map(el => el.outerHTML.slice(0, 140));
    }, covered);
    expect(missing, "controls with no simulator step and not in Skipped (Services/StudentSimulatorScripts.cs)").toEqual([]);
  });
}

test("leaving the demo without Exit never locks the student out", async ({ page, context }) => {
  await signInAs(page, "student");
  await page.goto("/Student");
  await page.getByRole("link", { name: "Show me how" }).click();
  await expect(page.locator("#studentSimulatorPlayer")).toBeVisible();
  expect((await page.request.post("/Student/JoinClass", { form: { inviteCode: "ABC123" } })).status()).toBe(403);

  // Another tab, a typed address: the page opens and the demo is over.
  const other = await context.newPage();
  const opened = await other.goto("/Student/Classes");
  expect(opened?.status()).toBe(200);
  await expect(other.getByRole("link", { name: "Show me how" })).toBeVisible();
  expect((await context.cookies()).some(c => c.name === "SmartSchoolAI.StudentSimulator")).toBe(false);
  await other.close();

  // Back to the demo, then the browser's Back button: the real page, not a refusal.
  await page.goto("/Student/Classes");
  await page.goto("/Student/Simulator?page=classes");
  await expect(page.locator("#studentSimulatorPlayer")).toBeVisible();
  await page.goBack();
  await expect(page.getByRole("link", { name: "Show me how" })).toBeVisible();

  // Signing out from a demo works.
  await page.goto("/Student/Simulator");
  await page.goto("/Auth/Logout");
  await expect(page).toHaveURL(/\/Auth\/Login/i);
  expect((await context.cookies()).some(c => c.name === "SmartSchoolAI.StudentSimulator")).toBe(false);
});
