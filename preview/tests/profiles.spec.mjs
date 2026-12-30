import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const screenshotsDir = fileURLToPath(new URL("../screenshots", import.meta.url));
fs.mkdirSync(screenshotsDir, { recursive: true });

const BASE_URL = (process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831").replace(/\/+$/, "");
const BASE_ORIGIN = new URL(BASE_URL).origin;

test.use({
  viewport: { width: 1360, height: 860 }
});

function screenshotPath(fileName) {
  return path.join(screenshotsDir, fileName);
}

function attachGuards(page) {
  const externalRequests = [];
  const failedRequests = [];
  const pageErrors = [];
  const consoleErrors = [];

  page.on("request", (req) => {
    const url = req.url();
    if (url.startsWith("data:") || url.startsWith("blob:") || url.startsWith("about:")) {
      return;
    }
    try {
      const origin = new URL(url).origin;
      if (origin !== BASE_ORIGIN) {
        externalRequests.push(url);
      }
    } catch {
      externalRequests.push(url);
    }
  });

  page.on("requestfailed", (req) => {
    const url = req.url();
    if (url.endsWith("/favicon.ico")) return;
    const reason = req.failure()?.errorText || "unknown";
    if (reason === "net::ERR_ABORTED") return;
    failedRequests.push(`${url} (${reason})`);
  });

  page.on("response", (res) => {
    const url = res.url();
    if (url.endsWith("/favicon.ico")) return;
    if (res.status() >= 400) {
      failedRequests.push(`${res.status()} ${url}`);
    }
  });

  page.on("pageerror", (err) => {
    pageErrors.push(err.message || String(err));
  });

  page.on("console", (msg) => {
    if (msg.type() !== "error") return;
    const text = msg.text();
    if (/favicon\.ico/i.test(text)) return;
    consoleErrors.push(text);
  });

  return {
    assertClean() {
      expect(externalRequests, `External requests blocked: ${externalRequests.join(", ")}`).toEqual([]);
      expect(failedRequests, `Failed local requests: ${failedRequests.join(", ")}`).toEqual([]);
      expect(pageErrors, `Uncaught page errors: ${pageErrors.join("; ")}`).toEqual([]);
      expect(consoleErrors, `Console errors: ${consoleErrors.join("; ")}`).toEqual([]);
    }
  };
}

async function waitForUiSettled(page) {
  await page.evaluate(async () => {
    if (document.fonts && document.fonts.ready) {
      await document.fonts.ready;
    }
    await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  });
}

async function assertNoHorizontalOverflow(page) {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.innerWidth + 2);
}

async function closeProfilesDialog(page) {
  const dialog = page.getByTestId("profiles-dialog");
  if (!(await dialog.isVisible().catch(() => false))) return;
  await page.keyboard.press("Escape");
  if (await dialog.isVisible().catch(() => false)) {
    const closeBtn = dialog
      .locator('[data-testid="dialog-close"], button[aria-label*="Close" i]')
      .first();
    if (await closeBtn.isVisible().catch(() => false)) {
      await closeBtn.click();
    }
  }
  await expect(dialog).toBeHidden();
}

async function getSelectOptions(selectLocator) {
  return selectLocator.locator("option").evaluateAll((opts) =>
    opts.map((o) => ({
      value: o.value,
      label: (o.textContent || "").trim()
    }))
  );
}

