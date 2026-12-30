import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";

const BASE_URL = "http://127.0.0.1:47831/";
const BASE_ORIGIN = new URL(BASE_URL).origin;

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

test.describe("CaseSnap Preview v2 state & contract", () => {
  test("MIX-050 pipeline expands all groups to 50 unique case rows", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}#MIX-050/pipeline`);
    await expect(page.locator("#topbar-breadcrumb")).toContainText("MIX-050");

    const expandAll = page.getByTestId("expand-all");
    const collapseAll = page.getByTestId("collapse-all");
    await expect(expandAll).toBeVisible();
    await expandAll.click();

    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "true");

    const rows = page.locator('[data-testid^="case-"]');
    await expect(rows).toHaveCount(50);

    const caseIds = await rows.evaluateAll((els) =>
      els.map((el) => el.getAttribute("data-testid")).filter(Boolean)
    );
    expect(caseIds).toHaveLength(50);
    expect(new Set(caseIds).size).toBe(50);

    await collapseAll.click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "false");

    await expandAll.click();
    await expect(rows).toHaveCount(50);

    guards.assertClean();
  });

  test("AUTH-123 pipeline search temporarily expands U01, clearing restores collapsed state, and group toggles persist across tabs", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}#AUTH-123/pipeline`);

    const browserGroup = page.getByTestId("group-browser");
    const unitGroup = page.getByTestId("group-unit");

    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await expect(page.getByTestId("case-U01")).toBeHidden();

    // Searching for U01 surfaces it from the collapsed Unit group; clearing restores collapsed state.
    const searchInput = page.locator("#case-search");
    await expect(searchInput).toBeVisible();
    await searchInput.fill("U01");
    await expect(page.getByTestId("case-U01")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeHidden();

    await searchInput.fill("");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("case-U01")).toBeHidden();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("case-E03")).toBeVisible();

    // Manual toggle state persists across switching to Evidence and back to Pipeline.
    await unitGroup.click();
    await expect(unitGroup).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("case-U01")).toBeVisible();

    await browserGroup.click();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("case-E03")).toBeHidden();

    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("nav-evidence")).toHaveAttribute("aria-selected", "true");

    await page.getByTestId("nav-pipeline").click();
    await expect(page.getByTestId("nav-pipeline")).toHaveAttribute("aria-selected", "true");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("case-U01")).toBeVisible();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("case-E03")).toBeHidden();

    guards.assertClean();
  });

  test("coverage preference skip hides 92% after refresh and isolated restores it", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}#AUTH-123/pipeline`);
    const coverageBtn = page.getByTestId("coverage");
    await expect(coverageBtn).toBeVisible();
    await expect(coverageBtn).toContainText("92%");

    await coverageBtn.click();
    await expect(page.getByTestId("detail-panel").getByTestId("coverage-panel")).toBeVisible();

    // Set coverage preference to skip in Settings.
    await page.goto(`${BASE_URL}#settings`);
    const prefSelect = page.getByTestId("coverage-preference");
    await expect(prefSelect).toBeVisible();
    await prefSelect.selectOption("skip");
    await expect(prefSelect).toHaveValue("skip");

    // Refresh and view AUTH-123: 92% coverage UI must be hidden.
    await page.goto(`${BASE_URL}#AUTH-123/pipeline`);
    await page.reload();
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await expect(page.getByTestId("coverage")).toBeHidden();
    await expect(page.locator("#main-content")).not.toContainText("92%");

    // Switch back to isolated in Settings, refresh, and verify 92% coverage returns.
    await page.goto(`${BASE_URL}#settings`);
    await expect(prefSelect).toBeVisible();
    await expect(prefSelect).toHaveValue("skip");
    await prefSelect.selectOption("isolated");
    await expect(prefSelect).toHaveValue("isolated");

    await page.goto(`${BASE_URL}#AUTH-123/pipeline`);
    await page.reload();
    await expect(page.getByTestId("coverage")).toBeVisible();
    await expect(page.getByTestId("coverage")).toContainText("92%");

    guards.assertClean();
  });

  test("AUTH-123 evidence auto-opens E03 with single Reproduce, stop+completion preserves 7 cases, no duplicate E03, no Compare or Attempt selector", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}#AUTH-123/evidence`);

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText("Login after account locked");
    await expect(page.getByTestId("issues")).toHaveAttribute("aria-pressed", "true");

    // Single visible Reproduce action; no Attempt dropdown, Compare, or removed scenario controls.
    const visibleReproduce = page.locator('[data-testid="reproduce"]:visible');
    await expect(visibleReproduce).toHaveCount(1);
    await expect(detail.getByTestId("reproduce")).toBeVisible();
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator('[data-toggle-compare], [data-testid="detail-compare-panel"], [data-testid="compare"]')).toHaveCount(0);
    await expect(detail.getByRole("button", { name: /compare/i })).toHaveCount(0);
    await expect(detail.locator("[data-scenario-select]")).toHaveCount(0);
    await expect(page.locator("body")).not.toContainText(/Preview outcome|Pause on fail|Env drift/i);

    const originalShot = detail.locator('[data-testid="screenshot"] img').first();
    const originalSrc = await originalShot.getAttribute("src");
    expect(originalSrc).toBeTruthy();

    // Start Reproduce then Stop cleanly.
    const stopBtn = page.getByTestId("stop-reproduce");
    await visibleReproduce.click();
    await expect(stopBtn).toBeVisible();
    await stopBtn.click();
    await expect(stopBtn).toBeHidden();
    await expect(visibleReproduce).toHaveCount(1);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);

    // Re-run Reproduce to completion under the same case without overwriting evidence or verdict.
    await visibleReproduce.click();
    await expect(stopBtn).toBeVisible();
    await expect(stopBtn).toBeHidden({ timeout: 15_000 });

    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator('[data-toggle-compare], [data-testid="detail-compare-panel"], [data-testid="compare"]')).toHaveCount(0);
    await expect(detail.locator('[data-testid="screenshot"] img').first()).toHaveAttribute("src", originalSrc);
    await expect(page.locator("#topbar-breadcrumb")).toContainText(/Failed/i);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);

    // Switching back to Pipeline confirms all 7 original cases remain with no duplicate E03.
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("expand-all").click();
    await expect(page.locator('[data-testid^="case-"]')).toHaveCount(7);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);

    guards.assertClean();
  });
});
