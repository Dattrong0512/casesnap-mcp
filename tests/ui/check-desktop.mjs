import { _electron } from "playwright";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";

function parseArgs(argv) {
  const args = {};
  for (let i = 0; i < argv.length; i++) {
    const token = argv[i];
    if (!token.startsWith("--")) {
      throw new Error(`Unexpected argument: ${token}`);
    }
    const eq = token.indexOf("=");
    const key = eq === -1 ? token.slice(2) : token.slice(2, eq);
    const val = eq === -1 ? argv[++i] : token.slice(eq + 1);
    if (!val || val.startsWith("--")) {
      throw new Error(`Missing value for --${key}`);
    }
    args[key] = val;
  }

  const exe = args.exe;
  const data = args.data;
  const out = args.out;
  const port = Number(args.port ?? 59941);

  if (!exe || !data || !out) {
    throw new Error(
      "Usage: node tests/ui/check-desktop.mjs --exe <abs-CaseSnap.exe> --data <isolated-data-dir> --port <port> --out <screenshots-dir>"
    );
  }
  if (!path.isAbsolute(exe)) {
    throw new Error(`--exe must be an absolute path: ${exe}`);
  }
  if (!fs.existsSync(exe) || !fs.statSync(exe).isFile()) {
    throw new Error(`--exe not found or not a file: ${exe}`);
  }
  if (!fs.existsSync(data) || !fs.statSync(data).isDirectory()) {
    throw new Error(`--data not found or not a directory: ${data}`);
  }
  if (!Number.isInteger(port) || port <= 0 || port > 65535) {
    throw new Error(`--port must be a valid TCP port: ${args.port}`);
  }

  fs.mkdirSync(out, { recursive: true });
  return { exe, data: path.resolve(data), out: path.resolve(out), port };
}

function redactUrl(raw) {
  try {
    const u = new URL(raw);
    return `${u.origin}${u.pathname}`;
  } catch {
    return raw.startsWith("data:") ? "data:<redacted>" : "<invalid-url>";
  }
}

function assert(condition, message) {
  if (!condition) throw new Error(message);
}

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function waitForPairedApp(page, expectedPort, timeoutMs = 45_000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    const currentUrl = page.url();
    if (currentUrl.startsWith("data:")) {
      const failedText = await page
        .locator("h1")
        .textContent({ timeout: 400 })
        .catch(() => "");
      if (failedText && /could not start/i.test(failedText)) {
        const detail = await page
          .locator("p")
          .textContent({ timeout: 400 })
          .catch(() => "");
        throw new Error(`Desktop failed to start CaseSnap backend: ${detail.trim() || failedText.trim()}`);
      }
    } else if (/^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?\//i.test(currentUrl)) {
      const parsed = new URL(currentUrl);
      if (!parsed.pathname.startsWith("/pair")) {
        if (String(parsed.port) !== String(expectedPort)) {
          throw new Error(`Expected CaseSnap host on port ${expectedPort}, got ${redactUrl(currentUrl)}`);
        }
        const brandVisible = await page.getByTestId("brand-logo").isVisible().catch(() => false);
        if (brandVisible) return parsed.origin;
      }
    }
    await delay(250);
  }
  throw new Error(`Timed out waiting for paired CaseSnap UI (last URL: ${redactUrl(page.url())})`);
}

async function fetchJsonInPage(page, apiPath) {
  const res = await page.evaluate(async (p) => {
    const r = await fetch(p, { cache: "no-store", headers: { Accept: "application/json" } });
    const text = await r.text();
    let json = null;
    try {
      json = text ? JSON.parse(text) : null;
    } catch {
      json = null;
    }
    return { ok: r.ok, status: r.status, json };
  }, apiPath);
  if (!res.ok || !res.json) {
    throw new Error(`GET ${apiPath} failed with HTTP ${res.status}`);
  }
  return res.json;
}

