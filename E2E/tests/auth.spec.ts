import { expect, test } from "@playwright/test";
import { accounts, createClass, signIn, signInAs, unique } from "./helpers";

test("login rejects a wrong password and unknown email", async ({ page }) => {
  await signIn(page, accounts.teacher.email, "definitely-wrong-password");
  await expect(page.getByText("Invalid email or password.")).toBeVisible();

  await signIn(page, "nobody@example.test", "whatever-123");
  await expect(page.getByText("Invalid email or password.")).toBeVisible();
});

test("anonymous visitors are sent to login for protected pages", async ({ page }) => {
  for (const path of ["/Classes", "/Assignments", "/Student", "/Admin", "/Profile", "/ContentLibrary"]) {
    await page.goto(path);
    await expect(page, `${path} should require login`).toHaveURL(/\/Auth\/Login/);
  }
});

test("forgot password page explains who can reset", async ({ page }) => {
  await page.goto("/Auth/ForgotPassword");
  await expect(page.locator("body")).toContainText(/teacher|administrator/i);
});

test("Back after logout or a new sign-in never shows the previous user's page", async ({ page }) => {
  await signInAs(page, "teacher");
  const home = await page.goto("/");
  expect(home?.headers()["cache-control"] ?? "", "signed-in pages must not be stored").toContain("no-store");
  await expect(page.locator('a.menu-link[href="/ContentLibrary"]')).toHaveCount(1);

  // Logout, then Back: the browser must ask the server again, which sends an anonymous visitor to login.
  await page.goto("/Auth/Logout");
  await expect(page).toHaveURL(/\/Auth\/Login/);
  await page.goBack();
  await expect(page).toHaveURL(/\/Auth\/Login/);

  // Another person signs in on the same browser, then Back: never the teacher's dashboard.
  await signInAs(page, "teacher");
  await page.goto("/Auth/Logout");
  await signInAs(page, "student");
  await expect(page).toHaveURL(/\/Student\/?$/);
  // The teacher's menu (Content Library) must never come back. The teacher's name alone is no sign:
  // a student's own pages list the teacher of each class.
  for (let step = 0; step < 4; step++) {
    if (!(await page.goBack())) break;
    await expect(page.locator('a.menu-link[href="/ContentLibrary"]'), `Back step ${step + 1}`).toHaveCount(0);
  }
});

test("each role lands on its own home page and logout ends the session", async ({ page }) => {
  await signInAs(page, "teacher");
  await expect(page).toHaveURL(/\/$/);
  await page.goto("/Auth/Logout");
  await expect(page).toHaveURL(/\/Auth\/Login/);
  await page.goto("/Classes");
  await expect(page).toHaveURL(/\/Auth\/Login/);

  await signInAs(page, "student");
  await expect(page).toHaveURL(/\/Student\/?$/);
  await page.goto("/Auth/Logout");

  await signInAs(page, "admin");
  await page.goto("/Admin/Users?role=Teacher");
  await expect(page.getByRole("heading", { name: /Users/ })).toBeVisible();
  await expect(page.getByText("E2E Teacher", { exact: true })).toBeVisible();
});

test("student cannot open admin or content library, and sees no teacher class data", async ({ page }) => {
  await signInAs(page, "student");
  for (const path of ["/Admin", "/ContentLibrary"]) {
    await page.goto(path);
    await expect(page, `${path} should bounce the student`).not.toHaveURL(new RegExp(`${path}/?$`));
  }

  // Teacher class pages are closed to students: they are sent back to their own home page.
  await page.goto("/Classes");
  await expect(page).not.toHaveURL(/\/Classes\/?$/);
  await expect(page).toHaveURL(/\/Student\/?$/);
});

test("teacher cannot open the admin panel", async ({ page }) => {
  await signInAs(page, "teacher");
  await page.goto("/Admin");
  await expect(page.getByRole("heading", { name: "Administration" })).toHaveCount(0);
});

