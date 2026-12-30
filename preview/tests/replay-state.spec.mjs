import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";

test.describe("CaseSnap Preview — Replay State Persistence", () => {
  test("AUTH-123/pipeline E03 reproduce stays paused across close/reopen, then resumes and auto-completes once", async ({ page }) => {
    await page.goto("/#AUTH-123/pipeline");

    const main = page.locator("main");
    const detail = page.getByTestId("detail-panel");
    const e03Row = main.getByTestId("case-E03");

    await expect(e03Row).toHaveCount(1);
    await expect(e03Row).toBeVisible();

    // Start diagnostic reproduce from E03 row.
    await e03Row.getByTestId("reproduce").click();
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    const liveRepro = detail.locator(".cs-d-repro-live");
    const pauseBtn = detail.locator("[data-repro-pause]");
    const stopBtn = detail.getByTestId("stop-reproduce");

    await expect(liveRepro).toBeVisible();
    await expect(liveRepro).toHaveAttribute("data-paused", "false");
    await expect(stopBtn).toBeVisible();

    // Pause active reproduction.
    await pauseBtn.click();
    await expect(liveRepro).toHaveAttribute("data-paused", "true");
    await expect(pauseBtn).toContainText(/Resume/i);

    // Close detail panel and reopen same case via its title.
    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    await e03Row.locator(".case-title").click();
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    // Must STILL be paused with no premature completion.
    await expect(liveRepro).toBeVisible();
    await expect(liveRepro).toHaveAttribute("data-paused", "true");
    await expect(pauseBtn).toContainText(/Resume/i);
    await expect(stopBtn).toBeVisible();
    await expect(detail.getByTestId("reproduce")).toBeDisabled();
    await expect(detail.locator(".cs-d-replay-item")).toHaveCount(0);

    // Resume and let diagnostic replay auto-complete once.
    await pauseBtn.click();
    await expect(liveRepro).toHaveAttribute("data-paused", "false");
    await expect(stopBtn).toBeHidden({ timeout: 10_000 });
    await expect(liveRepro).toHaveCount(0);

    // Exactly one diagnostic result, original Failed verdict intact, no duplicate E03 row.
    await expect(detail.locator(".cs-d-replay-item")).toHaveCount(1);
    await expect(detail).toContainText(/Diagnostic replay/i);
    await expect(detail).toContainText(/Reproduced/i);
    await expect(detail).toContainText(/Original verdict preserved/i);
    await expect(detail.locator(".cs-d-head .cs-d-status")).toHaveText("Failed");

    await expect(main.getByTestId("case-E03")).toHaveCount(1);
    await expect(e03Row).toHaveClass(/is-failed/);
  });

  test("Active reproduce continues when closed, never updates another case panel, and re-click Reproduce does not duplicate", async ({ page }) => {
    await page.goto("/#AUTH-123/pipeline");

    const main = page.locator("main");
    const detail = page.getByTestId("detail-panel");
    const e03Row = main.getByTestId("case-E03");
    const e01Row = main.getByTestId("case-E01");

    await e03Row.getByTestId("reproduce").click();
    await expect(detail).toBeVisible();
    await expect(detail.locator(".cs-d-repro-live")).toBeVisible();

    // Close E03 and open a different case (E01); E03 callbacks must not render into E01 panel.
    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    await e01Row.locator(".case-title").click();
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E01");
    await expect(detail.locator(".cs-d-repro-live")).toHaveCount(0);

    // Close E01 and re-click Reproduce on E03 row while still active; must not duplicate or reset.
    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    await e03Row.getByTestId("reproduce").click();
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");

    // Close again and let it finish in background while closed.
    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();

    // Wait for background run to finish, then reopen E03 and confirm single result.
    await e03Row.locator(".case-title").click();
    await expect(detail).toBeVisible();
    await expect(detail.getByTestId("stop-reproduce")).toBeHidden({ timeout: 10_000 });
    await expect(detail.locator(".cs-d-replay-item")).toHaveCount(1);
    await expect(detail.locator(".cs-d-head .cs-d-status")).toHaveText("Failed");
    await expect(main.getByTestId("case-E03")).toHaveCount(1);
  });
});
