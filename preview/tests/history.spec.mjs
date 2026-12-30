import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";

const PIPELINE_URL = "http://127.0.0.1:47831/#AUTH-123/pipeline";
const BASE_ORIGIN = new URL(PIPELINE_URL).origin;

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
    if (url.endsWith("/favicon.ico") || url.startsWith("blob:")) return;
    const reason = req.failure()?.errorText || "unknown";
    if (reason === "net::ERR_ABORTED") return;
    failedRequests.push(`${url} (${reason})`);
  });

  page.on("response", (res) => {
    const url = res.url();
    if (url.endsWith("/favicon.ico") || url.startsWith("blob:")) return;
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

async function ensureGroupExpanded(page, groupTestId) {
  const toggle = page.getByTestId(groupTestId);
  await expect(toggle).toBeVisible();
  if ((await toggle.getAttribute("aria-expanded")) !== "true") {
    await toggle.click();
  }
  await expect(toggle).toHaveAttribute("aria-expanded", "true");
}

async function selectAllEvidenceIfIssuesFiltered(page) {
  const issuesBtn = page.getByTestId("issues");
  if (
    (await issuesBtn.isVisible().catch(() => false)) &&
    (await issuesBtn.getAttribute("aria-pressed")) === "true"
  ) {
    await page.getByTestId("evidence-all").click();
  }
}

test.describe("CaseSnap Preview run revision history and selected evidence export", () => {
  test("R040 shows all-passed snapshot, persists across tabs with locked.png E03 evidence, R041 is isolated, and R042 exports selected case HTML", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(PIPELINE_URL);

    const runPicker = page.locator("#run-picker");
    const statusPill = page.locator("#topbar-breadcrumb .status-pill");
    const envMeta = page.locator("#env-meta");

    await expect(runPicker).toHaveValue("R042");
    await expect(statusPill).toHaveText("Failed");
    await expect(page.getByTestId("case-E03")).toContainText("Locked account reached dashboard");

    // 1. Select R040 -> full Passed snapshot, all 7 cases passed, passed-only groups collapsed by default.
    await runPicker.selectOption("R040");
    await expect(runPicker).toHaveValue("R040");
    await expect(statusPill).toHaveText("Passed");
    await expect(envMeta).toContainText("1m 19s");

    const summaryStats = page.locator(".summary-stats");
    await expect(summaryStats).toContainText("7/7 completed");
    await expect(summaryStats).toContainText("7 passed");
    await expect(summaryStats).not.toContainText("failed");

    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "false");
    await ensureGroupExpanded(page, "group-browser");

    const pipelineE03 = page.getByTestId("case-E03");
    await expect(pipelineE03).toHaveClass(/is-passed/);
    await expect(pipelineE03).not.toContainText("Locked account reached dashboard");
    await expect(pipelineE03.getByTestId("reproduce")).toHaveCount(0);

    // 2. Switch to Evidence tab -> stays on R040, E03 uses locked.png (not failed R042 dashboard.png).
    await page.getByTestId("nav-evidence").click();
    await expect(runPicker).toHaveValue("R040");
    await expect(statusPill).toHaveText("Passed");

    await selectAllEvidenceIfIssuesFiltered(page);
    await ensureGroupExpanded(page, "group-browser");

    const evidenceE03 = page.getByTestId("case-E03");
    await expect(evidenceE03).toHaveClass(/is-passed/);
    await expect(evidenceE03.locator('[title="Passed"]')).toBeVisible();
    await expect(evidenceE03).not.toContainText("Locked account reached dashboard");
    const thumbSrc = await evidenceE03.locator("img.ev-thumb").getAttribute("src");
    expect(thumbSrc).toContain("locked.png");
    expect(thumbSrc).not.toContain("dashboard.png");

    // 3. Open E03 detail panel on R040 -> isolated passed record with locked.png, no attempt dropdown.
    await evidenceE03.click();
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail).toContainText("R040");
    await expect(detail).toContainText("Passed");
    await expect(detail).not.toContainText("Locked account reached dashboard");
    await expect(detail).not.toContainText(/Failed/i);

    const detailShotSrc = await detail.locator('[data-testid="screenshot"] img').getAttribute("src");
    expect(detailShotSrc).toContain("locked.png");
    expect(detailShotSrc).not.toContain("dashboard.png");

    await page.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    // Switch back to Pipeline tab -> still preserves R040.
    await page.getByTestId("nav-pipeline").click();
    await expect(runPicker).toHaveValue("R040");
    await expect(statusPill).toHaveText("Passed");

    // 4. Verify R041 is its own distinct earlier failed run.
    await runPicker.selectOption("R041");
    await expect(runPicker).toHaveValue("R041");
    await expect(statusPill).toHaveText("Failed");
    await expect(envMeta).toContainText("1m 28s");
    await expect(page.locator(".summary-stats")).toContainText("2 failed");
    await ensureGroupExpanded(page, "group-browser");
    await expect(page.getByTestId("case-E03")).not.toContainText("Locked account reached dashboard");

    // 5. Switch back to R042, go to Evidence, select E03 only, and verify real local HTML download.
    await runPicker.selectOption("R042");
    await expect(runPicker).toHaveValue("R042");
    await expect(statusPill).toHaveText("Failed");

    await page.getByTestId("nav-evidence").click();
    await expect(runPicker).toHaveValue("R042");
    const r042E03 = page.getByTestId("case-E03");
    await expect(r042E03).toContainText("Locked account reached dashboard");
    expect(await r042E03.locator("img.ev-thumb").getAttribute("src")).toContain("dashboard.png");

    await r042E03.locator('input[data-action="toggle-check"]').check();
    const exportBtn = page.locator('[data-action="export-selected"]');
    await expect(exportBtn).toContainText("Export selected (1)");

    const [download] = await Promise.all([
      page.waitForEvent("download"),
      exportBtn.click()
    ]);

    expect(download.suggestedFilename()).toMatch(/^AUTH-123-R042.*\.html$/i);
    const downloadPath = await download.path();
    expect(downloadPath).toBeTruthy();

    const html = fs.readFileSync(downloadPath, "utf8");
    expect(html).toMatch(/<!doctype html>/i);
    expect(html).toContain("CaseSnap Export");
    expect(html).toContain("AUTH-123");
    expect(html).toContain("R042");
    expect(html).toContain("E03");
    expect(html).toContain("Login after account locked");
    expect(html).toContain("Locked account reached dashboard");

    // Must contain only the selected case ID, not unselected cases.
    for (const unselectedId of ["U01", "U02", "U03", "U04", "E01", "E02"]) {
      expect(html).not.toContain(unselectedId);
    }

    guards.assertClean();
  });
});