async function decodeImageInPage(page, src, label) {
  assert(typeof src === "string" && src.startsWith("/api/"), `${label} has unexpected URL: ${src}`);
  const result = await page.evaluate(
    (url) =>
      new Promise((resolve) => {
        const img = new Image();
        const timer = setTimeout(() => resolve({ ok: false, error: "timeout" }), 15_000);
        img.onload = () => {
          clearTimeout(timer);
          resolve({
            ok: img.naturalWidth > 0 && img.naturalHeight > 0,
            width: img.naturalWidth,
            height: img.naturalHeight,
          });
        };
        img.onerror = () => {
          clearTimeout(timer);
          resolve({ ok: false, error: "load error" });
        };
        img.src = url;
      }),
    src
  );
  if (!result.ok) {
    throw new Error(`${label} failed to decode image (${result.error || `${result.width}x${result.height}`})`);
  }
  return result;
}

async function decodeVideoInPage(page, src, label) {
  assert(typeof src === "string" && src.startsWith("/api/"), `${label} has unexpected URL: ${src}`);
  const result = await page.evaluate(
    (url) =>
      new Promise((resolve) => {
        const video = document.createElement("video");
        video.muted = true;
        video.playsInline = true;
        video.preload = "auto";
        const cleanup = () => {
          video.pause();
          video.removeAttribute("src");
          video.load();
        };
        const timer = setTimeout(() => {
          cleanup();
          resolve({ ok: false, error: `timeout (readyState=${video.readyState})` });
        }, 20_000);
        const onReady = () => {
          if (video.videoWidth > 0 && video.videoHeight > 0 && video.readyState >= 2) {
            clearTimeout(timer);
            const info = { ok: true, width: video.videoWidth, height: video.videoHeight, duration: video.duration };
            cleanup();
            resolve(info);
          }
        };
        video.addEventListener("loadeddata", onReady);
        video.addEventListener("canplay", onReady);
        video.addEventListener("error", () => {
          clearTimeout(timer);
          const code = video.error?.code ?? "unknown";
          cleanup();
          resolve({ ok: false, error: `media error code=${code}` });
        });
        video.src = url;
        video.load();
      }),
    src
  );
  if (!result.ok) {
    throw new Error(`${label} failed to decode video (${result.error})`);
  }
  return result;
}

function artifactUrlOf(runId, art) {
  if (!art) return "";
  if (typeof art.url === "string" && art.url.startsWith("/api/")) return art.url;
  const id = art.artifactId || art.id;
  return id ? `/api/runs/${encodeURIComponent(runId)}/evidence/artifacts/${encodeURIComponent(id)}/content` : "";
}

function findArtifact(artifacts, kindPrefix, mimePrefix) {
  return (artifacts || []).find(
    (a) =>
      !a.isDeleted &&
      (String(a.kind || "").toLowerCase() === kindPrefix ||
        String(a.contentType || "").toLowerCase().startsWith(mimePrefix))
  );
}

async function cleanupElectron(electronApp, userDataDir) {
  if (electronApp) {
    const proc = electronApp.process();
    try {
      await Promise.race([electronApp.close(), delay(8_000)]);
    } catch {
      // Fallback below if tray/window prevented graceful exit.
    }
    if (proc && proc.exitCode === null) {
      try {
        proc.kill();
      } catch {
        // Already exited.
      }
    }
  }
  if (userDataDir) {
    for (let attempt = 0; attempt < 5; attempt++) {
      try {
        fs.rmSync(userDataDir, { recursive: true, force: true });
        break;
      } catch {
        await delay(250);
      }
    }
  }
}

async function getWindowState(electronApp, page) {
  const win = await electronApp.browserWindow(page);
  return win.evaluate((w) => {
    const [width, height] = w.getContentSize();
    return { width, height, maximized: w.isMaximized() };
  });
}

async function resizeWindow(electronApp, page, width, height) {
  const win = await electronApp.browserWindow(page);
  await win.evaluate(
    (w, size) => {
      if (w.isMaximized()) w.unmaximize();
      w.setContentSize(Math.round(size.width), Math.round(size.height));
    },
    { width, height }
  );
  await page.evaluate(
    () => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)))
  );
  await delay(150);
  return page.evaluate(() => ({ width: window.innerWidth, height: window.innerHeight }));
}

