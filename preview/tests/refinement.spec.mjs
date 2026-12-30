import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const screenshotsDir = fileURLToPath(new URL("../screenshots", import.meta.url));
fs.mkdirSync(screenshotsDir, { recursive: true });

const BASE_URL = (process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831").replace(/\/+$/, "");
const BASE_ORIGIN = new URL(BASE_URL).origin;

test.use({
  viewport: { width: 1440, height: 900 }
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
    if (url.startsWith("data:") || url.startsWith("blob:") || url.startsWith("about:")) return;
    try {
      if (new URL(url).origin !== BASE_ORIGIN) externalRequests.push(url);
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
    if (res.status() >= 400) failedRequests.push(`${res.status()} ${url}`);
  });

  page.on("pageerror", (err) => pageErrors.push(err.message || String(err)));
  page.on("console", (msg) => {
    if (msg.type() !== "error") return;
    const text = msg.text();
    if (/favicon\.ico/i.test(text)) return;
    consoleErrors.push(text);
  });

  return {
    assertClean() {
      expect(externalRequests, `External requests: ${externalRequests.join(", ")}`).toEqual([]);
      expect(failedRequests, `Failed requests: ${failedRequests.join(", ")}`).toEqual([]);
      expect(pageErrors, `Page errors: ${pageErrors.join("; ")}`).toEqual([]);
      expect(consoleErrors, `Console errors: ${consoleErrors.join("; ")}`).toEqual([]);
    }
  };
}

async function waitForUiSettled(page) {
  await page.evaluate(async () => {
    if (document.fonts?.ready) await document.fonts.ready;
    await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
  });
}

async function assertNoHorizontalOverflow(page) {
  const { scrollWidth, innerWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth
  }));
  expect(scrollWidth).toBeLessThanOrEqual(innerWidth + 2);
}

async function isBeforeInDom(first, second) {
  const a = await first.elementHandle();
  const b = await second.elementHandle();
  expect(a && b).toBeTruthy();
  return first.page().evaluate(
    ([elA, elB]) => Boolean(elA.compareDocumentPosition(elB) & Node.DOCUMENT_POSITION_FOLLOWING),
    [a, b]
  );
}

async function getSurfaceLuminance(page) {
  return page.evaluate(() => {
    const parse = (color) => {
      const m = color?.match(/rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*,\s*([\d.]+))?\s*\)/i);
      if (!m || (m[4] !== undefined && Number(m[4]) === 0)) return null;
      return [Number(m[1]) / 255, Number(m[2]) / 255, Number(m[3]) / 255];
    };
    for (const el of [document.querySelector("main"), document.body, document.documentElement].filter(Boolean)) {
      const rgb = parse(getComputedStyle(el).backgroundColor);
      if (rgb) return 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
    }
    return 1;
  });
}

async function setTheme(page, themeTestId) {
  await page.getByTestId("settings").click();
  await expect(page.getByTestId(themeTestId)).toBeVisible();
  await page.getByTestId(themeTestId).click();
  await page.keyboard.press("Escape");
}

