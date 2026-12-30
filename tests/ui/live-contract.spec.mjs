import { test, expect } from "@playwright/test";
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, "..", "..");
const WWWROOT = path.join(REPO_ROOT, "src", "CaseSnap.Server", "wwwroot");
const PREVIEW_DIR = path.join(REPO_ROOT, "preview");

const MIME = {
  ".html": "text/html; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".mjs": "application/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".webm": "video/webm",
  ".zip": "application/zip"
};

const TINY_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+X2dIAAAAASUVORK5CYII=",
  "base64"
);

function createFixtureState() {
  const runs = [
    {
      runId: "R001",
      projectId: "shop-web",
      ticketId: "SHOP-101",
      title: "Checkout discount validation",
      environment: "http://localhost:5173",
      revision: "a1b2c3d",
      status: "Completed",
      verdict: "Failed",
      totalCases: 3,
      completedCases: 3,
      passedCases: 2,
      failedCases: 1,
      evidenceIncomplete: false,
      seq: 5,
      createdAt: "2026-12-30T10:00:00Z",
      updatedAt: "2026-12-30T10:01:12Z"
    },
    {
      runId: "R002",
      projectId: "billing-api",
      ticketId: "BILL-204",
      title: "Invoice webhook retry",
      environment: "http://localhost:5174",
      revision: "e4f5a6b",
      status: "Running",
      verdict: "Pending",
      totalCases: 2,
      completedCases: 1,
      passedCases: 1,
      failedCases: 0,
      evidenceIncomplete: false,
      seq: 2,
      createdAt: "2026-12-30T11:00:00Z",
      updatedAt: "2026-12-30T11:00:20Z"
    }
  ];

  const pipelines = {
    R001: {
      runId: "R001",
      projectId: "shop-web",
      ticketId: "SHOP-101",
      title: "Checkout discount validation",
      environment: "http://localhost:5173",
      revision: "a1b2c3d",
      status: "Completed",
      verdict: "Failed",
      seq: 5,
      planLocked: true,
      evidenceIncomplete: false,
      durationMs: 4200,
      createdAt: "2026-12-30T10:00:00Z",
      updatedAt: "2026-12-30T10:01:12Z",
      completedAt: "2026-12-30T10:01:12Z",
      coverage: {
        lines: { covered: 84, total: 100, pct: 84 },
        branches: { covered: 18, total: 24, pct: 75 },
        functions: { covered: 11, total: 12, pct: 92 },
        scopeLabel: "Changed lines",
        sourceTool: "c8",
        revision: "a1b2c3d",
        baseRevision: "9988776",
        files: [
          { path: "src/checkout/discount.ts", covered: 42, total: 50, pct: 84, uncovered: ["31-38"] }
        ]
      },
      progress: {
        totalCases: 3,
        completedCases: 3,
        passedCases: 2,
        failedCases: 1,
        blockedCases: 0,
        pendingCases: 0,
        browserCases: 2,
        unitCases: 1,
        acTotal: 2,
        acPassed: 1,
        uncoveredAcIds: []
      },
      steps: [
        { key: "ticket", label: "Ticket", status: "Passed", summary: "SHOP-101 · 2 AC" },
        { key: "plan", label: "Test plan", status: "Passed", summary: "3 case(s) locked" },
        { key: "unit", label: "Unit · Agent", status: "Passed", summary: "1/1 completed" },
        { key: "browser", label: "Browser · casesnap-mcp", status: "Failed", summary: "2/2 completed" },
        { key: "report", label: "Report", status: "Failed", summary: "1/2 AC passed · Failed" }
      ],
      acceptanceCriteria: [
        { id: "AC-1", description: "Expired coupon shows error banner" },
        { id: "AC-2", description: "Valid coupon applies 10% discount" }
      ],
      cases: [
        {
          caseId: "B01",
          type: "browser",
          acIds: ["AC-1"],
          title: "Expired coupon rejects checkout",
          expected: "Error banner is visible",
          pageId: "checkout",
          role: "customer",
          source: "casesnap-mcp",
          status: "Failed",
          steps: [{ action: "open", value: "http://localhost:5173/checkout" }],
          assertions: [{ action: "visible", locator: "testid:coupon-error" }],
          attempts: [
            {
              attemptId: "att-b01-1",
              attemptNumber: 1,
              status: "Failed",
              source: "casesnap-mcp",
              summary: "Expected coupon error banner to be visible",
              expected: "Error banner is visible",
              actual: "Banner not rendered after submit",
              failedStep: "visible testid:coupon-error",
              durationMs: 2100,
              artifacts: [
                {
                  artifactId: "art-shot-1",
                  kind: "screenshot",
                  fileName: "b01-fail.png",
                  contentType: "image/png",
                  sizeBytes: 1200,
                  isDeleted: false,
                  contentUrl: "/api/runs/R001/evidence/artifacts/art-shot-1/content"
                },
                {
                  artifactId: "art-vid-1",
                  kind: "video",
                  fileName: "b01-replay.webm",
                  contentType: "video/webm",
                  sizeBytes: 8400,
                  isDeleted: false,
                  contentUrl: "/api/runs/R001/evidence/artifacts/art-vid-1/content"
                },
                {
                  artifactId: "art-trace-1",
                  kind: "trace",
                  fileName: "b01-trace.zip",
                  contentType: "application/zip",
                  sizeBytes: 4200,
                  isDeleted: false,
                  contentUrl: "/api/runs/R001/evidence/artifacts/art-trace-1/content"
                }
              ]
            }
          ]
        },
        {
          caseId: "B02",
          type: "browser",
          acIds: ["AC-2"],
          title: "Valid coupon applies discount",
          expected: "Subtotal reduced by 10%",
          pageId: "checkout",
          role: "customer",
          source: "casesnap-mcp",
          status: "Passed",
          steps: [{ action: "open", value: "/checkout" }],
          assertions: [{ action: "text", locator: "testid:total", value: "$90.00" }],
          attempts: [
            {
              attemptId: "att-b02-1",
              attemptNumber: 1,
              status: "Passed",
              source: "casesnap-mcp",
              summary: "Subtotal updated to $90.00",
              durationMs: 1400,
              artifacts: [
                {
                  artifactId: "art-shot-2",
                  kind: "screenshot",
                  fileName: "b02-pass.png",
                  contentType: "image/png",
                  sizeBytes: 980,
                  isDeleted: false,
                  contentUrl: "/api/runs/R001/evidence/artifacts/art-shot-2/content"
                }
              ]
            }
          ]
        },
        {
          caseId: "U01",
          type: "unit",
          acIds: ["AC-2"],
          title: "calculateDiscount clamps percentage",
          expected: "Returns 90 for 10% off 100",
          source: "Agent reported",
          status: "Passed",
          externalTestId: "DiscountTests.ClampsPercentage",
          attempts: [
            {
              attemptId: "att-u01-1",
              attemptNumber: 1,
              status: "Passed",
              source: "Agent reported",
              summary: "1 passed",
              durationMs: 700,
              artifacts: []
            }
          ]
        }
      ],
      events: []
    },
    R002: {
      runId: "R002",
      projectId: "billing-api",
      ticketId: "BILL-204",
      title: "Invoice webhook retry",
      environment: "http://localhost:5174",
      revision: "e4f5a6b",
      status: "Running",
      verdict: "Pending",
      seq: 2,
      planLocked: true,
      evidenceIncomplete: false,
      durationMs: 1500,
      createdAt: "2026-12-30T11:00:00Z",
      updatedAt: "2026-12-30T11:00:20Z",
      progress: {
        totalCases: 2,
        completedCases: 1,
        passedCases: 1,
        failedCases: 0,
        blockedCases: 0,
        pendingCases: 1,
        browserCases: 1,
        unitCases: 1,
        acTotal: 1,
        acPassed: 0,
        uncoveredAcIds: []
      },
      steps: [
        { key: "ticket", label: "Ticket", status: "Passed", summary: "BILL-204 · 1 AC" },
        { key: "browser", label: "Browser · casesnap-mcp", status: "Running", summary: "0/1 completed" }
      ],
      acceptanceCriteria: [{ id: "AC-1", description: "Webhook retries on 500" }],
      cases: [
        {
          caseId: "B10",
          type: "browser",
          acIds: ["AC-1"],
          title: "Webhook status badge updates",
          expected: "Shows Retrying",
          source: "casesnap-mcp",
          status: "Running",
          steps: [{ action: "open", value: "http://localhost:5174/webhooks" }],
          assertions: [{ action: "visible", locator: "testid:status" }],
          attempts: [
            {
              attemptId: "att-b10-1",
              attemptNumber: 1,
              status: "Running",
              source: "casesnap-mcp",
              summary: "Executing step 1",
              durationMs: 800,
              artifacts: []
            }
          ]
        },
        {
          caseId: "U10",
          type: "unit",
          acIds: ["AC-1"],
          title: "Exponential backoff schedule",
          expected: "Backs off 1s, 2s, 4s",
          source: "Agent reported",
          status: "Passed",
          attempts: [
            {
              attemptId: "att-u10-1",
              attemptNumber: 1,
              status: "Passed",
              source: "Agent reported",
              summary: "Passed",
              durationMs: 320,
              artifacts: []
            }
          ]
        }
      ],
      events: []
    }
  };

  return {
    runs,
    pipelines,
    emptyMode: false,
    unauthorizedMode: false,
    exportRequests: [],
    deleteRequests: [],
    cancelRequests: []
  };
}

