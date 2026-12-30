import { test, expect } from "@playwright/test";
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = path.resolve(__dirname, "..", "..");
const WWWROOT = path.join(REPO_ROOT, "backend", "CaseSnap.Server", "wwwroot");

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
      evidenceIncomplete: false,
      coveragePreference: "isolated",
      updatedAt: "2026-12-30T10:01:12Z"
    },
    {
      runId: "R002",
      projectId: "billing-api",
      ticketId: "BILL-204",
      title: "Invoice webhook retry",
      environment: "http://localhost:5174",
      revision: "e4f5a6b",
      status: "Completed",
      verdict: "Passed",
      evidenceIncomplete: false,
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
      evidenceIncomplete: false,
      coveragePreference: "isolated",
      steps: [
        { key: "ticket", label: "Ticket", status: "Passed", summary: "SHOP-101 · 2 AC" },
        { key: "plan", label: "Test plan", status: "Passed", summary: "3 case(s) locked" },
        { key: "unit", label: "Unit · Agent", status: "Passed", summary: "1/1 completed" },
        { key: "browser", label: "Browser · casesnap-mcp", status: "Failed", summary: "2/2 completed" },
        { key: "report", label: "Report", status: "Failed", summary: "1/2 AC passed · Failed" }
      ],
      progress: { acTotal: 2, acPassed: 1, totalCases: 3, completedCases: 3 },
      coverage: {
        runId: "R001",
        lines: { covered: 3, total: 4 },
        branches: { covered: 1, total: 2 },
        functions: { covered: 1, total: 1 },
        measurementScope: "changed_lines",
        revision: "a1b2c3d",
        baseRevision: "9988776",
        files: [
          {
            path: "src/checkout/discount.ts",
            lines: { covered: 3, total: 4 },
            uncoveredLines: [34],
            diff: [
              { oldLine: 30, newLine: 30, kind: "context", text: "export function discount(total: number) {", covered: null, testIds: [] },
              { oldLine: null, newLine: 31, kind: "added", text: "  if (total <= 0) return 0;", covered: true, testIds: ["U01", "B01"] },
              { oldLine: null, newLine: 34, kind: "added", text: "  return total * 0.9;", covered: false, testIds: [] }
            ]
          }
        ]
      },
      cases: [
        {
          caseId: "B01",
          type: "browser",
          title: "Expired coupon rejects checkout",
          expected: "Error banner is visible",
          source: "casesnap-mcp",
          status: "Failed",
          steps: [{ action: "open", value: "http://localhost:5173/checkout" }],
          assertions: [{ action: "visible", locator: "testid:coupon-error" }],
          attempts: [
            {
              attemptId: "att-b01-1",
              attemptNumber: 1,
              status: "Failed",
              summary: "Expected coupon error banner to be visible",
              expected: "Error banner is visible",
              actual: "Banner not rendered after submit",
              durationMs: 2100,
              artifacts: [
                { artifactId: "art-shot-1", kind: "screenshot", fileName: "b01-fail.png", contentType: "image/png", sizeBytes: 1200, isDeleted: false },
                { artifactId: "art-vid-1", kind: "video", fileName: "b01-replay.webm", contentType: "video/webm", sizeBytes: 8400, isDeleted: false },
                { artifactId: "art-trace-1", kind: "trace", fileName: "b01-trace.zip", contentType: "application/zip", sizeBytes: 4200, isDeleted: false }
              ]
            }
          ]
        },
        {
          caseId: "B02",
          type: "browser",
          title: "Valid coupon applies discount",
          expected: "Subtotal reduced by 10%",
          source: "casesnap-mcp",
          status: "Passed",
          steps: [{ action: "open", value: "/checkout" }],
          attempts: [{ attemptId: "att-b02-1", attemptNumber: 1, status: "Passed", durationMs: 1400, artifacts: [] }]
        },
        {
          caseId: "U01",
          type: "unit",
          title: "calculateDiscount clamps percentage",
          expected: "Returns 90 for 10% off 100",
          source: "Agent reported",
          status: "Passed",
          attempts: [{ attemptId: "att-u01-1", attemptNumber: 1, status: "Passed", durationMs: 700, artifacts: [] }]
        }
      ]
    },
    R002: {
      runId: "R002",
      projectId: "billing-api",
      ticketId: "BILL-204",
      title: "Invoice webhook retry",
      environment: "http://localhost:5174",
      status: "Completed",
      verdict: "Passed",
      cases: [
        { caseId: "U10", type: "unit", title: "Exponential backoff", status: "Passed", attempts: [] }
      ]
    }
  };

  return {
    runs,
    pipelines,
    emptyMode: false,
    unauthorizedMode: false,
    exportRequests: [],
    deleteRequests: [],
    replayActions: [],
    replayState: { status: "Idle", step: 0, totalSteps: 2, stepLabel: "", elapsedMs: 0, history: [] },
    activeProfileId: "p1",
    profiles: [
      { id: "p1", url: "http://localhost:5173/checkout", name: "QA Admin", role: "Admin", username: "qa@local.test", note: "Check banner", hasPassword: true }
    ]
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
      try { return JSON.parse(Buffer.concat(chunks).toString("utf8") || "{}"); } catch { return {}; }
    };
    const sendJson = (status, obj) => {
      res.writeHead(status, { "Content-Type": "application/json; charset=utf-8" });
      res.end(JSON.stringify(obj));
    };

    if (pathname.startsWith("/api/") && fixture.unauthorizedMode) {
      return sendJson(401, { error: "Unpaired browser session. Run CaseSnap.Server pair." });
    }
    if (pathname === "/api/runs" && req.method === "GET") {
      return sendJson(200, { runs: fixture.emptyMode ? [] : fixture.runs });
    }
    const pipeMatch = pathname.match(/^\/api\/runs\/([^/]+)\/pipeline$/);
    if (pipeMatch && req.method === "GET") {
      return sendJson(200, fixture.pipelines[pipeMatch[1]]);
    }
    if (pathname === "/api/profiles" && req.method === "GET") {
      return sendJson(200, { activeId: fixture.activeProfileId, profiles: fixture.profiles });
    }
    if (pathname === "/api/profiles" && req.method === "POST") {
      const body = await readBody();
      const created = { id: `p${fixture.profiles.length + 1}`, url: body.url, name: body.name, role: body.role || "", username: body.username, note: body.note || "", hasPassword: Boolean(body.password) };
      if (body.id) {
        const idx = fixture.profiles.findIndex((p) => p.id === body.id);
        fixture.profiles[idx] = { ...fixture.profiles[idx], ...body, hasPassword: Boolean(body.password || fixture.profiles[idx].hasPassword) };
        fixture.activeProfileId = body.id;
      } else {
        fixture.profiles.push(created);
        fixture.activeProfileId = created.id;
      }
      return sendJson(200, { activeId: fixture.activeProfileId, profiles: fixture.profiles });
    }
    if (pathname === "/api/profiles/select" && req.method === "POST") {
      const body = await readBody();
      fixture.activeProfileId = body.id;
      return sendJson(200, { activeId: fixture.activeProfileId, profiles: fixture.profiles });
    }
    if (pathname === "/api/profiles/delete" && req.method === "POST") {
      const body = await readBody();
      fixture.profiles = fixture.profiles.filter((p) => p.id !== body.id);
      fixture.activeProfileId = fixture.profiles[0]?.id || "";
      return sendJson(200, { activeId: fixture.activeProfileId, profiles: fixture.profiles });
    }
    if (pathname.match(/^\/api\/runs\/[^/]+\/cases\/[^/]+\/reproduce$/)) {
      if (req.method === "GET") return sendJson(200, fixture.replayState);
      const body = await readBody();
      fixture.replayActions.push(body.action);
      if (body.action === "start") fixture.replayState = { status: "Running", step: 1, totalSteps: 2, stepLabel: "Open /checkout", elapsedMs: 300, history: [] };
      if (body.action === "pause") fixture.replayState = { ...fixture.replayState, status: "Paused" };
      if (body.action === "resume") fixture.replayState = { ...fixture.replayState, status: "Running" };
      if (body.action === "stop") fixture.replayState = { status: "Cancelled", step: 1, totalSteps: 2, stepLabel: "Stopped", elapsedMs: 600, history: [{ id: "h1", status: "Cancelled", summary: "Stopped", durationMs: 600 }] };
      return sendJson(200, fixture.replayState);
    }
    if (pathname.match(/^\/api\/runs\/[^/]+\/evidence\/artifacts\/[^/]+\/content$/)) {
      res.writeHead(200, { "Content-Type": "image/png" });
      res.end(TINY_PNG);
      return;
    }
    const evMatch = pathname.match(/^\/api\/runs\/([^/]+)\/evidence$/);
    if (evMatch && req.method === "DELETE") {
      const confirm = url.searchParams.get("confirm") === "true";
      fixture.deleteRequests.push({ runId: evMatch[1], confirm, header: req.headers["x-casesnap"] });
      const run = fixture.pipelines[evMatch[1]];
      if (confirm) run.evidenceIncomplete = true;
      return sendJson(200, { runId: evMatch[1], deleted: confirm, fileCount: 3, totalBytes: 13800, evidenceIncomplete: run.evidenceIncomplete });
    }
    const expMatch = pathname.match(/^\/api\/runs\/([^/]+)\/export$/);
    if (expMatch && req.method === "POST") {
      const body = await readBody();
      fixture.exportRequests.push({ runId: expMatch[1], body, header: req.headers["x-casesnap"] });
      return sendJson(200, { exportId: "exp-1", downloadUrl: "/api/exports/exp-1", warnings: [] });
    }
    if (pathname === "/api/exports/exp-1") {
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end("<!doctype html><html><body>Exported</body></html>");
      return;
    }

    if (pathname === "/" || pathname.startsWith("/runs/")) {
      return serveStaticFile(path.join(WWWROOT, "index.html"), res);
    }
    return serveStaticFile(path.join(WWWROOT, pathname.replace(/^\/+/, "")), res);
  });

  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address();
  return {
    baseUrl: `http://127.0.0.1:${port}`,
    fixture,
    close: () => new Promise((resolve) => {
      server.close(resolve);
      server.closeAllConnections();
    })
  };
}

