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

export async function startFixtureServer() {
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