async function restoreWindowState(electronApp, page, state) {
  const win = await electronApp.browserWindow(page);
  await win.evaluate((w, s) => {
    if (s.maximized) {
      w.maximize();
    } else {
      if (w.isMaximized()) w.unmaximize();
      w.setContentSize(s.width, s.height);
    }
  }, state);
  await page.evaluate(
    () => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)))
  );
  await delay(150);
}

async function assertNoHorizontalOverflow(page, label) {
  const metrics = await page.evaluate(() => ({
    innerWidth: window.innerWidth,
    innerHeight: window.innerHeight,
    docClientWidth: document.documentElement.clientWidth,
    docScrollWidth: document.documentElement.scrollWidth,
    bodyScrollWidth: document.body ? document.body.scrollWidth : 0,
  }));
  assert(
    metrics.docScrollWidth <= metrics.docClientWidth + 1 &&
      metrics.bodyScrollWidth <= metrics.docClientWidth + 1,
    `${label}: horizontal overflow detected (clientWidth=${metrics.docClientWidth}, docScrollWidth=${metrics.docScrollWidth}, bodyScrollWidth=${metrics.bodyScrollWidth})`
  );
  return metrics;
}

async function assertBrandLogoLoaded(page, label) {
  const logo = await page.evaluate(() => {
    const el = document.querySelector('[data-testid="brand-logo"]');
    if (!el) return { found: false };
    const img = el.tagName === "IMG" ? el : el.querySelector("img");
    if (!img) return { found: true, isImg: false, tag: el.tagName };
    return {
      found: true,
      isImg: true,
      src: img.getAttribute("src") || "",
      currentSrc: img.currentSrc || "",
      complete: img.complete,
      naturalWidth: img.naturalWidth,
      naturalHeight: img.naturalHeight,
    };
  });
  assert(logo.found, `${label}: brand-logo element not found.`);
  assert(logo.isImg, `${label}: brand-logo is not an <img> (found ${logo.tag}).`);
  assert(
    logo.src.includes("/app-icon.png") || logo.currentSrc.includes("/app-icon.png"),
    `${label}: brand-logo expected /app-icon.png, got "${logo.src || logo.currentSrc}".`
  );
  assert(
    logo.complete && logo.naturalWidth > 0 && logo.naturalHeight > 0,
    `${label}: brand-logo /app-icon.png failed to load (complete=${logo.complete}, size=${logo.naturalWidth}x${logo.naturalHeight}).`
  );
}