test.describe("CaseSnap React Production Shell Contract", () => {
  let srv;
  test.beforeEach(async () => { srv = await startFixtureServer(); });
  test.afterEach(async () => { await srv.close(); });

  test("renders minimal shell without preview chrome and loads real runs", async ({ page }) => {
    const errors = [];
    page.on("pageerror", (e) => errors.push(e.message));
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });

    await expect(page.getByTestId("brand-logo")).toBeVisible();
    await expect(page.getByTestId("project")).toBeVisible();
    await expect(page.getByTestId("sidebar-toggle")).toBeVisible();
    await expect(page.getByTestId("settings")).toBeVisible();
    await expect(page.getByTestId("nav-pipeline")).toBeVisible();
    await expect(page.getByTestId("nav-evidence")).toBeVisible();
    await expect(page.locator("#sidebar-search, #btn-new-run, #btn-preview-menu, #run-picker")).toHaveCount(0);
    await expect(page.locator("#sidebar-runs")).toContainText("SHOP-101");
    await expect(page.getByTestId("group-browser")).toBeVisible();
    await expect(page.getByTestId("group-unit")).toBeVisible();
    expect(await page.evaluate(() => window.caseSnapLive === true)).toBe(true);
    expect(errors).toEqual([]);
  });

  test("desktop fits a short run, responds to height and respects manual folding", async ({ page }) => {
    const cases = srv.fixture.pipelines.R001.cases;
    for (let i = 2; i <= 5; i++) cases.push({ ...cases[2], caseId: "U0" + i });
    await page.setViewportSize({ width: 1360, height: 780 });
    await page.goto(srv.baseUrl);
    const unit = page.getByTestId("group-unit");
    await expect(unit).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByTestId("case-U05")).toBeInViewport();
    await expect(page.getByTestId("env-url")).toHaveCSS("font-size", "14px");
    await page.setViewportSize({ width: 1360, height: 600 });
    await expect(unit).toHaveAttribute("aria-expanded", "false");
    await page.setViewportSize({ width: 1550, height: 920 });
    await expect(unit).toHaveAttribute("aria-expanded", "true");
    expect(await page.getByTestId("profiles-open").evaluate((el) => parseFloat(getComputedStyle(el).fontSize))).toBeGreaterThanOrEqual(15);
    await unit.getByRole("button", { name: /Unit Tests/ }).click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("case-U05")).toBeVisible();
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await page.getByTestId("issues").click();
    await page.getByTestId("nav-pipeline").click();
    await expect(unit).toHaveAttribute("aria-expanded", "false");
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("issues")).toHaveAttribute("aria-pressed", "true");
  });

  test("pipeline prioritizes failures and restores folded groups after filtering", async ({ page }) => {
    const cases = srv.fixture.pipelines.R001.cases;
    for (let i = 2; i <= 15; i++) cases.push({ ...cases[2], caseId: "U" + i });
    srv.fixture.pipelines.R001.cases.reverse();
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("run-progress")).toBeVisible();
    await expect(page.getByTestId("stage-rail")).toContainText("Ticket");
    await page.getByTestId("stage-rail").getByText("Ticket", { exact: true }).click();
    await expect(page.getByText("SHOP-101 · 2 AC", { exact: false })).toBeVisible();
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "false");
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "true");
    await expect(page.locator('[data-testid="case-B01"],[data-testid="case-B02"]').first()).toHaveAttribute("data-testid", "case-B01");
    await expect(page.getByRole("checkbox")).toHaveCount(0);
    await page.getByTestId("filter-failed").click();
    await expect(page.getByTestId("case-B02")).not.toBeVisible();
    await page.getByTestId("filter-all").click();
    await page.getByRole("searchbox").fill("clamps");
    await expect(page.getByTestId("case-U01")).toBeVisible();
    await page.getByRole("searchbox").clear();
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "false");
    await page.getByTestId("group-browser").getByRole("button", { name: /Playwright Tests/ }).click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("issues")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("case-B01").getByRole("checkbox")).toBeVisible();
    await page.getByTestId("nav-pipeline").click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "false");
  });

  test("a partial selection exports selected cases without offering run-wide deletion", async ({ page }) => {
    srv.fixture.pipelines.R001.cases[1].attempts[0].artifacts.push({ artifactId: "art-shot-2", kind: "screenshot" });
    await page.goto(srv.baseUrl);
    await page.getByTestId("nav-evidence").click();
    await page.getByTestId("case-B01").getByRole("checkbox").check();
    await expect(page.getByTestId("btn-delete-evidence")).toHaveCount(0);
    await page.getByTestId("btn-export-open").click();
    await expect(page.getByTestId("export-dialog").getByLabel("Scope")).toHaveValue("case");
  });

  test("desktop settings separate appearance from project preferences", async ({ page }) => {
    srv.fixture.pipelines.R001.targetUrl = "http://localhost:5173/auth";
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("env-url")).toHaveAttribute("href", "http://localhost:5173/auth");
    await page.getByTestId("settings").click();
    const dialog = page.getByTestId("dialog-settings");
    await expect(dialog.getByTestId("theme-system")).toBeVisible();
    await expect(dialog.getByTestId("coverage-preference")).not.toBeVisible();
    await dialog.getByText("Project", { exact: true }).click();
    await expect(dialog.getByTestId("coverage-preference")).toHaveValue("isolated");
    await expect(dialog).not.toContainText(/git ignore|profiles|preview/i);
    await page.keyboard.press("Escape");
    await expect(dialog).not.toBeVisible();
  });

  test("a deep link shows the selected ticket's actual verdict even when there is a newer run", async ({ page }) => {
    srv.fixture.runs.unshift({ ...srv.fixture.runs[0], runId: "R003", verdict: "Passed", updatedAt: "2026-12-30T15:00:00Z" });
    await page.goto(srv.baseUrl + "/runs/SHOP-101/R001");
    await expect(page.getByTestId("case-B01")).toBeVisible();
    const ticket = page.getByRole("navigation", { name: "Tickets" }).getByRole("button");
    await expect(ticket).toHaveCount(1);
    await expect(ticket).toHaveAttribute("aria-current", "page");
    await expect(ticket).toContainText("Failed");
  });

  test("new tickets arrive in an empty workspace and Evidence selects the first relevant case", async ({ page }) => {
    srv.fixture.emptyMode = true;
    await page.addInitScript(() => { window.caseSnapDesktop = { isDesktop: true }; });
    srv.fixture.pipelines.R001.cases[0].status = "Passed";
    srv.fixture.pipelines.R001.cases.reverse();
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("empty-state")).toBeVisible();
    await expect(page.getByTestId("brand-logo")).toHaveAttribute("src", "/app-icon.png");
    await expect(page.getByTestId("empty-state").locator("img")).toHaveAttribute("src", "/casesnap.png");
    await expect(page.getByTestId("empty-state")).toContainText("Connect AI client");
    srv.fixture.emptyMode = false;
    await expect(page.getByTestId("env-url")).toHaveAttribute("href", "http://localhost:5173/checkout", { timeout: 8000 });
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await page.getByTestId("detail-close").click();
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("detail-case-id")).toHaveCount(0);
    await page.getByTestId("project").selectOption("billing-api");
    await expect(page.getByTestId("evidence-all")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("case-U10")).toBeVisible();
  });

  test("account profile CRUD beside target URL clears password field", async ({ page }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("env-url")).toHaveAttribute("href", "http://localhost:5173/checkout");
    const accountBtn = page.getByTestId("profiles-open");
    await expect(accountBtn).toContainText("QA Admin");

    await accountBtn.click();
    await expect(page.getByTestId("live-profiles-dialog")).toBeVisible();
    await page.getByTestId("profile-new").click();
    await page.getByTestId("profile-name").fill("Customer Role");
    await page.getByTestId("profile-username").fill("cust@local.test");
    await page.getByTestId("profile-password").fill("s3cr3t");
    await page.getByTestId("profile-save").click();
    await expect(page.getByTestId("profile-password")).toHaveValue("");
    await expect(accountBtn).toContainText("Customer Role");
  });

  test("switching projects waits for the registered account URL and discards late results", async ({ page }) => {
    await page.goto(srv.baseUrl);
    await expect(page.getByTestId("profiles-open")).toContainText("QA Admin");
    const billing = srv.fixture.pipelines.R002;
    billing.targetUrl = "http://localhost:5174/billing";
    let release;
    const gate = new Promise((resolve) => { release = resolve; });
    const delayed = page.waitForRequest("**/api/runs/R002/pipeline");
    await page.route("**/api/runs/R002/pipeline", async (route) => {
      await gate;
      await route.fulfill({ json: billing });
    });
    try {
      await page.getByTestId("project").selectOption("billing-api");
      await delayed;
      expect(await page.getByTestId("profiles-open").count()).toBe(0);
      await page.getByTestId("project").selectOption("shop-web");
      await expect(page.getByTestId("profiles-open")).toContainText("QA Admin");
    } finally {
      release();
    }
    await page.waitForLoadState("networkidle");
    await expect(page.getByTestId("env-url")).toHaveAttribute("href", "http://localhost:5173/checkout");
  });

  test("Evidence view auto-opens B01 with media derived from artifactId and live replay controls", async ({ page }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("nav-evidence").click();
    await expect(page.getByTestId("evidence-screen")).toBeVisible();
    await expect(page.getByTestId("evidence-all")).toHaveAttribute("aria-pressed", "true");
    await expect(page.getByTestId("detail-case-id")).toHaveText("B01");
    await expect(page.getByTestId("detail-shot-open")).toBeVisible();

    await page.getByTestId("detail-close").click();
    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("reproduce").first().click();
    await expect(page.getByTestId("repro-live")).toBeVisible();
    await page.getByTestId("repro-pause").click();
    await expect(page.getByTestId("repro-resume")).toBeVisible();
    await page.getByTestId("repro-resume").click();
    await expect(page.getByTestId("repro-pause")).toBeVisible();
    await page.getByTestId("repro-stop").click();
    await expect(page.getByTestId("repro-live")).toHaveCount(0);
    expect(srv.fixture.replayActions).toEqual(["start", "pause", "resume", "stop"]);
  });

  test("coverage diff tooltip dismisses on first Escape and panel closes on second", async ({ page }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("coverage").click();
    await expect(page.getByTestId("coverage-panel")).toBeVisible();
    await page.locator('[data-testid="cov-line"][data-covered="true"]').first().hover();
    await expect(page.getByTestId("cov-tooltip")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByTestId("cov-tooltip")).toHaveCount(0);
    await expect(page.getByTestId("coverage-panel")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByTestId("coverage-panel")).toHaveCount(0);
  });

  test("export report, selection-aware evidence deletion, deep link, theme, mobile, empty, and 401", async ({ page }) => {
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await page.getByTestId("nav-evidence").click();
    await page.getByTestId("btn-export-open").click();
    await expect(page.getByTestId("export-dialog")).toBeVisible();
    await page.getByTestId("btn-export-submit").click();
    await expect(page.getByTestId("export-dialog")).toHaveCount(0);
    expect(srv.fixture.exportRequests.length).toBe(1);
    expect(srv.fixture.exportRequests[0].header).toBe("1");

    await expect(page.getByTestId("btn-delete-evidence")).toHaveCount(0);
    await page.getByTestId("case-B01").getByRole("checkbox").check();
    await page.getByTestId("btn-delete-evidence").click();
    await expect(page.getByTestId("confirm-dialog")).toBeVisible();
    await page.getByTestId("confirm-accept").click();
    await expect(page.getByTestId("evidence-incomplete-banner")).toBeVisible();
    expect(srv.fixture.deleteRequests.map((d) => d.confirm)).toEqual([false, true]);

    await page.goto(`${srv.baseUrl}/runs/SHOP-101/R001/evidence?case=B02`, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("detail-case-id")).toHaveText("B02");

    await page.getByTestId("nav-pipeline").click();
    await page.getByTestId("expand-all").click();
    await expect(page.getByTestId("group-unit")).toHaveAttribute("aria-expanded", "true");
    await page.getByTestId("collapse-all").click();
    await expect(page.getByTestId("group-browser")).toHaveAttribute("aria-expanded", "false");

    const before = await page.locator("html").getAttribute("data-theme");
    await page.getByTestId("settings").click();
    await page.getByTestId(before === "dark" ? "theme-light" : "theme-dark").click();
    expect(await page.locator("html").getAttribute("data-theme")).not.toBe(before);
    await page.keyboard.press("Escape");

    await page.setViewportSize({ width: 390, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    srv.fixture.emptyMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("empty-state")).toBeVisible();

    srv.fixture.emptyMode = false;
    srv.fixture.unauthorizedMode = true;
    await page.goto(srv.baseUrl, { waitUntil: "domcontentloaded" });
    await expect(page.getByTestId("pairing-banner")).toBeVisible();
  });
});
