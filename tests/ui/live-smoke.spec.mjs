import { test, expect } from "@playwright/test";

const PAIR_URL = process.env.CASESNAP_PAIR_URL || process.env.CASESNAP_URL || "";

test.describe("CaseSnap live smoke @live-smoke", () => {
  test("accepts local pair URL and renders live Pipeline, Evidence, and Settings cleanly", async ({ page }) => {
    test.skip(!PAIR_URL, "Set CASESNAP_PAIR_URL (or CASESNAP_URL) to run live smoke against a running CaseSnap host.");

    const errors = [];
    page.on("pageerror", (e) => errors.push(e.message));
    page.on("console", (msg) => {
      if (msg.type() === "error") errors.push(msg.text());
    });

    await page.goto(PAIR_URL, { waitUntil: "domcontentloaded" });

    // Core minimal v3 shell renders
    await expect(page.getByTestId("brand-logo")).toBeVisible();
    await expect(page.getByTestId("sidebar-toggle")).toBeVisible();
    await expect(page.getByTestId("settings")).toBeVisible();
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();

    // Preview-only chrome and mock data must not exist
    await expect(page.getByText(/demo mode|preview demo/i)).toHaveCount(0);
    await expect(page.locator("#sidebar-search, #btn-new-run, #btn-preview-menu, #run-picker")).toHaveCount(0);

    // Either live run view or real empty state renders
    const hasEmpty = await page.getByTestId("empty-state").isVisible().catch(() => false);
    if (hasEmpty) {
      await expect(page.getByTestId("sample-prompt")).toBeVisible();
    } else {
      await expect(page.getByTestId("project")).toBeVisible();
      await expect(page.getByTestId("profiles-open")).toBeVisible();
      await expect(page.locator("#main-content")).toContainText(/completed/i);
      await page.getByTestId("nav-evidence").click();
      await expect(page.getByTestId("evidence-screen")).toBeVisible();
    }

    // Open Settings dialog and close via Escape
    await page.getByTestId("settings").click();
    await expect(page.getByTestId("dialog-settings")).toBeVisible();
    await expect(page.getByText(/Windows Installer|System Tray|Git ignore/i)).toHaveCount(0);
    await page.keyboard.press("Escape");
    await expect(page.getByTestId("dialog-settings")).toHaveCount(0);

    expect(errors).toEqual([]);
  });
});