test("new teacher registers, signs in and sees an empty dashboard", async ({ page }) => {
  const email = `${unique("new.teacher").replace(/\s/g, "")}@example.test`;
  const password = "Teacher-Pass-123";

  await page.goto("/Auth/Register");
  await page.locator('input[name="fullName"]').fill("Brand New Teacher");
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/Auth\/Login/);

  await signIn(page, email, password);
  await expect(page.getByRole("heading", { name: "Dashboard" })).toBeVisible();
});

test("registration validates mismatched and short passwords and duplicate email", async ({ page }) => {
  await page.goto("/Auth/Register");
  await page.locator('input[name="fullName"]').fill("Bad Pass");
  await page.locator('input[name="email"]').fill("bad.pass@example.test");
  await page.locator('input[name="password"]').fill("longenough1");
  await page.locator('input[name="confirmPassword"]').fill("different123");
  await page.locator('button[type="submit"]').click();
  await expect(page.getByText("Passwords do not match.")).toBeVisible();

  await page.locator('input[name="fullName"]').fill("Bad Pass");
  await page.locator('input[name="email"]').fill("bad.pass@example.test");
  await page.locator('input[name="password"]').fill("short");
  await page.locator('input[name="confirmPassword"]').fill("short");
  await page.locator('button[type="submit"]').click();
  await expect(page.getByText("Password must be at least 8 characters.")).toBeVisible();

  await page.locator('input[name="fullName"]').fill("Dup");
  await page.locator('input[name="email"]').fill(accounts.teacher.email);
  await page.locator('input[name="password"]').fill("Another-Pass-123");
  await page.locator('input[name="confirmPassword"]').fill("Another-Pass-123");
  await page.locator('button[type="submit"]').click();
  await expect(page.locator(".alert-danger, .text-danger").first()).toBeVisible();
});

test("new student self-registers with an invite code and lands in that class", async ({ page, browser }) => {
  const teacherPage = await browser.newPage();
  const className = unique("E2E Register Class");
  try {
    await signInAs(teacherPage, "teacher");
    const inviteCode = await createClass(teacherPage, className);

    const email = `${unique("new.student").replace(/\s/g, "")}@example.test`;
    const password = "Student-Pass-123";
    await page.goto("/Auth/StudentRegister");
    await page.locator('input[name="inviteCode"]').fill(inviteCode);
    await page.locator('input[name="fullName"]').fill("Brand New Student");
    await page.locator('input[name="email"]').fill(email);
    await page.locator('input[name="password"]').fill(password);
    await page.locator('input[name="confirmPassword"]').fill(password);
    await page.locator('button[type="submit"]').click();
    await expect(page).toHaveURL(/\/Auth\/Login/);

    await signIn(page, email, password);
    await expect(page).toHaveURL(/\/Student\/?$/);
    await expect(page.getByRole("link", { name: className, exact: true }).first()).toBeVisible();
  } finally {
    await teacherPage.close();
  }
});

test("student registration rejects an invalid invite code", async ({ page }) => {
  await page.goto("/Auth/StudentRegister");
  await page.locator('input[name="inviteCode"]').fill("ZZZZZZ");
  await page.locator('input[name="fullName"]').fill("No Class");
  await page.locator('input[name="email"]').fill(`${unique("noclass").replace(/\s/g, "")}@example.test`);
  await page.locator('input[name="password"]').fill("Student-Pass-123");
  await page.locator('input[name="confirmPassword"]').fill("Student-Pass-123");
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/Auth\/StudentRegister/);
  await expect(page.locator(".alert-danger, .text-danger").first()).toBeVisible();
});

async function registerTeacher(page: import("@playwright/test").Page, name: string, password: string): Promise<string> {
  const email = `${unique(name).replace(/\s/g, "")}@example.test`;
  await page.goto("/Auth/Register");
  await page.locator('input[name="fullName"]').fill(name);
  await page.locator('input[name="email"]').fill(email);
  await page.locator('input[name="password"]').fill(password);
  await page.locator('input[name="confirmPassword"]').fill(password);
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/Auth\/Login/);
  return email;
}