async function assertPipelineRowFit(page, label) {
  const e03Row = page.locator('[data-testid="case-E03"].is-failed');
  await e03Row.waitFor({ state: "visible", timeout: 10_000 });
  const reproBtn = e03Row.getByTestId("reproduce");
  await reproBtn.waitFor({ state: "visible", timeout: 5_000 });
  await reproBtn.scrollIntoViewIfNeeded();

  const check = await page.evaluate(() => {
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const clippedTitles = [];
    const titleSelector = ".case-title > span";
    for (const row of document.querySelectorAll(".case-line")) {
      if (row.offsetParent === null) continue;
      const title = row.querySelector(titleSelector);
      if (!title?.textContent.trim()) {
        clippedTitles.push({ caseId: row.dataset.testid, reason: "Missing title" });
        continue;
      }
      const rect = title.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0 || rect.left < -1 || rect.right > vw + 1 ||
          title.scrollWidth > title.clientWidth + 1 || title.scrollHeight > title.clientHeight + 1) {
        clippedTitles.push({
          caseId: row.getAttribute("data-testid") || "unknown",
          text: (title.textContent || "").trim(),
          clientWidth: title.clientWidth,
          scrollWidth: title.scrollWidth,
            clientHeight: title.clientHeight,
            scrollHeight: title.scrollHeight,
          right: Math.round(rect.right),
          vw,
        });
      }
    }

    const row = document.querySelector('[data-testid="case-E03"]');
    const title = row?.querySelector(titleSelector) || null;
    const repro = row?.querySelector('[data-testid="reproduce"]') || null;
    const reproRect = repro ? repro.getBoundingClientRect() : null;
    const hit =
      reproRect && reproRect.width > 0 && reproRect.height > 0
        ? document.elementFromPoint(reproRect.left + reproRect.width / 2, reproRect.top + reproRect.height / 2)
        : null;

    return {
      vw,
      vh,
      clippedTitles,
      e03TitleText: (title?.textContent || "").trim(),
      reproFound: Boolean(repro),
      reproDisabled: Boolean(repro && repro.hasAttribute("disabled")),
      reproRect: reproRect
        ? {
            left: Math.round(reproRect.left),
            top: Math.round(reproRect.top),
            right: Math.round(reproRect.right),
            bottom: Math.round(reproRect.bottom),
            width: Math.round(reproRect.width),
            height: Math.round(reproRect.height),
          }
        : null,
      reproReachable: Boolean(hit && repro && (hit === repro || repro.contains(hit))),
    };
  });

  assert(check.e03TitleText.length > 0, `${label}: E03 row title is empty.`);
  assert(
    check.clippedTitles.length === 0,
    `${label}: clipped pipeline row title(s): ${JSON.stringify(check.clippedTitles)}`
  );
  assert(check.reproFound && !check.reproDisabled, `${label}: E03 Reproduce button missing or disabled.`);
  assert(
    check.reproRect &&
      check.reproRect.width > 0 &&
      check.reproRect.height > 0 &&
      check.reproRect.left >= 0 &&
      check.reproRect.right <= check.vw + 1 &&
      check.reproRect.top >= 0 &&
      check.reproRect.bottom <= check.vh + 1,
    `${label}: E03 Reproduce button outside viewport (${JSON.stringify(check.reproRect)} vs ${check.vw}x${check.vh}).`
  );
  assert(check.reproReachable, `${label}: E03 Reproduce button is obscured and not reachable.`);
}

