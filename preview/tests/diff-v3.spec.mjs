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
      if (origin !== BASE_ORIGIN) externalRequests.push(url);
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
      document.querySelector('[data-testid="coverage-panel"]'),
      document.querySelector("main"),
      document.body
    ].filter(Boolean);
    for (const el of candidates) {
      const rgb = parseRgb(getComputedStyle(el).backgroundColor);
      if (rgb) return 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
    }
    return 1;
  });
}

async function assertNoHorizontalOverflow(page) {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.innerWidth + 2);
}

test.describe("Coverage diff v3", () => {
  test("light mode diff panel, hover/keyboard tooltips, uncovered & attribution states, panel width, and v3-diff.png", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 1280, height: 860 });
    await page.goto("/#AUTH-123/pipeline");

    const covBtn = page.getByTestId("coverage");
    await expect(covBtn).toBeVisible();
    await expect(covBtn).toContainText("92%");
    await expect(page.locator("body")).not.toHaveClass(/cov-diff-open/);

    await covBtn.click();

    const panel = page.getByTestId("coverage-panel");
    await expect(panel).toBeVisible();
    await expect(page.locator("body")).toHaveClass(/cov-diff-open/);

    // Right panel widens while diff is open.
    const panelBox = await page.getByTestId("detail-panel").boundingBox();
    expect(panelBox).toBeTruthy();
    expect(panelBox.width).toBeGreaterThanOrEqual(480);

    // Thin metric strip: Lines, Branches, Functions + revision.
    const metrics = panel.getByTestId("cov-metrics");
    await expect(metrics).toBeVisible();
    await expect(metrics).toContainText("Lines");
    await expect(metrics).toContainText("92%");
    await expect(metrics).toContainText("Branches");
    await expect(metrics).toContainText("85%");
    await expect(metrics).toContainText("Functions");
    await expect(metrics).toContainText("95%");
    await expect(metrics).toContainText("9f3a1c2");

    // Collapsible file headers and hunk headers.
    const files = panel.getByTestId("cov-file");
    expect(await files.count()).toBeGreaterThanOrEqual(2);
    await expect(panel).toContainText("lockoutPolicy.ts");
    await expect(panel.getByTestId("cov-hunk").first()).toContainText("@@");

    const firstToggle = panel.getByTestId("cov-file-toggle").first();
    await expect(firstToggle).toHaveAttribute("aria-expanded", "true");
    await firstToggle.click();
    await expect(firstToggle).toHaveAttribute("aria-expanded", "false");
    await firstToggle.click();
    await expect(firstToggle).toHaveAttribute("aria-expanded", "true");

    // Separate old/new monospace line numbers and distinct added/removed backgrounds.
    const addedLine = panel.locator('[data-testid="cov-line"][data-kind="added"]').first();
    const removedLine = panel.locator('[data-testid="cov-line"][data-kind="removed"]').first();
    await expect(addedLine.locator(".cov-ln-old")).toHaveText("");
    await expect(addedLine.locator(".cov-ln-new")).toHaveText(/\d+/);
    await expect(removedLine.locator(".cov-ln-old")).toHaveText(/\d+/);
    await expect(removedLine.locator(".cov-ln-new")).toHaveText("");

    const [addedBg, removedBg] = await Promise.all([
      addedLine.evaluate((el) => getComputedStyle(el).backgroundColor),
      removedLine.evaluate((el) => getComputedStyle(el).backgroundColor)
    ]);
    expect(addedBg).not.toBe("rgba(0, 0, 0, 0)");
    expect(removedBg).not.toBe("rgba(0, 0, 0, 0)");
    expect(addedBg).not.toBe(removedBg);

    // Distinct coverage gutter states: covered, uncovered, null.
    await expect(panel.locator('[data-testid="cov-gutter"].is-cov-hit').first()).toBeVisible();
    await expect(panel.locator('[data-testid="cov-gutter"].is-cov-miss').first()).toBeVisible();
    await expect(panel.locator('[data-testid="cov-gutter"].is-cov-none').first()).toBeVisible();

    const tooltip = panel.getByTestId("cov-tooltip");

    // Hover on covered line reveals covering test IDs.
    const coveredWithTests = panel.locator('[data-testid="cov-line"][data-covered="true"][data-cov-tests*="U01"]').first();
    await coveredWithTests.hover();
    await expect(tooltip).toBeVisible();
    await expect(tooltip).toContainText("U01");

    // Keyboard focus on uncovered line reveals uncovered status.
    const uncoveredLine = panel.locator('[data-testid="cov-line"][data-covered="false"]').first();
    await uncoveredLine.focus();
    await expect(tooltip).toBeVisible();
    await expect(tooltip).toContainText(/Uncovered/i);

    // Keyboard focus on covered line without testIds reveals attribution unavailable.
    const unattributedLine = panel.locator('[data-testid="cov-line"][data-covered="true"][data-cov-tests=""]').first();
    await unattributedLine.focus();
    await expect(tooltip).toBeVisible();
    await expect(tooltip).toContainText(/attribution unavailable/i);

    // Escape dismisses tooltip cleanly.
    await page.keyboard.press("Escape");
    await expect(tooltip).toBeHidden();

    await expect.poll(() => getSurfaceLuminance(page)).toBeGreaterThan(0.5);
    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v3-diff.png"), fullPage: true });

    // Closing panel removes body widening class.
    await page.getByTestId("detail-close").click();
    await expect(panel).toBeHidden();
    await expect(page.locator("body")).not.toHaveClass(/cov-diff-open/);

    guards.assertClean();
  });

  test("dark mode diff panel and v3-diff-dark.png", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 1280, height: 860 });
    await page.goto("/#AUTH-123/pipeline");

    await page.locator("#btn-more-menu").click();
    await page.locator('[data-more-action="toggle-theme"]').click();
    await expect.poll(() => getSurfaceLuminance(page)).toBeLessThan(0.35);

    await page.getByTestId("coverage").click();
    const panel = page.getByTestId("coverage-panel");
    await expect(panel).toBeVisible();
    await expect(panel).toContainText("lockoutPolicy.ts");

    await assertNoHorizontalOverflow(page);
    await waitForUiSettled(page);
    await page.screenshot({ path: screenshotPath("v3-diff-dark.png"), fullPage: true });

    guards.assertClean();
  });

  test("mobile responsive layout and tap tooltip without horizontal overflow", async ({ page }) => {
    const guards = attachGuards(page);

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto("/#AUTH-123/pipeline");

    await page.getByTestId("coverage").click();
    const panel = page.getByTestId("coverage-panel");
    await expect(panel).toBeVisible();
    await assertNoHorizontalOverflow(page);

    // Tap covered line reveals tooltip within viewport.
    const coveredLine = panel.locator('[data-testid="cov-line"][data-covered="true"][data-cov-tests*="U01"]').first();
    await coveredLine.click();
    const tooltip = panel.getByTestId("cov-tooltip");
    await expect(tooltip).toBeVisible();
    await expect(tooltip).toContainText("U01");

    const tipBox = await tooltip.boundingBox();
    expect(tipBox).toBeTruthy();
    expect(tipBox.x).toBeGreaterThanOrEqual(0);
    expect(tipBox.x + tipBox.width).toBeLessThanOrEqual(392);

    // Tap uncovered line updates tooltip.
    const uncoveredLine = panel.locator('[data-testid="cov-line"][data-covered="false"]').first();
    await uncoveredLine.click();
    await expect(tooltip).toContainText(/Uncovered/i);
    await assertNoHorizontalOverflow(page);

    await page.getByTestId("detail-close").click();
    await expect(page.locator("body")).not.toHaveClass(/cov-diff-open/);

    guards.assertClean();
  });

  test("live mode uses run.coverage without mock fallback, escapes XSS, and drops consent/git exports", async ({ page }) => {
    const guards = attachGuards(page);

    await page.goto("/#AUTH-123/pipeline");

    const result = await page.evaluate(async () => {
      const mod = await import("./coverage.js");
      const exportsList = Object.keys(mod).sort();

      window.caseSnapLive = true;
      window.__covXssFired = false;

      const noFallbackSummary = mod.coverageSummary({
        id: "R042",
        ticket: "AUTH-123",
        project: "my-app"
      });

      const host = document.createElement("div");
      document.body.appendChild(host);

      const xssPayload = `<img src=x onerror="window.__covXssFired=true">`;
      const liveRun = {
        id: "R099",
        ticket: "SEC-1",
        project: "my-app",
        coverage: {
          runId: "R099",
          projectId: "my-app",
          revision: `a1b2c3d${xssPayload}`,
          baseRevision: "0001112",
          sourceTool: "c8",
          measurementScope: "changed_lines",
          lines: { covered: 1, total: 2 },
          branches: { covered: 1, total: 1 },
          functions: { covered: 1, total: 1 },
          files: [
            {
              path: `src/sec/${xssPayload}.ts`,
              lines: { covered: 1, total: 2 },
              uncoveredLines: [15],
              diff: [
                {
                  oldLine: null,
                  newLine: 14,
                  kind: "added",
                  text: `const safe = "${xssPayload}";`,
                  covered: true,
                  testIds: [`T1${xssPayload}`]
                },
                {
                  oldLine: null,
                  newLine: 15,
                  kind: "added",
                  text: "return fallback();",
                  covered: false,
                  testIds: []
                }
              ]
            }
          ],
          measuredAt: "2026-12-30T15:00:00Z",
          reportArtifactRef: "reports/sec-1.html"
        }
      };

      const liveSummary = mod.coverageSummary(liveRun);
      const cleanup = mod.mountCoverage({ root: host, run: liveRun, project: "my-app" });
      const hasBodyClassDuringMount = document.body.classList.contains("cov-diff-open");
      const injectedImgCount = host.querySelectorAll("img").length;
      const renderedText = host.textContent || "";

      cleanup();
      const hasBodyClassAfterCleanup = document.body.classList.contains("cov-diff-open");
      host.remove();
      window.caseSnapLive = false;

      return {
        exportsList,
        noFallbackSummary,
        liveSummary,
        hasBodyClassDuringMount,
        hasBodyClassAfterCleanup,
        injectedImgCount,
        xssFired: window.__covXssFired,
        renderedText
      };
    });

    expect(result.exportsList).toEqual([
      "coverageSummary",
      "getCoveragePreference",
      "mountCoverage",
      "setCoveragePreference"
    ]);
    expect(result.noFallbackSummary).toBe("");
    expect(result.liveSummary).toContain("50% coverage");
    expect(result.hasBodyClassDuringMount).toBe(true);
    expect(result.hasBodyClassAfterCleanup).toBe(false);
    expect(result.injectedImgCount).toBe(0);
    expect(result.xssFired).toBe(false);
    expect(result.renderedText).toContain("50%");
    expect(result.renderedText).toContain("<img src=x");

    guards.assertClean();
  });
});
