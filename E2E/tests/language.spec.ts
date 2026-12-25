import { expect, test } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { assignTo, createClass, createDraftAssignment, signIn, signInAs, unique } from "./helpers";

// The interface in English, Uzbek and Russian: the switcher in the top bar changes the menu at once, the choice
// stays on the next pages, and it is saved in the profile, so it comes back at the next sign-in on another computer.
test("a student switches the interface to Russian and Uzbek, and the choice follows them to the next sign-in", async ({ page, context }) => {
  await signInAs(page, "student");
  const menu = page.locator("#layout-menu");
  await expect(menu.getByText("My Classes", { exact: true })).toBeVisible();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");

  const choose = async (code: string) => {
    await page.locator("#languageSwitcher > a").click();
    await page.locator(`#languageSwitcher button[data-language="${code}"]`).click();
  };

  await choose("ru");
  await expect(page.locator("html")).toHaveAttribute("lang", "ru");
  await expect(menu.getByText("Мои классы", { exact: true })).toBeVisible();
  await expect(menu.getByText("Выйти", { exact: true })).toBeVisible();
  await expect(page.locator("#languageSwitcher [data-current-language]")).toHaveText("RU");
  // The page scripts read the same dictionary.
  expect(await page.evaluate(() => (window as any).t("My Classes"))).toBe("Мои классы");

  await page.goto("/Student/Classes");
  await expect(menu.getByText("Мои классы", { exact: true })).toBeVisible();

  await choose("uz");
  await expect(page).toHaveURL(/\/Student\/Classes/);                  // back on the page it was chosen on
  await expect(menu.getByText("Mening sinflarim", { exact: true })).toBeVisible();

  // Another computer: no cookie, the saved choice comes back after signing in.
  await context.clearCookies();
  await signInAs(page, "student");
  await expect(page.locator("html")).toHaveAttribute("lang", "uz");
  await expect(menu.getByText("Mening sinflarim", { exact: true })).toBeVisible();

  await choose("en");
  await expect(menu.getByText("My Classes", { exact: true })).toBeVisible();
});

test("the language switcher only returns to pages of this site", async ({ page }) => {
  await signInAs(page, "student");
  const token = await page.locator('#languageSwitcher input[name="__RequestVerificationToken"]').first().inputValue();
  const response = await page.request.post("/Language/Set", {
    form: { lang: "en", returnUrl: "https://example.com/", __RequestVerificationToken: token },
    maxRedirects: 0,
  });
  expect(response.status()).toBe(302);
  expect(response.headers()["location"]).toBe("/");
});

// The student pages in Russian: My work, the work itself (buttons, statuses, the submit dialog, the page scripts'
// messages) and the result. The student is a new one, so the saved choice cannot reach any other test.
test("a student does a piece of work in Russian, from My work to the result", async ({ page, browser }) => {
  test.setTimeout(180_000);
  const stamp = unique("lang").replace(/\s/g, "");
  const className = unique("Lang class");
  const title = `Language check ${stamp.slice(-4)}`;
  const studentName = `Til ${stamp.slice(-4)}`;
  const email = `${stamp}.ru@example.test`;
  const password = "Lang-Pass-123";

  await signInAs(page, "teacher");
  const invite = await createClass(page, className);
  const student = await (await browser.newContext({ viewport: { width: 1360, height: 900 } })).newPage();
  await student.goto("/Auth/StudentRegister");
  await student.locator('input[name="inviteCode"]').fill(invite);
  await student.locator('input[name="fullName"]').fill(studentName);
  await student.locator('input[name="email"]').fill(email);
  await student.locator('input[name="password"]').fill(password);
  await student.locator('input[name="confirmPassword"]').fill(password);
  await student.locator('button[type="submit"]').click();
  await signIn(student, email, password);

  const assignmentId = await createDraftAssignment(page, title, className);
  const token = await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  // Only maths in the question, so nothing goes to the AI translator.
  const added = await page.request.post(`/Assignments/AddQuestion/${assignmentId}`, {
    form: { questionJson: JSON.stringify({ id: randomUUID(), type: 0, difficulty: "Medium", title: "$2 + 3$", answerKey: "5" }), __RequestVerificationToken: token }
  });
  expect(added.ok()).toBe(true);
  await assignTo(page, assignmentId, { students: [studentName], due: "2099-01-01T12:00" });

  await student.goto("/Student");
  await student.locator("#languageSwitcher > a").click();
  await student.locator('#languageSwitcher button[data-language="ru"]').click();
  await expect(student.locator("h4").first()).toHaveText("Мои задания");
  await expect(student.locator("#nextUpTitle")).toHaveText("Следующее");
  await expect(student.locator("#workTabs")).toContainText("Нужно сделать");
  await expect(student.locator("#nextUpAction")).toHaveText(/Начать задание/);
  await expect(student.locator("#nextUp [data-due]")).toContainText("Срок: 01 янв. 2099");

  await student.locator("#nextUpAction").click();
  await student.waitForFunction(() => !!customElements.get("math-field"));
  await expect(student.locator("#submitBtn")).toContainText("Сдать задание");
  await expect(student.locator('.question-panel[data-qindex="0"] .question-header')).toContainText("Вопрос 1");
  await expect(student.locator('label[for="workToggle_0"]')).toHaveText("Покажите решение");
  await student.locator('.question-panel[data-qindex="0"] .answer-textarea').first().fill("5");
  await expect(student.locator("#draftStatus")).toContainText("Сохранено в вашем аккаунте", { timeout: 15_000 });
  await student.locator("#submitBtn").click();
  await expect(student.locator("#submitConfirmModal")).toBeVisible();
  await expect(student.locator("#submitSummary")).toHaveText("Отвечено: 1 из 1");
  await student.locator("#confirmSubmitBtn").click();

  await expect(student.locator("#submittedConfirmation")).toContainText("Сдано.", { timeout: 30_000 });
  await expect(student.locator("#backToMyWork")).toContainText("Назад к моим заданиям");
  await student.context().close();
});

