import { expect, test } from "@playwright/test";
import { assignTo, createClass, joinClass, signInAs, unique } from "./helpers";

// Coursebook exercises for practice (PM1 chapter 3, Exercises 3A–3E): reached from the course page and the chapter,
// every question as printed with its diagram, a part checked on the server (✓ / ✗ per box), the book's answer on
// request, "show that" parts with the answer only. The page never has the keys; nothing is saved.
const base = "/AMath/pm1/CoordinateGeometry/Exercise";

test("a student practises Exercise 3D: checks answers, opens the book's answer", async ({ page }) => {
  await signInAs(page, "student");
  await page.goto("/AMath?book=pm1");
  const links = page.locator('[data-exercises="pm1-coordinate-geometry"] a');
  await expect(links).toHaveText(["3A", "3B", "3C", "3D", "3E"]);
  await links.filter({ hasText: "3D" }).click();
  await expect(page).toHaveURL(`${base}/3D`);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Exercise 3D");
  await expect(page.locator("#exercise-section")).toContainText("3.4 The equation of a circle");
  await expect(page.locator("[data-question]")).toHaveCount(17);
  await expect(page.locator(".katex").first()).toBeVisible();

  // No key and no book answer in what the page received.
  const html = await page.content();
  expect(html).not.toContain('"key"');
  expect(html).not.toContain('"answer"');

  // Q2a: centre (0, 0), radius 8 — an equation, accepted in any form.
  const q2a = page.locator('[data-part="q2a"]');
  await q2a.locator("input").fill("(x-1)^2+y^2=64");
  await q2a.getByRole("button", { name: "Check" }).click();
  await expect(q2a.locator("[data-result]")).toHaveAttribute("data-state", "incorrect");
  await expect(q2a.locator(".am-mark-bad")).toHaveCount(1);
  await q2a.locator("input").fill("x^2 + y^2 - 64 = 0");
  await q2a.locator("input").press("Enter");
  await expect(q2a.locator("[data-result]")).toHaveAttribute("data-state", "correct");
  await expect(q2a.locator(".am-mark-good")).toHaveCount(1);

  // Q8: the two circles in either order.
  const q8 = page.locator('[data-part="q8"]');
  await q8.locator("input").nth(0).fill("(x-5)^2+(y-4)^2=8");
  await q8.locator("input").nth(1).fill("(x-5)^2+y^2=8");
  await q8.getByRole("button", { name: "Check" }).click();
  await expect(q8.locator("[data-result]")).toHaveAttribute("data-state", "correct");

  // Show answer: the book's answer, typeset.
  await q8.getByRole("button", { name: "Show answer" }).click();
  await expect(q8.locator("[data-result]")).toHaveAttribute("data-state", "answer");
  await expect(q8.locator("[data-result] .katex").first()).toBeVisible();

  // A "show that" part: no boxes, the answer only.
  const q17 = page.locator('[data-question="q17"]');
  await expect(q17.locator("figure img")).toHaveCount(2);
  expect(await q17.locator("figure img").first().evaluate(i => (i as HTMLImageElement).naturalWidth)).toBeGreaterThan(0);

  await page.getByRole("link", { name: /Exercise 3E/ }).click();
  await expect(page).toHaveURL(`${base}/3E`);
  const q3 = page.locator('[data-part="q3"]');
  await expect(q3.locator("input")).toHaveCount(0);
  await expect(q3.getByRole("button", { name: "Check" })).toHaveCount(0);
  await q3.getByRole("button", { name: "Show answer" }).click();
  await expect(q3.locator("[data-result]")).toContainText("Proof");

  // An inequality as its two ends: −2/29 < m < 2 (the book's answer).
  const q4 = page.locator('[data-part="q4"]');
  await q4.locator("input").nth(0).fill("-2/29");
  await q4.locator("input").nth(1).fill("2");
  await q4.getByRole("button", { name: "Check" }).click();
  await expect(q4.locator("[data-result]")).toHaveAttribute("data-state", "correct");
});

test("the chapter links its exercises; a teacher can practise too; an unknown exercise is not found", async ({ page }) => {
  await signInAs(page, "teacher");
  await page.goto("/AMath/pm1/CoordinateGeometry");
  await page.locator("#chapter-exercises").getByRole("link", { name: "Exercise 3C" }).click();
  await expect(page).toHaveURL(`${base}/3C`);
  const q10 = page.locator('[data-question="q10"]');
  await expect(q10.locator("figure img")).toHaveCount(1);
  const part = page.locator('[data-part="q10a"]');
  for (const [i, v] of ["4", "6", "10", "3"].entries()) await part.locator("input").nth(i).fill(v);
  await part.getByRole("button", { name: "Check" }).click();
  await expect(part.locator("[data-result]")).toHaveAttribute("data-state", "correct");

  // Checking without the page's token is refused.
  const refused = await page.request.post(`${base}/3C/Check`, { data: { part: "q10a", answers: {}, reveal: true } });
  expect(refused.status()).toBe(400);
  expect((await page.request.get(`${base}/3Z`)).status()).toBe(404);
});