async function main() {
  const { exe, data, out, port } = parseArgs(process.argv.slice(2));
  const userDataDir = fs.mkdtempSync(path.join(os.tmpdir(), "casesnap-desktop-check-"));
  let electronApp = null;

  try {
    electronApp = await _electron.launch({
      executablePath: exe,
      args: [`--user-data-dir=${userDataDir}`],
      env: {
        ...process.env,
        CaseSnap__DataDirectory: data,
        CaseSnap__Port: String(port),
      },
      timeout: 45_000,
    });

    const page = await electronApp.firstWindow({ timeout: 45_000 });
    const pageErrors = [];
    page.on("pageerror", (err) => pageErrors.push(err.message));
    const shot = (name) => page.screenshot({ path: path.join(out, name), scale: "css" });

    const origin = await waitForPairedApp(page, port);

    const pairingVisible = await page.getByTestId("pairing-banner").isVisible().catch(() => false);
    assert(!pairingVisible, "Desktop session is unpaired (pairing-banner visible).");

    const bridge = await page.evaluate(() => ({
      desktop: window.caseSnapDesktop || null,
      live: window.caseSnapLive === true,
    }));
    assert(bridge.desktop?.isDesktop === true, "window.caseSnapDesktop.isDesktop is not true.");
    assert(typeof bridge.desktop?.platform === "string" && bridge.desktop.platform.length > 0, "Missing desktop platform.");
    assert(bridge.live, "window.caseSnapLive is not true.");

    await page.locator("#sidebar-runs").getByText("AUTH-123").first().waitFor({ state: "visible", timeout: 15_000 });

    // Ensure R001 (failed E03 + coverage report) is active; R002 is newer so deep-link to R001 when needed.
    const isR001Ready = async () => {
      const hasCov = await page.getByTestId("coverage").isVisible().catch(() => false);
      const hasFailedE03 = await page.locator('[data-testid="case-E03"].is-failed').isVisible().catch(() => false);
      return hasCov && hasFailedE03;
    };

    if (!(await isR001Ready())) {
      await page.goto(`${origin}/runs/AUTH-123/R001`, { waitUntil: "domcontentloaded" });
      await page.getByTestId("brand-logo").waitFor({ state: "visible", timeout: 15_000 });
      if (!(await isR001Ready())) {
        await page.evaluate(() => {
          location.hash = "#/runs/AUTH-123/R001";
        });
        await delay(300);
      }
    }

    await page.getByTestId("coverage").waitFor({ state: "visible", timeout: 15_000 });
    await page.locator('[data-testid="case-E03"].is-failed').waitFor({ state: "visible", timeout: 15_000 });

    // 1. pipeline.png (original dimensions) + responsive desktop fit checks
    await shot("pipeline.png");

    const origWindowState = await getWindowState(electronApp, page);
    const viewports = {};

    viewports.pipelineWide = await resizeWindow(electronApp, page, 1920, 1080);
    await assertNoHorizontalOverflow(page, "pipeline-wide");
    await assertBrandLogoLoaded(page, "pipeline-wide");
    await assertPipelineRowFit(page, "pipeline-wide");
    await shot("pipeline-wide.png");

    viewports.pipelineCompact = await resizeWindow(electronApp, page, 1024, 690);
    await assertNoHorizontalOverflow(page, "pipeline-compact");
    await assertBrandLogoLoaded(page, "pipeline-compact");
    await assertPipelineRowFit(page, "pipeline-compact");
    await shot("pipeline-compact.png");

    await restoreWindowState(electronApp, page, origWindowState);

    // 2. coverage-diff.png (with hover test attribution; Escape closes tooltip then panel)
    await page.getByTestId("coverage").click();
    await page.getByTestId("coverage-panel").waitFor({ state: "visible", timeout: 10_000 });
    const coveredLine = page.locator('[data-testid="cov-line"][data-covered="true"]').first();
    await coveredLine.waitFor({ state: "visible", timeout: 10_000 });
    await coveredLine.hover();
    await page.getByTestId("cov-tooltip").waitFor({ state: "visible", timeout: 5_000 });
    const tooltipText = ((await page.getByTestId("cov-tooltip").textContent()) || "").trim();
    assert(tooltipText.length > 0, "Coverage attribution tooltip was empty.");
    await shot("coverage-diff.png");

    await page.keyboard.press("Escape");
    await page.getByTestId("cov-tooltip").waitFor({ state: "detached", timeout: 5_000 });
    assert(await page.getByTestId("coverage-panel").isVisible(), "First Escape should only close tooltip, not coverage panel.");
    await page.keyboard.press("Escape");
    await page.getByTestId("coverage-panel").waitFor({ state: "detached", timeout: 5_000 });

    // 3. settings.png
    await page.getByTestId("settings").click();
    await page.getByTestId("dialog-settings").waitFor({ state: "visible", timeout: 5_000 });
    await shot("settings.png");
    await page.keyboard.press("Escape");
    await page.getByTestId("dialog-settings").waitFor({ state: "detached", timeout: 5_000 });

    // 4. profiles.png (opened from URL account button)
    await page.getByTestId("profiles-open").click();
    await page.getByTestId("live-profiles-dialog").waitFor({ state: "visible", timeout: 5_000 });
    await page.getByTestId("profile-save").waitFor({ state: "visible", timeout: 5_000 });
    await page.waitForFunction(
      () => {
        const btn = document.querySelector('[data-testid="profile-save"]');
        return Boolean(btn && !btn.hasAttribute("disabled"));
      },
      null,
      { timeout: 10_000 }
    );
    await shot("profiles.png");
    await page.keyboard.press("Escape");
    await page.getByTestId("live-profiles-dialog").waitFor({ state: "detached", timeout: 5_000 });

    // 5. evidence-e03.png
    await page.getByTestId("nav-evidence").click();
    await page.getByTestId("evidence-screen").waitFor({ state: "visible", timeout: 10_000 });
    const openedId = ((await page.getByTestId("detail-case-id").textContent().catch(() => "")) || "").trim();
    if (openedId !== "E03") {
      await page.getByTestId("case-E03").click();
    }
    await page.getByTestId("detail-case-id").waitFor({ state: "visible", timeout: 10_000 });
    assert(((await page.getByTestId("detail-case-id").textContent()) || "").trim() === "E03", "Expected E03 open in detail panel.");
    const origStatusText = ((await page.getByTestId("detail-case-status").textContent()) || "").trim();
    assert(/failed/i.test(origStatusText), `Expected E03 status Failed, got: ${origStatusText}`);

    await shot("evidence-overview.png");
    await page.getByRole("tab", { name: /Media/ }).click();
    const detailShotImg = page.getByTestId("detail-shot-open").locator("img");
    const checkPlayer = async (url) => {
      await page.getByRole("button", { name: "Video", exact: true }).click();
      await page.waitForFunction(expected => {
        const video = document.querySelector(".cs-d-video-wrap video");
        return video?.getAttribute("src") === expected && video.readyState >= 1 && video.videoWidth > 0;
      }, url, { timeout: 10000 });
      await page.locator(".cs-d-video-wrap video").evaluate(async video => {
        video.muted = true;
        await video.play();
      });
      await page.waitForFunction(() => document.querySelector(".cs-d-video-wrap video")?.currentTime > 0);
      await page.getByRole("button", { name: "Screenshot", exact: true }).click();
    };
    await detailShotImg.waitFor({ state: "visible", timeout: 10_000 });
    const origShotSrc = await detailShotImg.getAttribute("src");
    assert(origShotSrc, "Original E03 screenshot src missing.");
    await decodeImageInPage(page, origShotSrc, "Original E03 screenshot");

    // Snapshot original E03 data and prior diagnostic replays before running Reproduce.
    const pipelineBefore = await fetchJsonInPage(page, "/api/runs/R001/pipeline");
    const e03Before = (pipelineBefore.cases || []).find((c) => c.caseId === "E03");
    assert(e03Before, "E03 not found in R001 pipeline.");
    const origAttempts = e03Before.attempts || [];
    const origArtifactIds = new Set(
      origAttempts.flatMap((a) => (a.artifacts || []).filter((x) => !x.isDeleted).map((x) => x.artifactId || x.id))
    );
    const origVideoArt = findArtifact(
      origAttempts.flatMap((a) => a.artifacts || []),
      "video",
      "video/"
    );

    const replayBefore = await fetchJsonInPage(page, "/api/runs/R001/cases/E03/reproduce");
    assert(origVideoArt, "Original E03 video missing.");
    await checkPlayer(artifactUrlOf("R001", origVideoArt));
    const priorReplayIds = new Set((replayBefore.history || []).map((h) => h.id));

    await shot("evidence-e03.png");

    viewports.evidenceWide = await resizeWindow(electronApp, page, 1800, 1000);
    await assertNoHorizontalOverflow(page, "evidence-wide");
    await shot("evidence-wide.png");

    viewports.evidenceCompact = await resizeWindow(electronApp, page, 1024, 680);
    await assertNoHorizontalOverflow(page, "evidence-compact");
    await shot("evidence-compact.png");

    await restoreWindowState(electronApp, page, origWindowState);

    // 6. Click real Reproduce on E03, confirm live, then confirm new diagnostic screenshot & video decode on SAME case.
    const reproBtn = page.getByTestId("live-detail-mounted").getByTestId("reproduce");
    await reproBtn.waitFor({ state: "visible", timeout: 5_000 });
    await reproBtn.click();

    await page.getByTestId("repro-live").waitFor({ state: "visible", timeout: 20_000 });
    await page.getByTestId("repro-live").waitFor({ state: "detached", timeout: 120_000 });

    const detailAfterId = ((await page.getByTestId("detail-case-id").textContent()) || "").trim();
    assert(detailAfterId === "E03", `Expected detail panel to stay on E03 after Reproduce, got: ${detailAfterId}`);
    const statusAfterText = ((await page.getByTestId("detail-case-status").textContent()) || "").trim();
    assert(/failed/i.test(statusAfterText), `Expected original E03 status Failed preserved, got: ${statusAfterText}`);

    await page.locator(".cs-d-replays").waitFor({ state: "visible", timeout: 10_000 });

    const replayAfter = await fetchJsonInPage(page, "/api/runs/R001/cases/E03/reproduce");
    const newest = (replayAfter.history || []).find((h) => !priorReplayIds.has(h.id));
    assert(newest, "No new diagnostic replay entry found after Reproduce completed.");

    const diagShot = findArtifact(newest.artifacts, "screenshot", "image/");
    const diagVideo = findArtifact(newest.artifacts, "video", "video/");
    assert(diagShot, "New diagnostic replay is missing a screenshot artifact.");
    assert(diagVideo, "New diagnostic replay is missing a video artifact.");
    assert(!origArtifactIds.has(diagShot.artifactId), "Diagnostic screenshot reused an original artifactId.");
    assert(!origArtifactIds.has(diagVideo.artifactId), "Diagnostic video reused an original artifactId.");

    const diagShotUrl = artifactUrlOf("R001", diagShot);
    const diagVideoUrl = artifactUrlOf("R001", diagVideo);
    await decodeImageInPage(page, diagShotUrl, "Diagnostic E03 screenshot");
    await decodeVideoInPage(page, diagVideoUrl, "Diagnostic E03 video");
    await page.getByRole("button", { name: /Replay #\d+ media/ }).first().click();
    assert(await detailShotImg.getAttribute("src") === diagShotUrl, "Replay viewer loaded a different screenshot.");
    await checkPlayer(diagVideoUrl);
    await page.getByRole("button", { name: "Original run" }).click();

    // 7. Verify original E03 result and original media remain completely intact.
    const pipelineAfter = await fetchJsonInPage(page, "/api/runs/R001/pipeline");
    const e03After = (pipelineAfter.cases || []).find((c) => c.caseId === "E03");
    assert(e03After, "E03 missing from R001 pipeline after Reproduce.");
    assert(e03After.status === e03Before.status, `E03 status mutated: ${e03Before.status} -> ${e03After.status}`);
    assert(
      (e03After.attempts || []).length === origAttempts.length,
      `E03 attempt count mutated: ${origAttempts.length} -> ${(e03After.attempts || []).length}`
    );
    const afterArtifactIds = new Set(
      (e03After.attempts || []).flatMap((a) => (a.artifacts || []).filter((x) => !x.isDeleted).map((x) => x.artifactId || x.id))
    );
    for (const id of origArtifactIds) {
      assert(afterArtifactIds.has(id), `Original E03 artifact missing after Reproduce: ${id}`);
    }
    const shotSrcAfter = await detailShotImg.getAttribute("src");
    assert(shotSrcAfter === origShotSrc, `Original E03 screenshot src changed: ${origShotSrc} -> ${shotSrcAfter}`);
    await decodeImageInPage(page, shotSrcAfter, "Original E03 screenshot (post-Reproduce)");
    if (origVideoArt) {
      await decodeVideoInPage(page, artifactUrlOf("R001", origVideoArt), "Original E03 video (post-Reproduce)");
    }

    assert(pageErrors.length === 0, `Uncaught page errors: ${pageErrors.join(" | ")}`);

    console.log(
      JSON.stringify(
        {
          ok: true,
          origin,
          ticket: "AUTH-123",
          runId: "R001",
          screenshots: [
            "pipeline.png",
            "pipeline-wide.png",
            "pipeline-compact.png",
            "coverage-diff.png",
            "settings.png",
            "profiles.png",
            "evidence-e03.png",
            "evidence-wide.png",
            "evidence-compact.png",
          ],
          viewports,
          diagnosticReplayId: newest.id,
        },
        null,
        2
      )
    );
  } finally {
    await cleanupElectron(electronApp, userDataDir);
  }
}

main().catch((err) => {
  console.error(err instanceof Error ? err.message : String(err));
  process.exit(1);
});