// Before signing in: the language is chosen on the sign-in page, the sign-up and sign-in pages follow it, and the
// choice is kept in the new account, so it comes back on another computer.
test("a new student chooses Russian on the sign-in page, signs up and signs in in Russian; the choice is kept", async ({ page, browser }) => {
  test.setTimeout(120_000);
  const stamp = unique("auth").replace(/\s/g, "");
  const className = unique("Auth lang");
  const email = `${stamp}.ru@example.test`;
  const password = "Lang-Pass-123";
  await signInAs(page, "teacher");
  const invite = await createClass(page, className);

  const student = await (await browser.newContext()).newPage();
  await student.goto("/Auth/Login");
  await student.locator('#authLanguages a[data-language="ru"]').click();
  await expect(student.locator("html")).toHaveAttribute("lang", "ru");
  await expect(student.getByRole("button", { name: "Войти" })).toBeVisible();
  await expect(student.locator('label[for="email"]')).toHaveText("Электронная почта");

  await student.getByRole("link", { name: "Вступите по коду приглашения" }).click();
  await expect(student.locator("h4")).toHaveText("Вступите в свой класс 🎒");
  const signUp = async (confirm: string) => {
    await student.locator('input[name="inviteCode"]').fill(invite);
    await student.locator('input[name="fullName"]').fill(`Rus ${stamp.slice(-4)}`);
    await student.locator('input[name="email"]').fill(email);
    await student.locator('input[name="password"]').fill(password);
    await student.locator('input[name="confirmPassword"]').fill(confirm);
    await student.getByRole("button", { name: "Создать аккаунт и вступить в класс" }).click();
  };
  await signUp("different-123");
  await expect(student.locator(".alert-danger")).toContainText("Пароли не совпадают.");          // the server's message too
  await signUp(password);
  await expect(student.locator(".alert-success")).toContainText("Аккаунт создан");                // signed up, in Russian
  await student.locator('input[name="email"]').fill(email);
  await student.locator('input[name="password"]').fill(password);
  await student.getByRole("button", { name: "Войти" }).click();
  await expect(student).toHaveURL(/\/Student/);
  await expect(student.locator("h4").first()).toHaveText("Мои задания");

  // Another computer: no cookie, the English sign-in page; after signing in the account's Russian comes back.
  await student.context().clearCookies();
  await signIn(student, email, password);
  await expect(student.locator("html")).toHaveAttribute("lang", "ru");
  await student.context().close();
});

// The Math materials in Russian: the interface by hand, the texts of a chapter from Data/I18n/amath (Series is
// translated). The teacher chooses Russian with the cookie only, so the shared account stays in English.
test("the Math materials in Russian: the course page, a chapter, its exit test and a coursebook exercise", async ({ page }) => {
  test.setTimeout(120_000);
  await signInAs(page, "teacher");
  await page.goto("/Language/Choose?lang=ru&returnUrl=%2FAMath%3Fbook%3Dpm1");
  await expect(page.locator("html")).toHaveAttribute("lang", "ru");
  await expect(page.locator('[data-chapter-card="pm1-series"]')).toContainText("Глава 6 · Ряды");
  await expect(page.locator('[data-chapter-card="pm1-series"] [data-start]')).toContainText("Просмотреть урок");

  await page.locator('[data-chapter-card="pm1-series"] [data-start]').click();
  await expect(page.locator("h1.am-title")).toHaveText("Ряды");
  await expect(page.locator("#position")).toHaveText(/^Слайд 1 из \d+$/);
  await expect(page.locator("#next")).toContainText("Следующий слайд");
  await expect(page.locator("#case")).toContainText("В этой главе вы");
  await expect(page.locator("[data-contents]").first()).toContainText("Разложение бинома");
  // The exit test: the shared component in Russian, the formulas as they were.
  await page.locator("[data-contents] a", { hasText: "Итоговый тест" }).first().click();
  await expect(page.locator("#exit-submit")).toHaveText("Проверить ответы");
  await expect(page.locator(".katex").first()).toBeVisible();

  await page.goto("/AMath/pm1/Series/Exercise/6A");
  await expect(page.locator("h1.am-title")).toHaveText("Упражнение 6A");
  await expect(page.locator("[data-reveal]").first()).toHaveText("Показать ответ");
  await page.locator("[data-reveal]").first().click();
  await expect(page.locator("[data-result]").first()).toContainText("Ответ из книги:");

  await page.goto("/Language/Choose?lang=en&returnUrl=%2FAMath");
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
});