test.describe("CaseSnap Preview — Login Profiles & Agent Handoff", () => {
  test("entry via URL button, Settings, and #profiles hash with required login profile fields", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    const openBtn = page.getByTestId("profiles-open");
    await expect(openBtn).toBeVisible();
    await openBtn.click();

    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();
    await expect(dialog).toContainText(/demo only/i);
    await expect(dialog).toContainText(/no real sign-in/i);

    // Exact login profile fields: URL, Account name, Role (optional), Username, Password (mock only), Note.
    await expect(dialog.getByTestId("profile-url")).toHaveJSProperty("tagName", "SELECT");
    await expect(dialog.getByTestId("profile-account")).toHaveJSProperty("tagName", "SELECT");
    await expect(dialog.getByTestId("profile-name")).toBeVisible();
    await expect(dialog.getByTestId("profile-role")).toBeVisible();
    await expect(dialog.getByTestId("profile-username")).toBeVisible();
    const passwordInput = dialog.getByTestId("profile-password");
    await expect(passwordInput).toBeVisible();
    await expect(passwordInput).toHaveAttribute("type", "password");
    await expect(dialog.getByTestId("profile-note")).toBeVisible();

    await closeProfilesDialog(page);

    // Entry via Settings -> settings-profiles.
    await page.getByTestId("settings").click();
    const settingsProfiles = page.getByTestId("settings-profiles");
    await expect(settingsProfiles).toBeVisible();
    await settingsProfiles.click();
    await expect(dialog).toBeVisible();
    await expect(dialog.getByTestId("profile-password")).toHaveAttribute("type", "password");

    await closeProfilesDialog(page);

    // Entry via direct #profiles hash.
    await page.goto(`${BASE_URL}/#profiles`);
    await expect(dialog).toBeVisible();
    await expect(dialog.getByTestId("profile-url")).toBeVisible();
    await expect(dialog.getByTestId("profile-account")).toBeVisible();
    await expect(dialog.getByTestId("profile-role")).toBeVisible();
    await expect(dialog.getByTestId("profile-username")).toBeVisible();
    await expect(dialog.getByTestId("profile-password")).toHaveAttribute("type", "password");

    guards.assertClean();
  });

  test("switching URL and account isolates agent notes across AUTH-123 and TLS-101", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await page.getByTestId("profiles-open").click();

    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();

    const urlSelect = dialog.getByTestId("profile-url");
    const accountSelect = dialog.getByTestId("profile-account");
    const noteInput = dialog.getByTestId("profile-note");

    await expect(urlSelect).toHaveJSProperty("tagName", "SELECT");
    await expect(accountSelect).toHaveJSProperty("tagName", "SELECT");

    const authUrlValue = await urlSelect.inputValue();
    const accountOptions = await getSelectOptions(accountSelect);
    expect(accountOptions.length, "Expected at least two seeded accounts for AUTH-123").toBeGreaterThanOrEqual(2);

    // Verify two seeded accounts on AUTH-123 have distinct non-empty notes.
    await accountSelect.selectOption(accountOptions[0].value);
    const authNote1 = (await noteInput.inputValue()).trim();
    expect(authNote1.length).toBeGreaterThan(0);

    await accountSelect.selectOption(accountOptions[1].value);
    const authNote2 = (await noteInput.inputValue()).trim();
    expect(authNote2.length).toBeGreaterThan(0);
    expect(authNote2).not.toBe(authNote1);

    // Verify TLS-101 URL is present in active project and isolates its own profile/note.
    const urlOptions = await getSelectOptions(urlSelect);
    const tlsOption = urlOptions.find(
      (o) => /192\.168\.1\.24/.test(o.value) || /192\.168\.1\.24/.test(o.label)
    );
    expect(tlsOption, "Expected TLS-101 URL (192.168.1.24) in active project URLs").toBeTruthy();

    await urlSelect.selectOption(tlsOption.value);
    await expect(noteInput).not.toHaveValue(authNote2);
    const tlsNote = (await noteInput.inputValue()).trim();
    expect(tlsNote.length).toBeGreaterThan(0);
    expect(tlsNote).not.toBe(authNote1);
    expect(tlsNote).not.toBe(authNote2);

    // Switching back to AUTH-123 URL restores AUTH-123 notes without leakage.
    await urlSelect.selectOption(authUrlValue);
    const restoredNote = (await noteInput.inputValue()).trim();
    expect(restoredNote).not.toBe(tlsNote);
    expect([authNote1, authNote2]).toContain(restoredNote);

    guards.assertClean();
  });

  test("new profile and agent note save and persist across browser reload without persisting password", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await page.getByTestId("profiles-open").click();

    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();

    const accountSelect = dialog.getByTestId("profile-account");
    const nameInput = dialog.getByTestId("profile-name");
    const roleInput = dialog.getByTestId("profile-role");
    const usernameInput = dialog.getByTestId("profile-username");
    const passwordInput = dialog.getByTestId("profile-password");
    const noteInput = dialog.getByTestId("profile-note");
    const beforeCount = (await getSelectOptions(accountSelect)).length;

    const newAccountName = "QA Auditor";
    const newRole = "Auditor";
    const newUsername = "qa.auditor@local.test";
    const mockPassword = "MockOnlyPass!987";
    const savedNote = "After sign-in, open /audit-log and verify lockout entry for AUTH-123.";

    await dialog.getByTestId("profile-new").click();
    await nameInput.fill(newAccountName);
    await roleInput.fill(newRole);
    await usernameInput.fill(newUsername);
    await passwordInput.fill(mockPassword);
    await noteInput.fill(savedNote);
    await dialog.getByTestId("profile-save").click();

    await expect
      .poll(async () => (await getSelectOptions(accountSelect)).length)
      .toBeGreaterThan(beforeCount);
    const afterOptions = await getSelectOptions(accountSelect);
    const createdOption = afterOptions.find(
      (o) => o.label.includes(newAccountName) || o.value.includes(newAccountName)
    );
    expect(createdOption, "Newly saved profile should appear in account selector").toBeTruthy();

    // Password is mock-only: never persisted in storage or exposed in notes.
    const rawStorageBeforeReload = await page.evaluate(() => JSON.stringify(window.localStorage));
    expect(rawStorageBeforeReload).not.toContain(mockPassword);
    await expect(noteInput).not.toHaveValue(new RegExp(mockPassword));

    // Reload browser and confirm local persistence of profile fields, excluding password.
    await page.reload();
    await page.getByTestId("profiles-open").click();
    await expect(dialog).toBeVisible();

    const persistedOptions = await getSelectOptions(accountSelect);
    const persisted = persistedOptions.find(
      (o) => o.label.includes(newAccountName) || o.value.includes(newAccountName)
    );
    expect(persisted, "Saved profile should persist in local storage after reload").toBeTruthy();

    await accountSelect.selectOption(persisted.value);
    await expect(nameInput).toHaveValue(newAccountName);
    await expect(roleInput).toHaveValue(newRole);
    await expect(usernameInput).toHaveValue(newUsername);
    await expect(noteInput).toHaveValue(savedNote);
    await expect(passwordInput).toHaveValue("");

    const rawStorageAfterReload = await page.evaluate(() => JSON.stringify(window.localStorage));
    expect(rawStorageAfterReload).not.toContain(mockPassword);

    guards.assertClean();
  });

  test("mock sign-in reveals agent handoff only after login without exposing password, resets on switch/edit, and captures screenshot", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await page.getByTestId("profiles-open").click();

    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();

    const accountSelect = dialog.getByTestId("profile-account");
    const passwordInput = dialog.getByTestId("profile-password");
    const noteInput = dialog.getByTestId("profile-note");
    const loginBtn = dialog.getByTestId("profile-login");
    const handoff = dialog.getByTestId("agent-handoff");

    // Agent handoff must remain hidden before mock sign-in.
    await expect(handoff).toBeHidden();

    const accountOptions = await getSelectOptions(accountSelect);
    expect(accountOptions.length).toBeGreaterThanOrEqual(2);

    const initialValue = await accountSelect.inputValue();
    const otherAccount = accountOptions.find((o) => o.value !== initialValue);
    expect(otherAccount).toBeTruthy();

    const note1 = (await noteInput.inputValue()).trim();
    expect(note1.length).toBeGreaterThan(0);

    // Trigger mock sign-in with a mock password -> handoff shows active note and never exposes password.
    const mockSecret = "DoNotExpose#42";
    await passwordInput.fill(mockSecret);
    await loginBtn.click();
    await expect(handoff).toBeVisible();
    await expect(handoff).toContainText(note1);
    await expect(handoff).not.toContainText(mockSecret);
    const storageAfterLogin = await page.evaluate(() => JSON.stringify(window.localStorage));
    expect(storageAfterLogin).not.toContain(mockSecret);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("14-profiles.png"), fullPage: true });

    // Switching account must reset/hide handoff until signed in again.
    await accountSelect.selectOption(otherAccount.value);
    await expect(handoff).toBeHidden();

    const note2 = (await noteInput.inputValue()).trim();
    expect(note2.length).toBeGreaterThan(0);
    expect(note2).not.toBe(note1);

    // Sign in with second account -> handoff reflects second account's note only.
    await loginBtn.click();
    await expect(handoff).toBeVisible();
    await expect(handoff).toContainText(note2);
    await expect(handoff).not.toContainText(note1);

    // Editing the note must reset/hide handoff until re-authenticated.
    await noteInput.fill(`${note2} Confirm lockout countdown.`);
    await expect(handoff).toBeHidden();

    guards.assertClean();
  });

  test("mobile viewport displays profiles dialog and handoff with zero horizontal overflow", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`${BASE_URL}/#profiles`);

    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();
    await expect(dialog.getByTestId("profile-url")).toBeVisible();
    await expect(dialog.getByTestId("profile-account")).toBeVisible();
    await expect(dialog.getByTestId("profile-password")).toHaveAttribute("type", "password");

    await dialog.getByTestId("profile-login").click();
    await expect(dialog.getByTestId("agent-handoff")).toBeVisible();

    await waitForUiSettled(page);
    await assertNoHorizontalOverflow(page);

    const dialogMetrics = await dialog.evaluate((el) => {
      const rect = el.getBoundingClientRect();
      return {
        right: rect.right,
        left: rect.left,
        width: rect.width,
        scrollWidth: el.scrollWidth,
        clientWidth: el.clientWidth,
        viewportWidth: window.innerWidth
      };
    });
    expect(dialogMetrics.left).toBeGreaterThanOrEqual(-2);
    expect(dialogMetrics.right).toBeLessThanOrEqual(dialogMetrics.viewportWidth + 2);
    expect(dialogMetrics.scrollWidth).toBeLessThanOrEqual(dialogMetrics.clientWidth + 2);

    guards.assertClean();
  });
});