test.describe("CaseSnap Preview — v2 Refinement Regressions", () => {
  test("AUTH-123 pipeline groups, priority order, expand/collapse, filters, and 92% coverage detail", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    const browserGroup = page.getByTestId("group-browser");
    const unitGroup = page.getByTestId("group-unit");
    await expect(browserGroup).toBeVisible();
    await expect(unitGroup).toBeVisible();

    // Failed Playwright group sorts above passed-only Unit group and starts expanded; Unit starts collapsed.
    expect(await isBeforeInDom(browserGroup, unitGroup)).toBe(true);
    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "false");

    // 92% changed-line coverage summary button is visible.
    const coverageBtn = page.getByTestId("coverage");
    await expect(coverageBtn).toBeVisible();
    await expect(coverageBtn).toContainText("92%");

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-pipeline.png"), fullPage: true });

    // Expand all / Collapse all toggles both groups.
    await page.getByTestId("expand-all").click();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "true");
    await expect(page.locator("main")).toContainText("U01");

    await page.getByTestId("collapse-all").click();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "false");

    // Manual toggle restores browser group.
    await browserGroup.click();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");

    // Filter to failed only and restore all.
    await page.getByTestId("filter-failed").click();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await page.getByTestId("filter-all").click();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    // Click coverage summary -> opens right detail panel with coverage-panel.
    await coverageBtn.click();
    const detail = page.getByTestId("detail-panel");
    const coveragePanel = detail.getByTestId("coverage-panel");
    await expect(detail).toBeVisible();
    await expect(coveragePanel).toBeVisible();
    await expect(coveragePanel).toContainText(/92%/);
    await expect(coveragePanel).toContainText(/Lines/i);
    await expect(coveragePanel).toContainText(/Branches/i);
    await expect(coveragePanel).toContainText(/Functions/i);
    await expect(coveragePanel).toContainText(/changed/i);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-coverage-detail.png"), fullPage: true });

    await page.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    guards.assertClean();
  });

  test("multi-scenario runs: MIX-050, UNIT-007, PAY-042, TLS-101, WEB-204, and DECL-001", async ({ page }) => {
    const guards = attachGuards(page);

    // MIX-050: 50 mixed cases across collapsible groups.
    await page.goto(`${BASE_URL}/#MIX-050/pipeline`);
    await expect(page.locator("body")).toContainText("MIX-050");
    await expect(page.locator("body")).toContainText("50");
    await expect(page.getByTestId("expand-all")).toBeVisible();
    await expect(page.getByTestId("collapse-all")).toBeVisible();
    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-groups-50.png"), fullPage: true });

    // UNIT-007: Failed Unit Tests expanded and prioritized first.
    await page.goto(`${BASE_URL}/#UNIT-007/pipeline`);
    await expect(page.locator("body")).toContainText("UNIT-007");
    const unitGroup = page.getByTestId("group-unit");
    await expect(unitGroup).toBeVisible();
    await expect(unitGroup).toHaveAttribute("aria-expanded", "true");
    const browserGroupInUnit = page.getByTestId("group-browser");
    if ((await browserGroupInUnit.count()) > 0) {
      expect(await isBeforeInDom(unitGroup, browserGroupInUnit)).toBe(true);
      await expect(browserGroupInUnit).toHaveAttribute("aria-expanded", "false");
    }
    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-unit.png"), fullPage: true });

    // PAY-042: Passed-only run has all groups collapsed by default.
    await page.goto(`${BASE_URL}/#PAY-042/pipeline`);
    await expect(page.locator("body")).toContainText("PAY-042");
    for (const tid of ["group-browser", "group-unit"]) {
      const grp = page.getByTestId(tid);
      if ((await grp.count()) > 0) {
        await expect(grp).toHaveAttribute("aria-expanded", "false");
      }
    }
    await expect(page.getByTestId("filter-failed")).toBeHidden();

    // TLS-101: 5 identical Blocked TLS failures, no media.
    await page.goto(`${BASE_URL}/#TLS-101/pipeline`);
    await expect(page.locator("body")).toContainText("TLS-101");
    await expect(page.locator("body")).toContainText(/Certificate does not match host/i);
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "true");
    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-tls.png"), fullPage: true });

    // TLS-101 Evidence keeps blocked failures visible without repetitive "No media captured".
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("issues")).toHaveAttribute("aria-pressed", "true");
    const tlsEvidenceText = await page.locator("main").innerText();
    expect(tlsEvidenceText).toMatch(/Certificate does not match host/i);
    expect(tlsEvidenceText).not.toMatch(/No media captured/i);

    // WEB-204: Unresolved navigation failure.
    await page.goto(`${BASE_URL}/#WEB-204/pipeline`);
    await expect(page.locator("body")).toContainText("WEB-204");
    await expect(page.locator("body")).toContainText(/Could not open page|Blocked/i);

    // DECL-001: Coverage declined — zero coverage UI, no 0%/N/A/Not measured/unavailable notice.
    await page.goto(`${BASE_URL}/#DECL-001`);
    await expect(page.locator("body")).toContainText("DECL-001");
    await expect(page.getByTestId("coverage")).toHaveCount(0);
    await expect(page.getByTestId("coverage-panel")).toHaveCount(0);
    const declText = await page.locator("main").innerText();
    expect(declText).not.toMatch(/0%\s*coverage|not measured|coverage unavailable|\bN\/A\b/i);

    guards.assertClean();
  });

  test("coverage consent, git-ignore dialogs, and settings coverage preference", async ({ page }) => {
    const guards = attachGuards(page);

    // #consent dialog
    await page.goto(`${BASE_URL}/#consent`);
    const consentDialog = page.locator("dialog[open], [role='dialog']").first();
    await expect(consentDialog).toBeVisible();
    await expect(consentDialog).toContainText(/coverage/i);
    await expect(consentDialog).toContainText(/isolated/i);
    await expect(consentDialog).toContainText(/dependency/i);
    await expect(consentDialog).toContainText(/skip/i);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-consent.png"), fullPage: true });

    // #git-ignore dialog
    await page.goto(`${BASE_URL}/#git-ignore`);
    const gitDialog = page.locator("dialog[open], [role='dialog']").first();
    await expect(gitDialog).toBeVisible();
    await expect(gitDialog).toContainText(/\.git\/info\/exclude/i);
    await expect(gitDialog).toContainText(/\.gitignore/i);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-git.png"), fullPage: true });

    // Settings coverage preference select: ask / isolated / dependency / skip.
    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await page.getByTestId("settings").click();
    const prefSelect = page.getByTestId("coverage-preference");
    await expect(prefSelect).toBeVisible();
    await expect(prefSelect).toHaveJSProperty("tagName", "SELECT");
    const values = await prefSelect.locator("option").evaluateAll((opts) => opts.map((o) => o.value));
    expect(values).toEqual(expect.arrayContaining(["ask", "isolated", "dependency", "skip"]));
    await prefSelect.selectOption("isolated");
    await expect(prefSelect).toHaveValue("isolated");
    await prefSelect.selectOption("skip");
    await expect(prefSelect).toHaveValue("skip");

    guards.assertClean();
  });

  test("login profile fields and strict password non-persistence", async ({ page }) => {
    const guards = attachGuards(page);
    const secretSentinel = "MockOnly!Pass#9876";

    await page.goto(`${BASE_URL}/#profiles`);
    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();

    const urlSelect = dialog.getByTestId("profile-url");
    const nameInput = dialog.getByTestId("profile-name");
    const roleInput = dialog.getByTestId("profile-role");
    const userInput = dialog.getByTestId("profile-username");
    const passInput = dialog.getByTestId("profile-password");
    const noteInput = dialog.getByTestId("profile-note");

    await expect(urlSelect).toBeVisible();
    await expect(nameInput).toBeVisible();
    await expect(roleInput).toBeVisible();
    await expect(userInput).toBeVisible();
    await expect(passInput).toBeVisible();
    await expect(passInput).toHaveAttribute("type", "password");
    await expect(noteInput).toBeVisible();

    await dialog.getByTestId("profile-new").click();
    await nameInput.fill("Regression QA");
    await roleInput.fill("Auditor");
    await userInput.fill("qa.regression@local.test");
    await passInput.fill(secretSentinel);
    await noteInput.fill("Verify lockout banner after login.");
    await dialog.getByTestId("profile-save").click();

    await dialog.getByTestId("profile-login").click();
    const handoff = dialog.getByTestId("agent-handoff");
    await expect(handoff).toBeVisible();
    await expect(handoff).toContainText("Verify lockout banner after login.");
    await expect(handoff).not.toContainText(secretSentinel);
    await expect(noteInput).not.toHaveValue(new RegExp(secretSentinel));

    // Password must never persist in localStorage or sessionStorage.
    const storageDump = await page.evaluate(() => ({
      local: JSON.stringify(localStorage),
      session: JSON.stringify(sessionStorage)
    }));
    expect(storageDump.local).not.toContain(secretSentinel);
    expect(storageDump.session).not.toContain(secretSentinel);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-profile.png"), fullPage: true });

    // Reload and confirm non-secret fields persist while password is cleared.
    await page.reload();
    await expect(dialog).toBeVisible();
    const opts = await dialog.getByTestId("profile-account").locator("option").evaluateAll((o) =>
      o.map((x) => ({ value: x.value, text: (x.textContent || "").trim() }))
    );
    const saved = opts.find((o) => o.text.includes("Regression QA"));
    expect(saved).toBeTruthy();
    await dialog.getByTestId("profile-account").selectOption(saved.value);
    await expect(dialog.getByTestId("profile-name")).toHaveValue("Regression QA");
    await expect(dialog.getByTestId("profile-username")).toHaveValue("qa.regression@local.test");
    await expect(dialog.getByTestId("profile-password")).toHaveValue("");

    guards.assertClean();
  });

  test("dark evidence defaults, no attempt/compare/simulation controls, and same-case replay stop & completion", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/evidence/E03`);
    await setTheme(page, "theme-dark");
    await expect.poll(() => getSurfaceLuminance(page)).toBeLessThan(0.35);

    // Evidence defaults to Issues filter when failures exist.
    const issuesBtn = page.getByTestId("issues");
    await expect(issuesBtn).toBeVisible();
    await expect(issuesBtn).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("case-E03")).toBeVisible();

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);

    // Overrides: NO attempt dropdown, NO Compare, NO simulation controls.
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.getByTestId("compare")).toHaveCount(0);
    await expect(detail.getByRole("button", { name: /compare/i })).toHaveCount(0);
    const detailText = await detail.innerText();
    expect(detailText).not.toMatch(/preview outcome|pause on fail|env drift/i);

    // Technical details collapsed by default.
    const technical = page.getByTestId("technical");
    await expect(technical).toBeVisible();
    expect(await technical.evaluate((el) => Boolean(el.closest("details")?.open))).toBe(false);

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-dark-evidence.png"), fullPage: true });

    // Reproduce -> running -> Stop cancels cleanly on same case.
    const reproduceBtn = page.locator('[data-testid="reproduce"]:visible').first();
    const stopBtn = page.getByTestId("stop-reproduce");
    await expect(reproduceBtn).toBeVisible();
    await reproduceBtn.click();
    await expect(stopBtn).toBeVisible();

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-replay-running.png"), fullPage: true });

    await stopBtn.click();
    await expect(stopBtn).toBeHidden({ timeout: 5_000 });
    await expect(page.locator('[data-testid="reproduce"]:visible').first()).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);

    // Reproduce -> completes naturally and appends diagnostic replay under same case without changing original verdict.
    await page.locator('[data-testid="reproduce"]:visible').first().click();
    await expect(stopBtn).toBeVisible();
    await expect(stopBtn).toBeHidden({ timeout: 15_000 });

    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);
    await expect(detail).toContainText(/reproduced|replay|diagnostic/i);
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.getByRole("button", { name: /compare/i })).toHaveCount(0);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-replay-done.png"), fullPage: true });

    guards.assertClean();
  });

  test("mobile 390x844 viewport stays clean with zero horizontal overflow", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(page.getByTestId("group-browser")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await assertNoHorizontalOverflow(page);

    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-mobile-pipeline.png"), fullPage: true });

    await page.getByTestId("case-E03").click();
    await expect(page.getByTestId("detail-panel")).toBeVisible();
    await assertNoHorizontalOverflow(page);
    await page.getByTestId("detail-close").click();
    await expect(page.getByTestId("detail-panel")).toBeHidden();

    guards.assertClean();
  });
});