test("a teacher sets Exercise 4B as homework; the student gets every question with its figure", async ({ browser }) => {
  const teacher = await browser.newPage();
  const student = await browser.newPage();
  const className = unique("E2E Exercise Class");
  try {
    await signInAs(teacher, "teacher");
    const code = await createClass(teacher, className);
    await signInAs(student, "student");
    await joinClass(student, code, className);

    // Students practise; only a teacher is offered "Set as homework".
    await student.goto("/AMath/pm1/CircularMeasure/Exercise/4B");
    await expect(student.locator("#assign-exercise")).toHaveCount(0);

    await teacher.goto("/AMath/pm1/CircularMeasure");
    await teacher.locator("#chapter-exercises").getByRole("link", { name: "Exercise 4B" }).click();
    await expect(teacher).toHaveURL("/AMath/pm1/CircularMeasure/Exercise/4B");
    await teacher.locator("#assign-class").selectOption({ label: className });
    await teacher.locator("#assign-button").click();

    // A draft homework in the usual editor, every question of the exercise in it.
    await expect(teacher).toHaveURL(/\/Assignments\/Edit\/[0-9a-f-]+/i);
    const assignmentId = teacher.url().match(/\/Assignments\/Edit\/([0-9a-f-]+)/i)![1];
    await expect(teacher.locator(".alert-success").first()).toContainText("Exercise 4B is ready as a draft homework");
    await expect(teacher.locator('input[name="title"]').first()).toHaveValue("Exercise 4B · Circular measure (Pure Mathematics 1)");
    await expect(teacher.locator("#questionsList")).toContainText("Find the perimeter of each of these sectors.");

    // Homework needs a deadline, set in the usual "Assign" dialog.
    await assignTo(teacher, assignmentId, { lateJoin: "approval", due: "2099-01-01T10:00" });

    await student.goto(`/Student/TakeAssignment?assignmentId=${assignmentId}`);
    await expect(student.locator(".katex").first()).toBeVisible();
    const figure = student.locator('img[src*="/uploads/question-files/"]').first();
    await expect(figure).toBeAttached();
    const src = (await figure.getAttribute("src"))!;
    expect((await student.request.get(new URL(src, student.url()).toString())).status()).toBe(200);
  } finally {
    await teacher.close();
    await student.close();
  }
});

test("a student's practice is saved and shown to them and to their teacher on Class progress", async ({ browser }) => {
  const teacher = await browser.newPage();
  const student = await browser.newPage();
  const className = unique("E2E Practice Class");
  try {
    await signInAs(teacher, "teacher");
    const code = await createClass(teacher, className);
    await signInAs(student, "student");
    await joinClass(student, code, className);

    // 4A Q1a right, Q1b wrong: one part solved of the 50 with answer boxes.
    await student.goto("/AMath/pm1/CircularMeasure/Exercise/4A");
    await expect(student.locator("#practice-saved")).toBeVisible();
    const tab = student.locator('[data-exercise-tab="4A"] .am-ex-count');
    const before = Number(await tab.getAttribute("data-solved"));
    const q1b = student.locator('[data-part="q1b"]');
    await q1b.locator("input").fill("1");
    await q1b.getByRole("button", { name: "Check" }).click();
    await expect(q1b.locator("[data-result]")).toHaveAttribute("data-state", "incorrect");
    const q1a = student.locator('[data-part="q1a"]');
    await q1a.locator("input").fill("π/9");
    await q1a.getByRole("button", { name: "Check" }).click();
    await expect(q1a.locator("[data-result]")).toHaveAttribute("data-state", "correct");
    await expect(tab).toHaveText(` · ${before + 1}/50`);
    // "Show answer" is not practice: nothing more is recorded.
    await student.locator('[data-part="q1c"]').getByRole("button", { name: "Show answer" }).click();
    await expect(student.locator('[data-part="q1c"] [data-result]')).toHaveAttribute("data-state", "answer");

    await student.reload();
    await expect(q1a.locator("[data-solved-chip]")).toBeVisible();
    await expect(q1b.locator("[data-solved-chip]")).toHaveCount(0);
    await expect(tab).toHaveText(` · ${before + 1}/50`);

    // The teacher: the class's row for this student, and which parts are solved / tried / not tried.
    await teacher.goto("/AMath");
    await teacher.locator('[data-menu="amath-progress"] a').click();
    await expect(teacher).toHaveURL(/\/AMath\/Progress/);
    await teacher.locator("#progress-class").selectOption({ label: className });
    await expect(teacher).toHaveURL(/classId=/);
    await teacher.locator('#progress-filter [data-book="pm1"]').click();
    const row = teacher.locator("#progress-table tbody").first();
    await expect(row.locator('[data-exercise="pm1-4A"]')).toHaveText(`${before + 1}/50`);
    await expect(row.locator('[data-exercise="pm1-4B"]')).toHaveText("–");
    await row.getByRole("button").first().click();
    const detail = row.locator('[data-detail="4A"]');
    await expect(detail).toBeVisible();
    await expect(detail.locator(".am-part-solved", { hasText: /^1a$/ })).toHaveCount(1);
    await expect(detail.locator(".am-part-wrong", { hasText: /^1b$/ })).toHaveCount(1);
    await expect(detail.locator(".am-part-untried", { hasText: /^1c$/ })).toHaveCount(1);

    // Students have no class progress page.
    expect((await student.request.get("/AMath/Progress", { maxRedirects: 0 })).status()).not.toBe(200);
  } finally {
    await teacher.close();
    await student.close();
  }
});
