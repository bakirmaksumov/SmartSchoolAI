import { expect, test } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { addQuestion, createClass, createDraftAssignment, setMathText, signInAs, unique } from "./helpers";

// A firewall in front of the site can refuse a save and answer with its own HTML page. The teacher must see a short
// explanation, not that page's source, and must keep what they typed.
const blockPage = `<!DOCTYPE html><html><head><style>.message-container { height: 500px }</style></head>
<body><div class="message-container"><h1>Web Page Blocked!</h1><p>Attack ID: 20000051</p><p>Message ID: 000123</p></div></body></html>`;

test("a save blocked by a firewall is explained and the edit is kept", async ({ page }) => {
  await signInAs(page, "teacher");
  const className = unique("E2E Blocked save");
  await createClass(page, className);
  const assignmentId = await createDraftAssignment(page, unique("Blocked save"), className);
  const added = await page.request.post(`/Assignments/AddQuestion/${assignmentId}`, {
    form: {
      questionJson: JSON.stringify({ id: randomUUID(), title: "What is 2 + 2?", type: 0, difficulty: "Medium", answerKey: "4", options: [], marks: 1 }),
      __RequestVerificationToken: await page.locator('input[name="__RequestVerificationToken"]').first().inputValue()
    }
  });
  expect(added.ok(), "AddQuestion").toBe(true);

  const error = page.locator("#eq_saveError");
  const save = page.locator("#editPanel .btn-primary");
  const answer = async (status: number, contentType: string, body: string) => {
    await page.unroute("**/Assignments/UpdateQuestion/**");
    await page.route("**/Assignments/UpdateQuestion/**", r => r.fulfill({ status, contentType, body }));
    await save.click();
    await expect(save).toBeEnabled();
  };

  await page.goto(`/Assignments/Edit/${assignmentId}`);
  await page.locator('.question-card button[title="Edit"]').first().click();
  await setMathText(page.locator("#eq_title"), "What is 3 + 3?");
  const blocked = "Your changes were not saved: a network firewall most likely blocked them. Please contact your administrator.";

  // Some firewalls send the page with status 200; that is not a save either.
  for (const status of [403, 500, 200]) {
    await answer(status, "text/html; charset=utf-8", blockPage);
    await expect(error).toHaveText(`${blocked} Event number: 20000051`);
  }
  await answer(403, "text/html", "<html><body>Access denied</body></html>");
  await expect(error).toHaveText(blocked);
  await answer(503, "text/html", "<html><body>Service Unavailable</body></html>");
  await expect(error).toHaveText("Save failed: HTTP 503");
  await answer(400, "text/plain", "Invalid question index.");
  await expect(error).toHaveText("Save failed: Invalid question index.");
  await expect(page.locator("#eq_title")).toHaveValue("What is 3 + 3?");

  // Once the request gets through, the same edit is saved.
  // It goes as a plain form: a firewall's file filter took the text in a multipart form for an uploaded file.
  await page.unroute("**/Assignments/UpdateQuestion/**");
  const tricky = "What is 3 + 3 & 50% of x=4; “да”, o‘n?";
  await setMathText(page.locator("#eq_title"), tricky);
  const [sent] = await Promise.all([page.waitForRequest("**/Assignments/UpdateQuestion/**"), save.click()]);
  expect(sent.headers()["content-type"]).toContain("application/x-www-form-urlencoded");
  await expect(page.locator("#questionsList")).toContainText("What is 3 + 3");
  await expect.poll(() => page.evaluate(() => ((0, eval)("QUESTIONS_DATA") as { title: string }[])[0].title).catch(() => "")).toBe(tricky);
});

test("a question made in the form with its option fields left empty can be edited", async ({ page }) => {
  await signInAs(page, "teacher");
  const className = unique("E2E Empty options");
  await createClass(page, className);
  const assignmentId = await createDraftAssignment(page, unique("Empty options"), className);
  await addQuestion(page, { kind: "Text/Numeric", text: "What is 5 + 5?", answerKey: "10" });
  await page.goto(`/Assignments/Edit/${assignmentId}`);
  await page.locator('.question-card button[title="Edit"]').first().click();
  await page.locator("#eq_marks").fill("3");
  await page.locator("#editPanel .btn-primary").click();
  await expect(page.locator(".question-card").first()).toContainText("[3 marks]");
});

test("imported questions that were not added are reported, stay in the list and can be retried", async ({ page }) => {
  await signInAs(page, "teacher");
  const className = unique("E2E Blocked import");
  await createClass(page, className);
  const assignmentId = await createDraftAssignment(page, unique("Blocked import"), className);

  const question = (title: string, group?: string) => ({
    title, type: "ShortAnswer", options: [], answerKey: "1", difficulty: "Medium", marks: 1,
    groupKey: group ?? null, stem: group ? `Stem ${group}` : null
  });
  await page.route("**/Assignments/GenerateQuestionsStart/**", r => r.fulfill({ json: { jobId: "job" } }));
  await page.route("**/Assignments/GenerationProgress/**", r => r.fulfill({
    json: { status: "done", percent: 100, questions: [question("Alone one"), question("Alone two"), question("Part one", "G"), question("Part two", "G"), question("Part three", "H")] }
  }));
  // The firewall refuses one plain question, one part, and one shared question.
  await page.route("**/Assignments/AddQuestion/**", r =>
    /Alone two|Part two|Stem H/.test(new URLSearchParams(r.request().postData() ?? "").get("questionJson") ?? "")
      ? r.fulfill({ status: 403, contentType: "text/html", body: blockPage })
      : r.continue());

  await page.getByRole("button", { name: "Add questions" }).first().click();
  const reset = page.evaluate(() => new Promise<void>(done =>
    document.getElementById("pdfImportModal")!.addEventListener("shown.bs.modal", () => setTimeout(done, 50), { once: true })));
  await page.locator("button[onclick=\"openImportModal('generate')\"]").click();
  await reset;
  await page.locator("#genTopic").fill("Anything");
  await page.locator("#pdfAnalyseBtn").click();

  const rows = page.locator("#pdfQuestionList .list-group-item");
  await expect(rows).toHaveCount(5);
  await page.locator("#pdfAddBtn").click();
  await expect(page.locator("#pdfAddError")).toHaveText(
    "Questions added: 2, not added: 3. The ones not added are still in the list. " +
    "Your changes were not saved: a network firewall most likely blocked them. Please contact your administrator. Event number: 20000051");
  await expect(rows).toHaveCount(3);
  await expect(page.locator("#pdfAddBtn")).toHaveText("Add selected (3)");

  // Closing the dialog shows what was added; here the teacher retries first, and nothing is added twice.
  await page.unroute("**/Assignments/AddQuestion/**");
  const [sent] = await Promise.all([page.waitForRequest("**/Assignments/AddQuestion/**"), page.waitForEvent("load"), page.locator("#pdfAddBtn").click()]);
  expect(sent.headers()["content-type"]).toContain("application/x-www-form-urlencoded");
  await page.goto(`/Assignments/Edit/${assignmentId}`);
  const stored = await page.evaluate(() => (0, eval)("QUESTIONS_DATA") as { id: string; groupId?: string | null; title: string }[]);
  expect(stored.map(q => q.title).sort()).toEqual(["Alone one", "Alone two", "Part one", "Part three", "Part two", "Stem G", "Stem H"]);
  const parent = (title: string) => stored.find(q => q.id === stored.find(p => p.title === title)!.groupId)?.title;
  expect([parent("Part one"), parent("Part two"), parent("Part three")]).toEqual(["Stem G", "Stem G", "Stem H"]);
});