function serveStaticFile(filePath, res) {
  if (!fs.existsSync(filePath) || !fs.statSync(filePath).isFile()) {
    res.writeHead(404);
    res.end("Not found");
    return;
  }
  const ext = path.extname(filePath).toLowerCase();
  res.writeHead(200, { "Content-Type": MIME[ext] || "application/octet-stream" });
  fs.createReadStream(filePath).pipe(res);
}

async function startFixtureServer() {
  const fixture = createFixtureState();

  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url || "/", "http://127.0.0.1");
    const pathname = url.pathname;

    const readBody = async () => {
      const chunks = [];
      for await (const chunk of req) chunks.push(chunk);
      const raw = Buffer.concat(chunks).toString("utf8");
      try {
        return raw ? JSON.parse(raw) : {};
      } catch {
        return {};
      }
    };

    const sendJson = (status, obj) => {
      res.writeHead(status, { "Content-Type": "application/json; charset=utf-8" });
      res.end(JSON.stringify(obj));
    };

    if (pathname === "/health") {
      return sendJson(200, { status: "ok", service: "casesnap-mcp", version: "1.2.0" });
    }

    if (pathname.startsWith("/api/") && fixture.unauthorizedMode) {
      return sendJson(401, { error: "Unpaired browser session. Run casesnap-mcp pair." });
    }

    if (pathname === "/api/runs" && req.method === "GET") {
      return sendJson(200, { runs: fixture.emptyMode ? [] : fixture.runs });
    }

    const pipeMatch = pathname.match(/^\/api\/runs\/([^/]+)\/pipeline$/);
    if (pipeMatch && req.method === "GET") {
      const run = fixture.pipelines[pipeMatch[1]];
      if (!run) return sendJson(404, { error: "Not found" });
      return sendJson(200, run);
    }

    const evMatch = pathname.match(/^\/api\/runs\/([^/]+)\/evidence$/);
    if (evMatch && req.method === "GET") {
      const run = fixture.pipelines[evMatch[1]];
      if (!run) return sendJson(404, { error: "Not found" });
      const defaultCaseId = (run.cases.find((c) => c.status === "Failed") || run.cases[0])?.caseId || null;
      return sendJson(200, {
        runId: run.runId,
        projectId: run.projectId,
        ticketId: run.ticketId,
        status: run.status,
        verdict: run.verdict,
        evidenceIncomplete: run.evidenceIncomplete,
        defaultCaseId,
        cases: run.cases
      });
    }

    if (evMatch && req.method === "DELETE") {
      const runId = evMatch[1];
      const confirm = url.searchParams.get("confirm") === "true";
      fixture.deleteRequests.push({ runId, confirm, header: req.headers["x-casesnap"] });
      const run = fixture.pipelines[runId];
      if (!run) return sendJson(404, { error: "Not found" });
      const liveArts = run.cases.flatMap((c) => c.attempts.flatMap((a) => a.artifacts)).filter((a) => !a.isDeleted);
      const totalBytes = liveArts.reduce((s, a) => s + (a.sizeBytes || 0), 0);
      if (confirm) {
        for (const a of liveArts) a.isDeleted = true;
        run.evidenceIncomplete = true;
        const summary = fixture.runs.find((r) => r.runId === runId);
        if (summary) summary.evidenceIncomplete = true;
      }
      return sendJson(200, {
        runId,
        deleted: confirm,
        fileCount: liveArts.length,
        totalBytes,
        evidenceIncomplete: run.evidenceIncomplete
      });
    }

    const artMatch = pathname.match(/^\/api\/runs\/([^/]+)\/evidence\/artifacts\/([^/]+)\/content$/);
    if (artMatch && req.method === "GET") {
      res.writeHead(200, { "Content-Type": "image/png" });
      res.end(TINY_PNG);
      return;
    }

    const expMatch = pathname.match(/^\/api\/runs\/([^/]+)\/export$/);
    if (expMatch && req.method === "POST") {
      const body = await readBody();
      fixture.exportRequests.push({ runId: expMatch[1], body, header: req.headers["x-casesnap"] });
      return sendJson(200, {
        exportId: "exp-1",
        runId: expMatch[1],
        format: body.format || "html",
        scope: body.scope || "run",
        downloadUrl: "/api/exports/exp-1",
        warnings: []
      });
    }

    if (pathname === "/api/exports/exp-1") {
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end("<!doctype html><html><body>Exported report</body></html>");
      return;
    }

    const cancelMatch = pathname.match(/^\/api\/runs\/([^/]+)\/cancel$/);
    if (cancelMatch && req.method === "POST") {
      const runId = cancelMatch[1];
      fixture.cancelRequests.push(runId);
      const run = fixture.pipelines[runId];
      if (run) {
        run.status = "Cancelled";
        run.verdict = "Blocked";
        run.seq += 1;
      }
      return sendJson(200, { runId, status: "Cancelled", verdict: "Blocked", message: "Run stopped." });
    }

    if (pathname === "/api/update" || pathname.startsWith("/api/update/")) {
      return sendJson(200, {
        currentVersion: "1.2.0",
        version: null,
        available: false,
        busy: false,
        scheduled: false,
        message: "You are running the latest version.",
        showPopup: false
      });
    }

    // Shared assets from preview/
    if (pathname.startsWith("/shared/")) {
      const rel = pathname.slice("/shared/".length);
      return serveStaticFile(path.join(PREVIEW_DIR, rel), res);
    }

    // SPA deep link fallback
    if (pathname === "/" || pathname.startsWith("/runs/") || pathname.startsWith("/pipeline/") || pathname.startsWith("/evidence/")) {
      return serveStaticFile(path.join(WWWROOT, "index.html"), res);
    }

    // Static files from wwwroot
    return serveStaticFile(path.join(WWWROOT, pathname.replace(/^\/+/, "")), res);
  });

  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address();
  return {
    baseUrl: `http://127.0.0.1:${port}`,
    fixture,
    close: () => new Promise((resolve) => server.close(resolve))
  };
}

