import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";

test.use({
  viewport: { width: 1440, height: 900 }
});

test.describe("CaseSnap Preview — Cleanup v2", () => {
  test("AUTH-123/pipeline coverage detail shows human Changed lines once with no raw changed_lines", async ({ page }) => {
    await page.goto("/#AUTH-123/pipeline");

    const coverageBtn = page.getByTestId("coverage");
    await expect(coverageBtn).toBeVisible();
    await coverageBtn.click();

    const panel = page.getByTestId("coverage-panel");
    await expect(panel).toBeVisible();

    const text = await panel.innerText();
    expect(text.match(/Changed lines/g) ?? []).toHaveLength(1);
    expect(text).not.toContain("changed_lines");
  });

  test("AUTH-123/evidence/E03 topbar export, selection-gated bulk delete, and TLS-101 hides zero With media", async ({ page }) => {
    await page.goto("/#AUTH-123/evidence/E03");

    const main = page.locator("main");
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    // No Delete or Export report visible in main before selection.
    await expect(main.getByRole("button", { name: /Delete/i })).toHaveCount(0);
    await expect(main.getByRole("button", { name: /Export report/i })).toHaveCount(0);

    // #btn-more-menu opens topbar menu with Export report triggering local HTML download.
    await page.locator("#btn-more-menu").click();
    const moreMenu = page.locator("#more-menu");
    await expect(moreMenu).toBeVisible();

    const exportItem = moreMenu.getByRole("menuitem", { name: /Export report/i });
    await expect(exportItem).toBeVisible();
    const [download] = await Promise.all([
      page.waitForEvent("download"),
      exportItem.click()
    ]);
    expect(download.suggestedFilename()).toMatch(/\.html$/i);

    // Selecting E03 enables bulk delete; confirming keeps original failed E03 without screenshot.
    const e03Row = main.getByTestId("case-E03");
    await expect(e03Row).toBeVisible();
    await e03Row.getByRole("checkbox").check();

    const bulkDeleteBtn = main.getByRole("button", { name: /Delete selected/i });
    await expect(bulkDeleteBtn).toBeVisible();
    await expect(bulkDeleteBtn).toBeEnabled();
    await bulkDeleteBtn.click();

    const confirmDeleteBtn = main.getByRole("button", { name: /Delete files/i });
    await expect(confirmDeleteBtn).toBeVisible();
    await confirmDeleteBtn.click();

    await expect(e03Row).toBeVisible();
    await expect(e03Row.locator("img")).toHaveCount(0);
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);
    await expect(detail.getByTestId("screenshot")).toHaveCount(0);

    // TLS-101/evidence hides zero-count With media button.
    await page.goto("/#TLS-101/evidence");
    await expect(main).toContainText(/Certificate does not match host/i);
    await expect(page.getByTestId("with-media")).toHaveCount(0);
    await expect(main.getByRole("button", { name: /With media/i })).toHaveCount(0);
  });

  test("Evidence search expands collapsed groups without losing prior state and preserves diagnostic replay across reopen", async ({ page }) => {
    await page.goto("/#AUTH-123/evidence");

    const main = page.locator("main");
    const browserGroup = main.getByTestId("group-browser");
    await expect(browserGroup).toBeVisible();

    // Collapse groups, search inside collapsed group, then clear and verify collapsed state returns.
    await main.getByTestId("collapse-all").click();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(main.getByTestId("case-E03")).toHaveCount(0);

    const searchInput = main.locator("#case-search");
    await searchInput.fill("E03");
    await expect(browserGroup).toHaveAttribute("aria-expanded", "true");
    await expect(main.getByTestId("case-E03")).toBeVisible();

    await searchInput.fill("");
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(main.getByTestId("case-E03")).toHaveCount(0);

    // Expand, open E03, record a diagnostic replay, close and reopen detail, verify result remains.
    await main.getByTestId("expand-all").click();
    await expect(main.getByTestId("case-E03")).toBeVisible();
    await main.getByTestId("case-E03").click();

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    await detail.getByTestId("reproduce").click();
    const stopBtn = detail.getByTestId("stop-reproduce");
    await expect(stopBtn).toBeVisible();
    await stopBtn.click();

    await expect(stopBtn).toBeHidden({ timeout: 5_000 });
    await expect(detail).toContainText(/Diagnostic replay/i);
    await expect(detail).toContainText(/Original verdict preserved/i);

    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    await main.getByTestId("case-E03").click();
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);
    await expect(detail).toContainText(/Diagnostic replay/i);
    await expect(detail).toContainText(/Original verdict preserved/i);
  });
});
