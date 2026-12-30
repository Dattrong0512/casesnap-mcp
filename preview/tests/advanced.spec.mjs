import { test, expect } from "../../tests/ui/node_modules/@playwright/test/index.mjs";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const screenshotsDir = fileURLToPath(new URL("../screenshots", import.meta.url));
fs.mkdirSync(screenshotsDir, { recursive: true });

const BASE_URL = (process.env.PREVIEW_BASE_URL || "http://127.0.0.1:47831").replace(/\/+$/, "");
const BASE_ORIGIN = new URL(`${BASE_URL}/`).origin;

test.use({
  viewport: { width: 1360, height: 860 },
});

function urlFor(hashPath) {
  const normalized = hashPath.startsWith("#") ? hashPath : `#${hashPath}`;
  return `${BASE_URL}/${normalized}`;
}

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
    },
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

async function waitForImagesLoaded(locator) {
  await expect
    .poll(
      async () =>
        locator.evaluateAll(
          (imgs) => imgs.length > 0 && imgs.every((img) => img.complete && img.naturalWidth > 0)
        ),
      { timeout: 8_000 }
    )
    .toBe(true);
}

async function assertNoHorizontalOverflow(page) {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.innerWidth + 2);
}

async function assertElementNoHorizontalOverflow(locator) {
  const metrics = await locator.evaluate((el) => ({
    scrollWidth: el.scrollWidth,
    clientWidth: el.clientWidth,
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.clientWidth + 2);
}

test.describe("CaseSnap Preview advanced inspector and desktop QA", () => {
  test.describe.configure({ timeout: 45_000 });

  test("Single-record reproduce keeps original evidence and Failed verdict intact with no Attempt, Compare, or scenario controls", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(urlFor("#AUTH-123/evidence/E03"));
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();

    // Removed controls must not exist.
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator("[data-toggle-compare]")).toHaveCount(0);
    await expect(detail.getByTestId("detail-compare-panel")).toHaveCount(0);
    await expect(detail.locator("[data-preview-toolbar], [data-scenario-select]")).toHaveCount(0);
    await expect(page.locator("body")).not.toContainText(/Preview outcome|Pause on fail|Env drift/i);

    // Single case record with original evidence and Failed verdict.
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    const originalShotSrc = await detail.locator('[data-testid="screenshot"] img').first().getAttribute("src");
    expect(originalShotSrc).toContain("dashboard.png");
    await expect(detail).toContainText("Locked account reached dashboard");

    await detail.getByTestId("reproduce").click();
    const stopBtn = detail.getByTestId("stop-reproduce");
    await expect(stopBtn).toBeVisible();
    await expect(stopBtn).toBeHidden({ timeout: 15_000 });

    // Diagnostic replay appends under the same case; no duplicates and original verdict/evidence stay intact.
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail).toContainText(/Reproduced|Diagnostic replay/i);
    await expect(detail).toContainText("Locked account reached dashboard");
    await expect(detail.locator('[data-testid="screenshot"] img').first()).toHaveAttribute("src", originalShotSrc);

    const workspaceText = await page.evaluate(() => {
      const clone = document.body.cloneNode(true);
      clone.querySelectorAll('[data-testid="detail-panel"]').forEach((el) => el.remove());
      return clone.innerText;
    });
    expect(workspaceText).toContain("AUTH-123");
    expect(workspaceText).toMatch(/Failed/i);

    guards.assertClean();
  });

  test("Stopping live reproduction cancels cleanly without altering original evidence or creating duplicates", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(urlFor("#AUTH-123/evidence/E03"));
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();

    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    const originalShotSrc = await detail.locator('[data-testid="screenshot"] img').first().getAttribute("src");
    expect(originalShotSrc).toContain("dashboard.png");

    await detail.getByTestId("reproduce").click();

    const stopBtn = detail.getByTestId("stop-reproduce");
    await expect(stopBtn).toBeVisible();
    await stopBtn.click();
    await expect(stopBtn).toBeHidden({ timeout: 5_000 });

    const reproBtn = detail.getByTestId("reproduce");
    await expect(reproBtn).toBeEnabled();
    await expect(page.getByTestId("case-E03")).toHaveCount(1);
    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail).toContainText("Locked account reached dashboard");
    await expect(detail.locator('[data-testid="screenshot"] img').first()).toHaveAttribute("src", originalShotSrc);
    await expect(page.locator("#topbar-breadcrumb")).toContainText(/Failed/i);

    guards.assertClean();
  });

  test("Screenshot viewer zoom levels and inline/fullscreen video player", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(urlFor("#AUTH-123/evidence/E03"));
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();

    // Open screenshot viewer lightbox and verify Fit / 100% / 150% / 200% zoom levels.
    await detail.getByTestId("screenshot").click();
    const lightbox = page.getByTestId("detail-lightbox");
    await expect(lightbox).toBeVisible();

    const img = lightbox.locator(".cs-d-dlg-img");
    await expect(img).toBeVisible();
    await expect(img).toHaveAttribute("data-zoom", "fit");
    await expect(lightbox.locator('[data-zoom-set="fit"]')).toHaveAttribute("aria-pressed", "true");
    await waitForImagesLoaded(img);

    const measureZoomWidth = async (level) => {
      await lightbox.locator(`[data-zoom-set="${level}"]`).click();
      await expect(lightbox.locator(`[data-zoom-set="${level}"]`)).toHaveAttribute("aria-pressed", "true");
      await expect(lightbox.locator(".cs-d-dlg-img")).toHaveAttribute("data-zoom", level);
      await waitForImagesLoaded(lightbox.locator(".cs-d-dlg-img"));
      await waitForUiSettled(page);
      const box = await lightbox.locator(".cs-d-dlg-img").boundingBox();
      expect(box).not.toBeNull();
      return box.width;
    };

    const width100 = await measureZoomWidth("100");
    const width150 = await measureZoomWidth("150");
    const width200 = await measureZoomWidth("200");
    expect(width150).toBeGreaterThan(width100);
    expect(width200).toBeGreaterThan(width150);

    await lightbox.locator('[data-zoom-set="fit"]').click();
    await expect(lightbox.locator(".cs-d-dlg-img")).toHaveAttribute("data-zoom", "fit");

    await lightbox.locator("[data-dlg-close]").click();
    await expect(lightbox).toHaveCount(0);

    // Switch inline media tabs to Replay video and verify <video> loads locally.
    const videoTab = detail.locator('[data-media-mode="video"]');
    await expect(videoTab).toBeVisible();
    await videoTab.click();
    await expect(videoTab).toHaveAttribute("aria-pressed", "true");

    const inlineVideo = detail.locator(".cs-d-video-wrap video");
    await expect(inlineVideo).toBeVisible();
    await expect(inlineVideo).toHaveAttribute("controls", "");
    await expect(inlineVideo).toHaveAttribute("src", /replay\.webm$/);
    await expect
      .poll(() => inlineVideo.evaluate((v) => (v.error ? -1 : v.readyState)), { timeout: 10_000 })
      .toBeGreaterThanOrEqual(1);

    // Open fullscreen video player lightbox and capture screenshot.
    await detail.locator('[data-open-full="video"]').click();
    await expect(lightbox).toBeVisible();
    await expect(lightbox).toContainText("E03");
    await expect(lightbox).toContainText("Video replay");
    await expect(lightbox).toContainText("replay.webm");

    const modalVideo = lightbox.locator(".cs-d-dlg-video");
    await expect(modalVideo).toBeVisible();
    await expect(modalVideo).toHaveAttribute("controls", "");
    await expect(modalVideo).toHaveAttribute("src", /replay\.webm$/);
    await expect
      .poll(() => modalVideo.evaluate((v) => (v.error ? -1 : v.readyState)), { timeout: 10_000 })
      .toBeGreaterThanOrEqual(1);

    await modalVideo.evaluate((v) => {
      v.pause();
      try {
        v.currentTime = 0;
      } catch {
        // Ignore seek errors if stream is still buffering first frame
      }
    });
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("13-video.png"), fullPage: true });

    await page.keyboard.press("Escape");
    await expect(lightbox).toHaveCount(0);

    guards.assertClean();
  });

  test("Certificate mismatch (#TLS-101/evidence/E01) vs unknown localhost navigation (#WEB-204/evidence/E01)", async ({ page }) => {
    const guards = attachGuards(page);

    // 1. Invalid HTTPS certificate (#TLS-101/evidence/E01)
    await page.goto(urlFor("#TLS-101/evidence/E01"));
    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("TLS-101");
    await expect(detail).toContainText("E01");
    await expect(detail).toContainText("Blocked at step 1 of 4");
    await expect(detail).toContainText("Navigation (Environment)");
    await expect(detail.getByTestId("screenshot")).toHaveCount(0);
    await expect(detail.locator(".cs-d-video-wrap video")).toHaveCount(0);
    await expect(detail.locator("[data-open-full], [data-open-trace]")).toHaveCount(0);

    // Raw internal chrome-error:// must stay inside collapsed diagnostics, not primary summary.
    const tlsSummary = await detail.locator(".cs-d-reason").innerText();
    expect(tlsSummary).not.toContain("chrome-error://");
    expect(tlsSummary).toMatch(/certificate|ERR_CERT_COMMON_NAME_INVALID/i);

    const tlsTechDetails = detail.locator('details[data-sec="technical"]');
    await expect(tlsTechDetails).toHaveJSProperty("open", false);
    await detail.getByTestId("technical").click();
    await expect(tlsTechDetails).toHaveJSProperty("open", true);
    await expect(tlsTechDetails).toContainText("ERR_CERT_COMMON_NAME_INVALID");
    await expect(tlsTechDetails).toContainText("chrome-error://chromewebdata/ (diagnostic only)");
    await expect(tlsTechDetails).toContainText("HTTPS validation enabled");
    await expect(tlsTechDetails).toContainText("false (fix hostname or certificate)");
    await expect(tlsTechDetails).toContainText("net::ERR_CERT_COMMON_NAME_INVALID");
    await expect(tlsTechDetails).toContainText("ignoreHTTPSErrors=false");

    await tlsTechDetails.scrollIntoViewIfNeeded();
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("12-technical.png"), fullPage: true });

    // 2. Unknown localhost navigation failure (#WEB-204/evidence/E01)
    await page.goto(urlFor("#WEB-204/evidence/E01"));
    await expect(detail).toBeVisible();
    await expect(detail).toContainText("WEB-204");
    await expect(detail).toContainText("E01");
    await expect(detail).toContainText("Blocked at step 1 of 4");
    await expect(detail).toContainText("Navigation (Unresolved)");
    await expect(detail.getByTestId("screenshot")).toHaveCount(0);
    await expect(detail.locator(".cs-d-video-wrap video")).toHaveCount(0);
    await expect(detail.locator("[data-open-full], [data-open-trace]")).toHaveCount(0);

    const webSummary = await detail.locator(".cs-d-reason").innerText();
    expect(webSummary).not.toContain("chrome-error://");
    expect(webSummary).not.toContain("ERR_CERT_COMMON_NAME_INVALID");
    expect(webSummary).toMatch(/could not open|under investigation|navigation failed/i);

    const webTechDetails = detail.locator('details[data-sec="technical"]');
    await expect(webTechDetails).toHaveJSProperty("open", false);
    await detail.getByTestId("technical").click();
    await expect(webTechDetails).toHaveJSProperty("open", true);
    await expect(webTechDetails).toContainText("ERR_UNKNOWN_NAVIGATION");
    await expect(webTechDetails).toContainText("chrome-error://chromewebdata/ (diagnostic signal)");
    await expect(webTechDetails).toContainText("DOM sync");
    await expect(webTechDetails).toContainText("true");
    await expect(webTechDetails).not.toContainText("ERR_CERT_COMMON_NAME_INVALID");

    guards.assertClean();
  });

  test("Installer preview completes end-to-end via #installer", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto(urlFor("#installer"));
    const dlg = page.getByTestId("dialog-installer");
    await expect(dlg).toBeVisible();
    await expect(dlg).toContainText("CaseSnap Setup");
    await expect(dlg).toContainText("casesnap-mcp-setup.exe");
    await expect(dlg).toContainText("Claude Desktop");
    await expect(dlg).toContainText("Codex CLI");

    // Step 1: Select an additional client and proceed to Options.
    const nextBtn = dlg.getByTestId("installer-next");
    await expect(nextBtn).toContainText("Options (3)");
    await dlg.locator('[data-inst-client="codex"]').check();
    await expect(nextBtn).toContainText("Options (4)");
    await nextBtn.click();

    // Step 2: Verify per-user path & component options, then start preview install.
    await expect(dlg).toContainText("%LOCALAPPDATA%\\CaseSnap\\");
    await expect(dlg).toContainText("Per-user · No admin");
    await expect(dlg.locator('[data-inst-opt="chromium"]')).toBeChecked();
    await expect(dlg.locator('[data-inst-opt="onnx"]')).toBeChecked();
    await expect(dlg.locator('[data-inst-opt="skill"]')).toBeChecked();

    await dlg.getByTestId("installer-install").click();

    // Step 3: Installing progress bar and task list appear.
    await expect(dlg).toContainText("Installing CaseSnap (Preview)");
    await expect(dlg.locator('[role="progressbar"]')).toBeVisible();
    await expect(dlg.locator(".cs-task-row")).toHaveCount(7);

    // Step 4: Wait for completion screen and verify selected client propagated.
    const doneBtn = dlg.getByTestId("installer-done");
    await expect(doneBtn).toBeVisible({ timeout: 15_000 });
    await expect(dlg).toContainText("CaseSnap is installed and verified");
    await expect(dlg).toContainText("No local files or system settings were modified.");
    await expect(dlg).toContainText("127.0.0.1:47831");
    await expect(dlg).toContainText("Codex CLI");

    // Finishing closes the installer and navigates into the workspace pipeline.
    await doneBtn.click();
    await expect(dlg).toHaveCount(0);
    await expect
      .poll(() => page.evaluate(() => window.location.hash))
      .toMatch(/^#.+\/pipeline$/);
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    guards.assertClean();
  });

  test("Split pane stays usable at narrow desktop widths without horizontal overflow", async ({ page }) => {
    const guards = attachGuards(page);

    // Half-screen desktop split pane (1024x768) with Evidence + Detail open.
    await page.setViewportSize({ width: 1024, height: 768 });
    await page.goto(urlFor("#AUTH-123/evidence/E03"));

    const detail = page.getByTestId("detail-panel");
    await expect(detail).toBeVisible();
    await assertNoHorizontalOverflow(page);
    await assertElementNoHorizontalOverflow(detail.locator(".cs-d-body"));

    const detailBox = await detail.boundingBox();
    expect(detailBox).not.toBeNull();
    expect(detailBox.x).toBeGreaterThanOrEqual(0);
    expect(detailBox.width).toBeGreaterThanOrEqual(240);
    expect(detailBox.x + detailBox.width).toBeLessThanOrEqual(1024 + 2);

    await expect(detail.getByTestId("attempt")).toHaveCount(0);
    await expect(detail.locator("[data-toggle-compare], [data-testid='detail-compare-panel']")).toHaveCount(0);
    await expect(detail.getByTestId("reproduce")).toBeVisible();
    await expect(detail.getByTestId("technical")).toBeVisible();
    await expect(detail.getByTestId("detail-close")).toBeVisible();

    // Collapsing and restoring sidebar in narrow split pane preserves detail usability.
    const sidebarToggle = page.getByTestId("sidebar-toggle");
    await sidebarToggle.click();
    await assertNoHorizontalOverflow(page);
    await expect(detail).toBeVisible();
    await sidebarToggle.click();
    await assertNoHorizontalOverflow(page);

    // Extra-narrow split pane (840x720) opening detail from Pipeline.
    await page.setViewportSize({ width: 840, height: 720 });
    await page.goto(urlFor("#AUTH-123/pipeline"));
    await expect(page.getByTestId("case-E03")).toBeVisible();
    await assertNoHorizontalOverflow(page);

    await page.getByTestId("case-E03").click();
    await expect(detail).toBeVisible();
    await assertNoHorizontalOverflow(page);
    await assertElementNoHorizontalOverflow(detail.locator(".cs-d-body"));

    const narrowBox = await detail.boundingBox();
    expect(narrowBox).not.toBeNull();
    expect(narrowBox.x).toBeGreaterThanOrEqual(0);
    expect(narrowBox.x + narrowBox.width).toBeLessThanOrEqual(840 + 2);

    await detail.getByTestId("detail-close").click();
    await expect(detail).toBeHidden();
    await expect(page.getByTestId("case-E03")).toBeVisible();

    guards.assertClean();
  });
});
