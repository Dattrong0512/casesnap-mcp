import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";

const BASE_URL = (process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831").replace(/\/+$/, "");
const BASE_ORIGIN = new URL(BASE_URL).origin;

test.use({
  viewport: { width: 1360, height: 860 }
});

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

test.describe("CaseSnap Preview — Navigation v3", () => {
  test("removes search runs, new run, topbar menus/run-picker, and date headings in compact sidebar", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await expect(page.getByTestId("project")).toBeVisible();
    await expect(page.getByTestId("settings")).toBeVisible();

    // Removed sidebar controls & shortcuts
    await expect(page.locator("#sidebar-search, #btn-rail-search, #btn-new-run")).toHaveCount(0);
    await expect(page.locator("#sidebar")).not.toContainText(/Search runs|New run|Today|Yesterday|Previous/i);
    await expect(page.locator(".run-group-label")).toHaveCount(0);

    // Ctrl+K shortcut is removed (no sidebar search focus or dialog)
    await page.keyboard.press("Control+k");
    await expect(page.locator("dialog[open]")).toHaveCount(0);

    // Removed right topbar Preview menu, R042 run-picker, and more (...) menu
    await expect(page.locator("#btn-preview-menu, #preview-menu, #run-picker, #run-picker-wrap, #btn-more-menu, #more-menu")).toHaveCount(0);
    await expect(page.locator("#topbar")).not.toContainText(/Preview|R042/);

    // Empty workspace has no New run button
    await page.goto(`${BASE_URL}/#empty`);
    await expect(page.locator('[data-action="empty-new-run"]')).toHaveCount(0);

    guards.assertClean();
  });

  test("removes git-ignore and tool install consent prompts while keeping coverage preference in Settings", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    await page.getByTestId("settings").click();

    const settingsDlg = page.getByTestId("dialog-settings");
    await expect(settingsDlg).toBeVisible();
    await expect(settingsDlg.getByTestId("coverage-preference")).toBeVisible();
    await expect(settingsDlg).not.toContainText(/Git ignore|Agent prompt previews/i);
    await expect(settingsDlg.locator('[data-action="open-coverage-consent"], [data-action="open-coverage-git-ignore"]')).toHaveCount(0);
    await page.keyboard.press("Escape");

    // Removed routes must not open dialogs
    for (const hash of ["#git-ignore", "#consent", "#new-run"]) {
      await page.goto(`${BASE_URL}/${hash}`);
      await expect(page.locator("dialog[open]")).toHaveCount(0);
    }

    guards.assertClean();
  });

  test("preserves selected evidence export and exports overall report via Report stage", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    const reportStage = page.locator('[data-stage-id="report"]');
    await expect(reportStage).toBeVisible();
    await reportStage.click();

    const exportReportBtn = page.getByTestId("export-report");
    await expect(exportReportBtn).toBeVisible();

    const [reportDownload] = await Promise.all([
      page.waitForEvent("download"),
      exportReportBtn.click()
    ]);
    expect(reportDownload.suggestedFilename()).toContain("AUTH-123");

    // Evidence view selected export remains intact
    await page.getByTestId("nav-evidence").click();
    const firstCheck = page.locator('.ev-check').first();
    await expect(firstCheck).toBeVisible();
    await firstCheck.check();

    const exportSelectedBtn = page.locator('[data-action="export-selected"]');
    await expect(exportSelectedBtn).toBeVisible();
    const [selectedDownload] = await Promise.all([
      page.waitForEvent("download"),
      exportSelectedBtn.click()
    ]);
    expect(selectedDownload.suggestedFilename()).toContain("AUTH-123");

    guards.assertClean();
  });

  test("shows clickable active account label next to URL and updates on switch/save scoped to URL", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/pipeline`);
    const accountBtn = page.getByTestId("profiles-open");
    await expect(accountBtn).toBeVisible();
    await expect(accountBtn).toContainText("Standard User");
    await expect(accountBtn).not.toContainText("Profiles");

    // Open profile dialog and switch account for localhost:5173
    await accountBtn.click();
    const dialog = page.getByTestId("profiles-dialog");
    await expect(dialog).toBeVisible();

    const accountSelect = dialog.getByTestId("profile-account");
    await accountSelect.selectOption({ label: "Security Admin (Admin)" });
    await expect(accountBtn).toContainText("Security Admin");

    // Save a new profile for localhost:5173 -> updates active account label
    await dialog.getByTestId("profile-new").click();
    await dialog.getByTestId("profile-name").fill("Release QA");
    await dialog.getByTestId("profile-save").click();
    await expect(accountBtn).toContainText("Release QA");

    // Switch URL inside dialog to staging URL and save -> must NOT overwrite AUTH-123 label
    const urlSelect = dialog.getByTestId("profile-url");
    await urlSelect.selectOption("https://192.168.1.24:5173");
    await dialog.getByTestId("profile-new").click();
    await dialog.getByTestId("profile-name").fill("Staging Bot");
    await dialog.getByTestId("profile-save").click();

    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await expect(accountBtn).toContainText("Release QA");

    guards.assertClean();
  });

  test("supports window.caseSnapLive hook with deduped latest tickets and live profile label/handler", async ({ page }) => {
    const guards = attachGuards(page);

    await page.addInitScript(() => {
      const baseStages = [
        { id: "ticket", label: "Ticket", status: "Passed", note: "Parsed live ticket." },
        { id: "report", label: "Report", status: "Passed", note: "Live report ready." }
      ];
      window.caseSnapLive = {
        runs: [
          {
            id: "R001",
            ticket: "LIVE-100",
            title: "Older Checkout Run",
            url: "http://localhost:4000",
            status: "Failed",
            project: "live-app",
            duration: "0m 30s",
            acCovered: 1,
            acTotal: 2,
            stages: baseStages,
            cases: [
              { id: "E01", name: "Older case", type: "Browser", status: "Failed", duration: "1.0s", error: "Old", kind: "assertion", image: null, video: null, trace: null, deleted: false, ac: "AC-1" }
            ]
          },
          {
            id: "R002",
            ticket: "LIVE-100",
            title: "Latest Checkout Run",
            url: "http://localhost:4000",
            status: "Passed",
            project: "live-app",
            duration: "0m 22s",
            acCovered: 2,
            acTotal: 2,
            stages: baseStages,
            cases: [
              { id: "E01", name: "Latest case", type: "Browser", status: "Passed", duration: "0.9s", error: null, kind: "normal", image: null, video: null, trace: null, deleted: false, ac: "AC-1" }
            ]
          },
          {
            id: "R005",
            ticket: "LIVE-200",
            title: "Billing Webhook",
            url: "http://localhost:4001",
            status: "Passed",
            project: "live-app",
            duration: "0m 15s",
            acCovered: 1,
            acTotal: 1,
            stages: baseStages,
            cases: [
              { id: "U01", name: "Verify signature", type: "Unit", status: "Passed", duration: "12ms", error: null, kind: "normal", image: null, video: null, trace: null, deleted: false, ac: "AC-1" }
            ]
          }
        ],
        accountLabel(run) {
          return `Live Ops (${run.ticket})`;
        },
        profiles(run) {
          window.__liveProfilesOpened = run ? run.ticket : null;
          return () => {};
        }
      };
    });

    await page.goto(`${BASE_URL}/`);

    // Demo runs replaced by live runs; LIVE-100 deduped to latest R002
    const rows = page.locator("#sidebar-runs [data-run-ticket]");
    await expect(rows).toHaveCount(2);
    await expect(page.locator('#sidebar-runs [data-run-ticket="LIVE-100"]')).toContainText("Latest Checkout Run");
    await expect(page.locator("#sidebar-runs")).not.toContainText("AUTH-123");
    await expect(page.locator("#topbar-breadcrumb")).toContainText("Latest Checkout Run");

    // Live profile label & live profiles(run) hook
    const accountBtn = page.getByTestId("profiles-open");
    await expect(accountBtn).toContainText("Live Ops (LIVE-100)");
    await accountBtn.click();
    await expect.poll(() => page.evaluate(() => window.__liveProfilesOpened)).toBe("LIVE-100");
    await expect(page.getByTestId("profiles-dialog")).toHaveCount(0);

    // Hash navigation still works with live runs
    await page.goto(`${BASE_URL}/#LIVE-200/pipeline`);
    await expect(page.locator("#topbar-breadcrumb")).toContainText("Billing Webhook");
    await expect(accountBtn).toContainText("Live Ops (LIVE-200)");

    guards.assertClean();
  });
});
