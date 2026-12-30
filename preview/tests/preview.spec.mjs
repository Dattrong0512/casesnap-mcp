import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const screenshotsDir = fileURLToPath(new URL("../screenshots", import.meta.url));
fs.mkdirSync(screenshotsDir, { recursive: true });

const BASE_ORIGIN = new URL(process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831/").origin;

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

async function getSurfaceLuminance(page) {
  return page.evaluate(() => {
    function parseRgb(color) {
      const m = color && color.match(/rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*,\s*([\d.]+))?\s*\)/i);
      if (!m) return null;
      const a = m[4] === undefined ? 1 : Number(m[4]);
      if (a === 0) return null;
      return [Number(m[1]) / 255, Number(m[2]) / 255, Number(m[3]) / 255];
    }
    const candidates = [
      document.querySelector("main"),
      document.body,
      document.documentElement
    ].filter(Boolean);
    for (const el of candidates) {
      const rgb = parseRgb(getComputedStyle(el).backgroundColor);
      if (rgb) {
        return 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
      }
    }
    return 1;
  });
}

async function setTheme(page, themeTestId, returnHash) {
  let control = page.getByTestId(themeTestId);
  let openedSettings = false;
  if (!(await control.isVisible().catch(() => false))) {
    await page.getByTestId("settings").click();
    openedSettings = true;
    control = page.getByTestId(themeTestId);
    await expect(control).toBeVisible();
  }
  await control.click();
  if (openedSettings) {
    await page.keyboard.press("Escape");
    const closeBtn = page
      .locator("dialog[open] button[aria-label*='Close' i], [role='dialog'] button[aria-label*='Close' i]")
      .first();
    if (await closeBtn.isVisible().catch(() => false)) {
      await closeBtn.click();
    }
    if (returnHash) {
      await page.evaluate((hash) => {
        if (window.location.hash !== hash) {
          window.location.hash = hash;
        }
      }, returnHash);
    }
  }
}

async function assertNoHorizontalOverflow(page) {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.innerWidth + 2);
}