async function installModuleContractStubs(page) {
  await page.route("**/live-profiles.js", async (route) => {
    await route.fulfill({
      status: 200,
      contentType: "application/javascript; charset=utf-8",
      body: `
        let currentLabel = "QA Admin";
        window.__profilesCalls = [];
        export async function loadAccount(projectId, url) {
          window.__profilesCalls.push({ fn: "loadAccount", projectId, url });
          return currentLabel;
        }
        export function openProfiles(projectId, url, onChanged) {
          window.__profilesCalls.push({ fn: "openProfiles", projectId, url });
          window.__triggerProfilesChanged = (nextLabel) => {
            if (nextLabel) currentLabel = nextLabel;
            if (typeof onChanged === "function") onChanged();
          };
          const dlg = document.createElement("dialog");
          dlg.className = "pf-dialog";
          dlg.setAttribute("data-testid", "live-profiles-dialog");
          dlg.innerHTML = '<div class="pf-head"><h2 class="pf-title">Profiles</h2><button type="button" data-close>Close</button></div>';
          dlg.querySelector("[data-close]").addEventListener("click", () => { dlg.close(); dlg.remove(); });
          document.body.appendChild(dlg);
          dlg.showModal();
        }
      `
    });
  });

  await page.route("**/live-detail.js", async (route) => {
    await route.fulfill({
      status: 200,
      contentType: "application/javascript; charset=utf-8",
      body: `
        window.__detailCalls = [];
        export function mountLiveDetail(opts) {
          window.__detailCalls.push({
            run: opts.run,
            item: opts.item,
            autoReproduce: opts.autoReproduce,
            hasClose: typeof opts.close === "function",
            hasRefresh: typeof opts.refresh === "function"
          });
          opts.root.innerHTML =
            '<div class="cs-d" data-testid="live-detail-mounted">' +
              '<div class="cs-d-head">' +
                '<span data-testid="detail-case-id">' + opts.item.id + '</span>' +
                '<span data-testid="detail-case-status">' + opts.item.status + '</span>' +
                '<button type="button" data-testid="detail-close">Close</button>' +
              '</div>' +
            '</div>';
          const btn = opts.root.querySelector('[data-testid="detail-close"]');
          const onClose = () => opts.close && opts.close();
          btn.addEventListener("click", onClose);
          return () => {
            btn.removeEventListener("click", onClose);
            opts.root.innerHTML = "";
          };
        }
      `
    });
  });
}

