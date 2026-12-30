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

test.describe("CaseSnap Preview — Media, Replay & Edge Scenarios", () => {
  test("light AUTH-123/evidence/E03 verifies screenshot, video, trace, and Reproduce Pause/Resume/Stop", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#AUTH-123/evidence/E03`);
    await expect.poll(() => getSurfaceLuminance(page)).toBeGreaterThan(0.6);

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);

    // Require all three media artifacts: Screenshot, Video, and Trace.
    const screenshotTab = detail.getByRole("button", { name: "Screenshot", exact: true });
    const videoTab = detail.getByRole("button", { name: "Video", exact: true });
    const traceBtn = detail.getByRole("button", { name: "Trace", exact: true });
    await expect(screenshotTab).toBeVisible();
    await expect(videoTab).toBeVisible();
    await expect(traceBtn).toBeVisible();

    const shotBtn = detail.getByTestId("screenshot");
    await expect(shotBtn).toBeVisible();
    await expect(shotBtn.locator("img")).toHaveAttribute("src", /dashboard\.png/);

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-evidence.png"), fullPage: true });

    // Switch to Video and verify <video> element renders.
    await videoTab.click();
    await expect(videoTab).toHaveAttribute("aria-pressed", "true");
    await expect(detail.locator("video")).toBeVisible();
    await expect(detail.locator("video")).toHaveAttribute("src", /replay\.webm/);

    // Switch back to Screenshot.
    await screenshotTab.click();
    await expect(screenshotTab).toHaveAttribute("aria-pressed", "true");
    await expect(shotBtn).toBeVisible();

    // Open Trace lightbox and close it cleanly.
    await traceBtn.click();
    const lightbox = page.getByTestId("detail-lightbox");
    await expect(lightbox).toBeVisible();
    await expect(lightbox).toContainText(/Action trace/i);
    await lightbox.getByRole("button", { name: "Close viewer" }).click();
    await expect(lightbox).toBeHidden();

    // Reproduce -> Pause -> Resume -> Stop, preserving original verdict on same case.
    const reproduceBtn = detail.getByTestId("reproduce");
    const stopBtn = detail.getByTestId("stop-reproduce");
    await expect(reproduceBtn).toBeVisible();
    await reproduceBtn.click();
    await expect(stopBtn).toBeVisible();

    const pauseBtn = detail.getByRole("button", { name: "Pause", exact: true });
    await expect(pauseBtn).toBeVisible();
    await pauseBtn.click();
    await expect(detail).toContainText("Paused");

    const resumeBtn = detail.getByRole("button", { name: "Resume", exact: true });
    await expect(resumeBtn).toBeVisible();
    await resumeBtn.click();
    await expect(detail).toContainText("Reproducing");
    await expect(detail.getByRole("button", { name: "Pause", exact: true })).toBeVisible();

    await stopBtn.click();
    await expect(stopBtn).toBeHidden({ timeout: 5_000 });
    await expect(reproduceBtn).toBeEnabled();
    await expect(detail).toContainText("E03");
    await expect(detail).toContainText(/Failed/i);
    await expect(detail).toContainText(/Original verdict preserved/i);

    guards.assertClean();
  });

  test("TLS-101/evidence shows 5 blocked cases with identical failure, individually accessible and no media", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#TLS-101/evidence`);
    await expect(page.locator("body")).toContainText("TLS-101");
    await expect(page.locator("main")).toContainText(/Certificate does not match host/i);

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-no-media.png"), fullPage: true });

    const detail = page.getByTestId("detail-panel");
    const caseIds = ["E01", "E02", "E03", "E04", "E05"];

    for (const id of caseIds) {
      const row = page.getByTestId(`case-${id}`);
      await expect(row).toBeVisible();
      await row.click();
      await expect(detail).toBeVisible();
      await expect(detail).toContainText(id);
      await expect(detail).toContainText(/Blocked/i);
      await expect(detail).toContainText(/Certificate does not match host/i);

      // No media artifacts captured for TLS navigation failures.
      await expect(detail.getByTestId("screenshot")).toHaveCount(0);
      await expect(detail.locator("video")).toHaveCount(0);
      await expect(detail.getByRole("button", { name: "Trace", exact: true })).toHaveCount(0);
    }

    guards.assertClean();
  });

  test("PAY-042/pipeline starts with passed-only groups collapsed", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#PAY-042/pipeline`);
    await expect(page.locator("body")).toContainText("PAY-042");

    const browserGroup = page.getByTestId("group-browser");
    const unitGroup = page.getByTestId("group-unit");
    await expect(browserGroup).toBeVisible();
    await expect(unitGroup).toBeVisible();
    await expect(browserGroup).toHaveAttribute("aria-expanded", "false");
    await expect(unitGroup).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("filter-failed")).toBeHidden();

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-all-passed.png"), fullPage: true });

    guards.assertClean();
  });

  test("DECL-001/pipeline hides all coverage UI when coverage is declined", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(`${BASE_URL}/#DECL-001/pipeline`);
    await expect(page.locator("body")).toContainText("DECL-001");
    await expect(page.getByTestId("coverage")).toHaveCount(0);
    await expect(page.getByTestId("coverage-panel")).toHaveCount(0);

    const mainText = await page.locator("main").innerText();
    expect(mainText).not.toMatch(/0%\s*coverage|not measured|coverage unavailable|\bN\/A\b/i);

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-declined.png"), fullPage: true });

    guards.assertClean();
  });

  test("mobile 390px AUTH-123/evidence/E03 has no horizontal overflow and primary Reproduce visible", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`${BASE_URL}/#AUTH-123/evidence/E03`);

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("E03");
    await expect(detail.getByTestId("reproduce")).toBeVisible();

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v2-mobile-detail.png"), fullPage: true });

    guards.assertClean();
  });
});