test("a new password needs the current one, and ends the account's other sessions", async ({ page, browser }) => {
  const email = await registerTeacher(page, "Password Changer", "Old-Pass-123");
  await signIn(page, email, "Old-Pass-123");
  await expect(page).not.toHaveURL(/\/Auth\/Login/);

  // The same account signed in on another computer.
  const other = await browser.newContext();
  const otherPage = await other.newPage();
  await signIn(otherPage, email, "Old-Pass-123");
  await expect(otherPage).not.toHaveURL(/\/Auth\/Login/);

  // An open session alone is not enough to take the account.
  await page.goto("/Auth/ChangePassword");
  await page.locator("#currentPassword").fill("not-my-password");
  await page.locator("#newPassword").fill("New-Pass-456");
  await page.locator("#confirmPassword").fill("New-Pass-456");
  await page.locator('button[type="submit"]').click();
  await expect(page.getByText("Your current password is not correct.")).toBeVisible();

  await page.locator("#currentPassword").fill("Old-Pass-123");
  await page.locator("#newPassword").fill("New-Pass-456");
  await page.locator("#confirmPassword").fill("New-Pass-456");
  await page.locator('button[type="submit"]').click();
  await expect(page).not.toHaveURL(/ChangePassword|\/Auth\/Login/);

  // This session goes on; the one opened with the old password is over.
  await page.goto("/Classes");
  await expect(page).toHaveURL(/\/Classes/);
  await otherPage.goto("/Classes");
  await expect(otherPage).toHaveURL(/\/Auth\/Login/);
  await other.close();
});

test("ten wrong passwords close the account to sign-in for a while, whatever the address", async ({ page }) => {
  const email = await registerTeacher(page, "Guessed Teacher", "Right-Pass-123");
  for (let i = 0; i < 10; i++) {
    await signIn(page, email, `wrong-${i}-password`);
    await expect(page.getByText("Invalid email or password.")).toBeVisible();
  }
  // Even the right password is refused now, with a message that says why.
  await signIn(page, email, "Right-Pass-123");
  await expect(page.getByText("Too many wrong passwords for this account. Try again in 15 minutes.")).toBeVisible();
});

test("an administrator adds a teacher, who signs in with the temporary password and must choose their own", async ({ page }) => {
  const email = `${unique("added.teacher").replace(/\s/g, "")}@example.test`;
  await signInAs(page, "admin");
  await page.goto("/Admin/Users");
  await page.locator("#addTeacher summary").click();
  await page.locator("#newTeacherName").fill("Added By Admin");
  await page.locator("#newTeacherEmail").fill(email);
  await page.locator('#addTeacher button[type="submit"]').click();
  const reveal = page.locator("[data-new-account]");
  await expect(reveal).toContainText(email);
  const temporary = (await reveal.locator("code").textContent())!.trim();
  expect(temporary).toMatch(/^[A-Za-z2-9]{12}$/);

  // The same email cannot be added twice.
  await page.goto("/Admin/Users");
  await page.locator("#addTeacher summary").click();
  await page.locator("#newTeacherName").fill("Added Again");
  await page.locator("#newTeacherEmail").fill(email);
  await page.locator('#addTeacher button[type="submit"]').click();
  await expect(page.getByText("An account with this email already exists.")).toBeVisible();
  await page.goto("/Auth/Logout");

  await signIn(page, email, temporary);
  await expect(page).toHaveURL(/\/Auth\/ChangePassword/);
  await expect(page.locator("#currentPassword")).toHaveCount(0);   // a temporary password is replaced without it
  await page.locator("#newPassword").fill("Own-Pass-789");
  await page.locator("#confirmPassword").fill("Own-Pass-789");
  await page.locator('button[type="submit"]').click();
  await expect(page).toHaveURL(/\/$/);
});