test.describe("CaseSnap Live Production Shell Contract", () => {
  let srv;

  test.beforeEach(async () => {
    srv = await startFixtureServer();
  });

  test.afterEach(async () => {
    await srv.close();
  });

  test("renders minimal preview-matched shell without preview-only chrome or mock data", async ({ page }) => {
    await installModuleContractStubs(page);
    const errors = [];
    page.on("pageerror", (e) => errors.push(e.message));

    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });

    // Required shell elements
    await expect(page.getByTestId("brand-logo")).toBeVisible();
    await expect(page.getByTestId("project")).toBeVisible();
    await expect(page.getByTestId("sidebar-toggle")).toBeVisible();
    await expect(page.getByTestId("settings")).toBeVisible();
    await expect(page.getByTestId("btn-theme-toggle")).toHaveCount(0);
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();

    // Forbidden preview-only controls must NOT exist
    await expect(page.locator("#sidebar-search")).toHaveCount(0);
    await expect(page.locator("#btn-new-run")).toHaveCount(0);
    await expect(page.locator("#btn-preview-menu")).toHaveCount(0);
    await expect(page.locator("#run-picker")).toHaveCount(0);
    await expect(page.locator("#btn-more-menu")).toHaveCount(0);
    await expect(page.locator("#btn-installer")).toHaveCount(0);
    await expect(page.locator("#btn-tray")).toHaveCount(0);
    await expect(page.locator(".run-group-label")).toHaveCount(0);
    await expect(page.getByText(/preview demo|R042|AUTH-123|Today|Yesterday/i)).toHaveCount(0);

    // Real server data rendered
    await expect(page.locator("#sidebar-runs")).toContainText("SHOP-101");
    await expect(page.getByTestId("group-browser")).toBeVisible();
    await expect(page.getByTestId("group-unit")).toBeVisible();

    // window.caseSnapLive must be true
    const isLive = await page.evaluate(() => window.caseSnapLive === true);
    expect(isLive).toBe(true);

    expect(errors).toEqual([]);
  });

  test("clickable URL and active account profile contract via live-profiles.js", async ({ page }) => {
    await installModuleContractStubs(page);
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });

    const envUrl = page.getByTestId("env-url");
    await expect(envUrl).toBeVisible();
    await expect(envUrl).toHaveAttribute("href", "http://localhost:5173/checkout");

    const accountBtn = page.getByTestId("profiles-open");
    await expect(accountBtn).toBeVisible();
    await expect(accountBtn).toContainText("QA Admin");

    await accountBtn.click();
    await expect(page.getByTestId("live-profiles-dialog")).toBeVisible();

    const calls = await page.evaluate(() => window.__profilesCalls);
    expect(calls.some((c) => c.fn === "loadAccount" && c.projectId === "shop-web")).toBe(true);
    expect(calls.some((c) => c.fn === "openProfiles" && c.projectId === "shop-web")).toBe(true);

    await page.evaluate(() => window.__triggerProfilesChanged("Customer Role"));
    await expect(accountBtn).toContainText("Customer Role");
  });

  test("Evidence view defaults to Issues, auto-opens first failure, and passes exact live-detail contract", async ({ page }) => {
    await installModuleContractStubs(page);
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });

    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-screen")).toBeVisible();
    await expect(page.getByTestId("issues")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("live-detail-mounted")).toBeVisible();
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");

    const call = await page.evaluate(() => window.__detailCalls[window.__detailCalls.length - 1]);
    expect(call.run).toMatchObject({
      id: "R001",
      project: "shop-web",
      ticket: "SHOP-101",
      url: "http://localhost:5173/checkout"
    });
    expect(call.item).toMatchObject({
      id: "B01",
      name: "Expired coupon rejects checkout",
      type: "Browser",
      status: "Failed"
    });
    expect(call.item.image).toContain("/api/runs/R001/evidence/artifacts/art-shot-1/content");
    expect(call.item.video).toContain("/api/runs/R001/evidence/artifacts/art-vid-1/content");
    expect(call.item.trace).toContain("/api/runs/R001/evidence/artifacts/art-trace-1/content");
    expect(call.item.raw.caseId).toBe("B01");
    expect(Array.isArray(call.item.artifacts)).toBe(true);
    expect(call.item.artifacts.length).toBe(3);
    expect(call.hasClose).toBe(true);
    expect(call.hasRefresh).toBe(true);

    // Close detail, then click Reproduce in Pipeline -> autoReproduce: true
    await page.getByTestId("detail-close").click();
    await expect(page.getByTestId("detail-panel")).toBeHidden();
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("reproduce").first().click();

    const reproCall = await page.evaluate(() => window.__detailCalls[window.__detailCalls.length - 1]);
    expect(reproCall.autoReproduce).toBe(true);
    expect(reproCall.item.id).toBe("B01");
  });

  test("preserves export report, selection, and evidence deletion with server API", async ({ page }) => {
    await installModuleContractStubs(page);
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("nav-evidence").click();

    // Open Export dialog and submit
    await page.getByTestId("btn-export-open").click();
    await expect(page.getByTestId("export-dialog")).toBeVisible();
    await page.getByTestId("btn-export-submit").click();
    await expect(page.getByTestId("export-dialog")).toBeHidden();
    expect(srv.fixture.exportRequests.length).toBe(1);
    expect(srv.fixture.exportRequests[0].header).toBe("1");

    // Delete evidence preview -> confirm
    await expect(page.getByTestId("btn-delete-evidence")).toHaveCount(0);
    await page.getByTestId("case-B01").getByRole("checkbox").check();
    await page.getByTestId("btn-delete-evidence").click();
    await expect(page.getByTestId("confirm-dialog")).toBeVisible();
    await page.getByTestId("confirm-accept").click();
    await expect(page.getByTestId("evidence-incomplete-banner")).toBeVisible();
    expect(srv.fixture.deleteRequests.map((d) => d.confirm)).toEqual([false, true]);
  });

  test("maintains group expansion across live updates and handles deep links, theme, empty, 401, and mobile", async ({ page }) => {
    await installModuleContractStubs(page);

    // Deep link straight to Evidence with case B02
    await page.goto(`${srv.baseUrl}/runs/SHOP-101/R001/evidence?case=B02`, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("evidence-screen")).toBeVisible();
    await expect(page.getByTestId("detail-case-id")).toHaveText("B02");

    // Pipeline group expansion stability
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("expand-all").click();
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "true");
    await page.getByTestId("collapse-all").click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "false");

    // Theme toggle
    const initialTheme = await page.locator("html").getAttribute("data-theme");
    await page.getByTestId("settings").click();
    await page.getByTestId(initialTheme === "dark" ? "theme-light" : "theme-dark").click();
    const toggledTheme = await page.locator("html").getAttribute("data-theme");
    expect(toggledTheme).not.toBe(initialTheme);

    // Settings modal (no gitignore/installer/tray)
    await expect(page.getByTestId("dialog-settings")).toBeVisible();
    await expect(page.getByText(/Windows Installer|System Tray|Git ignore/i)).toHaveCount(0);
    await page.keyboard.press("Escape");

    // Responsive mobile viewport
    await page.setViewportSize({ width: 390, height: 844 });
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    expect(overflow).toBe(false);

    // Empty state
    srv.fixture.emptyMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("empty-state")).toBeVisible();
    await expect(page.getByTestId("sample-prompt")).toBeVisible();

    // Unauthorized / pairing security banner
    srv.fixture.emptyMode = false;
    srv.fixture.unauthorizedMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("pairing-banner")).toBeVisible();
  });
});