test.describe("CaseSnap Preview UI acceptance", () => {
  test("default light pipeline, AUTH-123 summary, filtering, and detail panel", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto("/");
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    const bodyText = await page.locator("body").innerText();
    expect(bodyText).toContain("AUTH-123");
    expect(bodyText).toContain("Account Lockout");
    expect(bodyText).toContain("localhost:5173");
    expect(bodyText).toContain("R042");
    expect(bodyText).toMatch(/Failed/i);
    expect(bodyText).toMatch(/7/);
    expect(bodyText).toMatch(/6/);
    expect(bodyText).toContain("Login after account locked");

    // Light theme is default.
    await expect.poll(() => getSurfaceLuminance(page)).toBeGreaterThan(0.5);
    await assertNoHorizontalOverflow(page);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("01-light-pipeline.png"), fullPage: true });

    // Filter to failed only, then restore all.
    await page.getByTestId("filter-failed").click();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    const failedBody = await page.locator("body").innerText();
    expect(failedBody).toContain("E03");

    await page.getByTestId("filter-all").click();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    // Open E03 detail panel, inspect technical disclosure, then close.
    await page.getByTestId("case-E03").click();
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText("Login after account locked");
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator("[data-toggle-compare], [data-testid='detail-compare-panel']")).toHaveCount(0);
    await expect(detail.locator("[data-preview-toolbar], [data-scenario-select]")).toHaveCount(0);
    await expect(page.locator("body")).not.toContainText(/Preview outcome|Pause on fail|Env drift/i);

    const technical = page.getByTestId("technical");
    await expect(technical).toBeVisible();
    const isOpenBefore = await technical.evaluate((el) => Boolean(el.closest("details")?.open));
    expect(isOpenBefore).toBe(false);
    await technical.click();
    const isOpenAfter = await technical.evaluate((el) => Boolean(el.closest("details")?.open));
    expect(isOpenAfter).toBe(true);

    await page.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    // Tab navigation between Evidence and Pipeline.
    await page.getByTestId("nav-evidence").click();
    await expect(page.locator("body")).toContainText("E03");
    await page.getByTestId("nav-pipeline").click();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    // Sidebar toggle collapses and restores cleanly.
    const sidebarToggle = page.getByTestId("sidebar-toggle");
    await expect(sidebarToggle).toBeVisible();
    await sidebarToggle.click();
    await assertNoHorizontalOverflow(page);
    await sidebarToggle.click();
    await expect(page.getByTestId("project")).toBeVisible();

    guards.assertClean();
  });

  test("direct hash #AUTH-123/evidence/E03, dark theme, screenshot viewer, and single-record detail", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto("/#AUTH-123/evidence/E03");
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    // Switch to dark theme and capture Evidence + Detail screenshot.
    await setTheme(page, "theme-dark", "#AUTH-123/evidence/E03");
    await expect.poll(() => getSurfaceLuminance(page)).toBeLessThan(0.35);
    await expect(detail).toBeVisible();
    await assertNoHorizontalOverflow(page);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("02-dark-evidence-detail.png"), fullPage: true });

    // Exercise screenshot viewer button.
    const screenshotBtn = page.locator('[data-testid="screenshot"]:visible').first();
    await expect(screenshotBtn).toBeVisible();
    await screenshotBtn.click();
    await waitForUiSettled(page);
    await page.keyboard.press("Escape");

    // Single-record contract: no attempt dropdown, Compare, or scenario controls, and no duplicate case row.
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator("[data-toggle-compare], [data-testid='detail-compare-panel']")).toHaveCount(0);
    await expect(detail.locator("[data-scenario-select]")).toHaveCount(0);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);

    // Verify theme-system and theme-light transitions.
    await setTheme(page, "theme-system");
    await setTheme(page, "theme-light");
    await expect.poll(() => getSurfaceLuminance(page)).toBeGreaterThan(0.5);

    guards.assertClean();
  });

  test("reproduce playback runs >= 3s showing Stop, appends diagnostic replay under same case, and Stop cancels cleanly", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto("/#AUTH-123/evidence/E03");
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();

    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    const originalShotSrc = await detail.locator('[data-testid="screenshot"] img').first().getAttribute("src");
    expect(originalShotSrc).toBeTruthy();

    const reproduceBtn = page.locator('[data-testid="reproduce"]:visible').first();
    await expect(reproduceBtn).toBeVisible();

    const startedAt = Date.now();
    await reproduceBtn.click();

    const stopBtn = page.getByTestId("stop-reproduce");
    await expect(stopBtn).toBeVisible();

    // Capture live reproduction progress mid-run (well inside the >= 3s window).
    await page.waitForTimeout(600);
    await expect(stopBtn).toBeVisible();
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("03-reproduction-running.png"), fullPage: true });

    // Confirm playback stays active through at least 2.5s (contract: >= 3s total).
    const remainingToMidCheck = startedAt + 2_500 - Date.now();
    if (remainingToMidCheck > 0) {
      await page.waitForTimeout(remainingToMidCheck);
    }
    await expect(stopBtn).toBeVisible();

    // Wait for playback to complete naturally and append diagnostic replay under the same case.
    await expect(stopBtn).toBeHidden({ timeout: 15_000 });
    const elapsedMs = Date.now() - startedAt;
    expect(elapsedMs).toBeGreaterThanOrEqual(2_900);

    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    await expect(detail).toContainText(/Reproduced|Diagnostic replay/i);
    await expect(detail).toContainText("Locked account reached dashboard");
    await expect(detail.locator('[data-testid="screenshot"] img').first()).toHaveAttribute("src", originalShotSrc);
    await expect(page.locator("#topbar-breadcrumb")).toContainText(/Failed/i);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("04-reproduction-completed.png"), fullPage: true });

    // Start reproduce again and verify Stop cancels playback promptly without duplicating the case.
    const reproduceAgain = page.locator('[data-testid="reproduce"]:visible').first();
    await expect(reproduceAgain).toBeVisible();
    await reproduceAgain.click();
    await expect(stopBtn).toBeVisible();
    await stopBtn.click();
    await expect(stopBtn).toBeHidden({ timeout: 5_000 });
    await expect(page.locator('[data-testid="reproduce"]:visible').first()).toBeVisible();
    await expect(page.getByTestId("case-E03")).toHaveCount(1);

    guards.assertClean();
  });

  test("all required mock run states and empty workspace via hash and project select", async ({ page }) => {
    const guards = attachGuards(page);

    const runs = [
      { hash: "#AUTH-124/pipeline", id: "AUTH-124", expectPattern: /Running/i },
      { hash: "#PAY-042/pipeline", id: "PAY-042", expectPattern: /Passed/i },
      { hash: "#TLS-101/pipeline", id: "TLS-101", expectPattern: /cert|certificate|tls|ssl/i },
      { hash: "#WEB-204/pipeline", id: "WEB-204", expectPattern: /localhost|unknown|could not open|navigation|failed/i },
      { hash: "#USER-102/pipeline", id: "USER-102", expectPattern: /Waiting/i }
    ];

    for (const run of runs) {
      await page.goto(`/${run.hash}`);
      await expect(page.locator("body")).toContainText(run.id);
      const text = await page.locator("body").innerText();
      expect(text, `Expected ${run.id} to match ${run.expectPattern}`).toMatch(run.expectPattern);
      await assertNoHorizontalOverflow(page);
    }

    // Direct #empty hash shows empty workspace with empty project select value.
    await page.goto("/#empty");
    const projectSelect = page.getByTestId("project");
    await expect(projectSelect).toBeVisible();
    await expect(projectSelect).toHaveJSProperty("tagName", "SELECT");
    await expect(projectSelect).toHaveValue("");
    await expect(page.getByTestId("case-E03")).toBeHidden();

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("08-empty-workspace.png"), fullPage: true });

    // Switch back to a populated project or AUTH-123, then select empty via native select.
    await page.goto("/#AUTH-123/pipeline");
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await projectSelect.selectOption("");
    await expect(projectSelect).toHaveValue("");
    await expect(page.getByTestId("case-E03")).toBeHidden();

    guards.assertClean();
  });

  test("settings reachable from sidebar and opens mock installer and system tray, plus direct hashes", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto("/#AUTH-123/pipeline");
    await expect(page.getByTestId("settings")).toBeVisible();
    await page.getByTestId("settings").click();
    await expect(page.getByTestId("theme-dark")).toBeVisible();
    await expect(page.getByTestId("theme-light")).toBeVisible();
    await expect(page.getByTestId("theme-system")).toBeVisible();

    const coveragePref = page.getByTestId("coverage-preference");
    await expect(coveragePref).toBeVisible();
    await expect(coveragePref).toHaveJSProperty("tagName", "SELECT");
    const prefValues = await coveragePref.locator("option").evaluateAll((opts) => opts.map((o) => o.value));
    expect(prefValues).toEqual(expect.arrayContaining(["ask", "isolated", "dependency", "skip"]));

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("05-settings.png"), fullPage: true });

    // Open mock installer from settings.
    await expect(page.getByTestId("installer")).toBeVisible();
    await page.getByTestId("installer").click();
    await expect(page.locator("body")).toContainText(/install|setup/i);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("06-installer.png"), fullPage: true });

    // Open direct #tray and #installer and #settings hashes.
    await page.goto("/#tray");
    await expect(page.locator("body")).toContainText(/Open CaseSnap|System Tray|Tray|Quit/i);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("07-tray.png"), fullPage: true });

    await page.goto("/#installer");
    await expect(page.locator("body")).toContainText(/install|setup/i);

    await page.goto("/#settings");
    await expect(page.getByTestId("tray")).toBeVisible();
    await page.getByTestId("tray").click();
    await expect(page.locator("body")).toContainText(/Open CaseSnap|System Tray|Tray|Quit/i);

    guards.assertClean();
  });

  test("narrow tablet and mobile viewports stay usable with zero horizontal overflow", async ({ page }) => {
    const guards = attachGuards(page);

    // Narrow tablet viewport.
    await page.setViewportSize({ width: 768, height: 900 });
    await page.goto("/#AUTH-123/pipeline");
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await assertNoHorizontalOverflow(page);

    // Mobile viewport.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto("/#AUTH-123/pipeline");
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await assertNoHorizontalOverflow(page);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("09-mobile-pipeline.png"), fullPage: true });

    // Opening detail panel on mobile keeps layout within viewport width.
    await page.getByTestId("case-E03").click();
    await expect(page.getByTestId("detail-panel")).toBeVisible();
    await assertNoHorizontalOverflow(page);
    await page.getByTestId("detail-close").click();
    await expect(page.getByTestId("detail-panel")).toBeHidden();

    guards.assertClean();
  });
});
