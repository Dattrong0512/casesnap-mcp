import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const WWWROOT = path.resolve(__dirname, "../../../src/CaseSnap.Server/wwwroot");

// Minimal valid 1x1 PNG (indigo pixel) for real image rendering tests
const TINY_PNG = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
  "base64"
);

const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".mjs": "application/javascript; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".json": "application/json; charset=utf-8",
  ".ico": "image/x-icon"
};

export function createDefaultFixtureState() {
  const now = new Date("2026-12-30T01:30:00.000Z").toISOString();
  const earlier = new Date("2026-12-30T01:15:00.000Z").toISOString();

  return {
    runs: {
      R042: {
        runId: "R042",
        projectId: "auth-demo",
        ticketId: "AUTH-123",
        title: "Lock account after 5 failed logins",
        environment: "http://localhost:5173",
        revision: "9f3c2a1",
        status: "Completed",
        verdict: "Failed",
        seq: 12,
        planLocked: true,
        evidenceIncomplete: false,
        durationMs: 14820,
        createdAt: earlier,
        updatedAt: now,
        completedAt: now,
        acceptanceCriteria: [
          { id: "AC-01", description: "After 4 wrong passwords user can still sign in; 5th locks account." },
          { id: "AC-02", description: "While locked, submitting valid password is still rejected." },
          { id: "AC-03", description: "Admin unlock succeeds and user can sign in again." }
        ],
        steps: [
          { key: "ticket", label: "Ticket", status: "Passed", summary: "AUTH-123 · 3 ACs · http://localhost:5173" },
          { key: "dom_sync", label: "DOM sync", status: "Passed", summary: "3 pages synced (+4 added, 1 updated, 12 reused)" },
          { key: "context", label: "Context", status: "Passed", summary: "Mapped AC-01..AC-03 to login & admin-users" },
          { key: "plan", label: "Test plan", status: "Passed", summary: "4 browser, 3 unit · 0 uncovered AC" },
          { key: "unit", label: "Unit · Agent", status: "Passed", summary: "3/3 unit cases reported Passed by agent" },
          { key: "browser", label: "Browser · casesnap-mcp", status: "Failed", summary: "3 passed, 1 failed (E03)" },
          { key: "report", label: "Report", status: "Failed", summary: "7/7 completed · 6 pass, 1 fail · 2/3 AC passed" }
        ],
        cases: [
          {
            caseId: "U01",
            type: "unit",
            acIds: ["AC-01"],
            title: "Counter transitions from 4th failure to locked on 5th",
            expected: "FailedAttempts == 5 sets LockedUntil",
            expectedSource: "Ticket AC",
            externalTestId: "AuthTests.LocksOnFifthFailure",
            source: "Agent reported",
            status: "Passed",
            required: true,
            attempts: [
              {
                attemptId: "att-u01-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Agent reported",
                evidenceState: "Complete",
                summary: "xUnit passed in 14ms",
                expected: "FailedAttempts == 5 sets LockedUntil",
                actual: "LockedUntil set to UtcNow + 15m",
                failedStep: null,
                reproduction: "dotnet test --filter AuthTests.LocksOnFifthFailure",
                diagnostics: ["[xUnit] 1 passed, 0 failed"],
                durationMs: 14,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: [
                  {
                    artifactId: "art-u01-log",
                    kind: "log",
                    fileName: "xunit-u01.log",
                    contentType: "text/plain",
                    sizeBytes: 512,
                    sha256: "abc123",
                    isSensitive: false,
                    redacted: true,
                    isDeleted: false,
                    createdAt: earlier,
                    deletedAt: null,
                    preview: "[INFO] AuthTests.LocksOnFifthFailure PASSED (14ms)\n[DEBUG] token=[REDACTED]",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-u01-log/content"
                  }
                ]
              }
            ]
          },
          {
            caseId: "U02",
            type: "unit",
            acIds: ["AC-02"],
            title: "Authenticate rejects locked account",
            expected: "Returns AuthResult.Locked",
            expectedSource: "Ticket AC",
            externalTestId: "AuthTests.RejectsLocked",
            source: "Agent reported",
            status: "Passed",
            required: true,
            attempts: [
              {
                attemptId: "att-u02-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Agent reported",
                evidenceState: "Complete",
                summary: "xUnit passed in 11ms",
                expected: "Returns AuthResult.Locked",
                actual: "Returned AuthResult.Locked",
                failedStep: null,
                reproduction: "dotnet test --filter AuthTests.RejectsLocked",
                diagnostics: [],
                durationMs: 11,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: []
              }
            ]
          },
          {
            caseId: "U03",
            type: "unit",
            acIds: ["AC-03"],
            title: "Admin role allowed to unlock user",
            expected: "UnlockUser succeeds for Admin role",
            expectedSource: "Ticket AC",
            externalTestId: "AuthTests.AdminCanUnlock",
            source: "Agent reported",
            status: "Passed",
            required: true,
            attempts: [
              {
                attemptId: "att-u03-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Agent reported",
                evidenceState: "Complete",
                summary: "xUnit passed in 9ms",
                expected: "UnlockUser succeeds for Admin role",
                actual: "Unlocked user successfully",
                failedStep: null,
                reproduction: "dotnet test --filter AuthTests.AdminCanUnlock",
                diagnostics: [],
                durationMs: 9,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: []
              }
            ]
          },
          {
            caseId: "E01",
            type: "browser",
            acIds: ["AC-01"],
            title: "4 wrong passwords then valid password signs in",
            expected: "Redirects to /dashboard on valid credentials",
            expectedSource: "Ticket AC",
            pageId: "login",
            role: "guest",
            source: "Playwright",
            status: "Passed",
            required: true,
            steps: [
              { action: "open", pageId: "login", role: "guest" },
              { action: "fill", locator: "testid:email", value: "demo@example.com" },
              { action: "fill", locator: "testid:password", secretRef: "user_valid_pw" },
              { action: "click", locator: "role:button:Sign in" }
            ],
            assertions: [
              { action: "url", value: "/dashboard" }
            ],
            attempts: [
              {
                attemptId: "att-e01-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Navigated to /dashboard after 4 failures + valid sign-in",
                expected: "URL contains /dashboard",
                actual: "http://localhost:5173/dashboard",
                failedStep: null,
                reproduction: "open login -> 4 invalid -> valid sign-in",
                diagnostics: [],
                durationMs: 2210,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: [
                  {
                    artifactId: "art-e01-png",
                    kind: "screenshot",
                    fileName: "e01-pass.png",
                    contentType: "image/png",
                    sizeBytes: 18400,
                    sha256: "png1",
                    isSensitive: false,
                    redacted: false,
                    isDeleted: false,
                    createdAt: earlier,
                    deletedAt: null,
                    preview: "Final assertion screenshot on /dashboard",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-e01-png/content"
                  }
                ]
              }
            ]
          },
          {
            caseId: "E02",
            type: "browser",
            acIds: ["AC-01"],
            title: "5th wrong password displays locked banner",
            expected: "Account locked banner visible",
            expectedSource: "Ticket AC",
            pageId: "login",
            role: "guest",
            source: "Playwright",
            status: "Passed",
            required: true,
            steps: [
              { action: "open", pageId: "login", role: "guest" }
            ],
            assertions: [
              { action: "visible", locator: "text:Account locked" }
            ],
            attempts: [
              {
                attemptId: "att-e02-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Lockout message displayed on 5th failed login",
                expected: "Account locked banner visible",
                actual: "Banner visible",
                failedStep: null,
                reproduction: "5 failed passwords on /login",
                diagnostics: [],
                durationMs: 1940,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: []
              }
            ]
          },
          {
            caseId: "E03",
            type: "browser",
            acIds: ["AC-02"],
            title: "Locked user stays on login page",
            expected: "User remains on /login with lockout alert",
            expectedSource: "Ticket AC",
            pageId: "login",
            role: "guest",
            source: "Playwright",
            status: "Failed",
            required: true,
            steps: [
              { action: "open", pageId: "login", role: "guest" },
              { action: "fill", locator: "testid:email", value: "locked@example.com" },
              { action: "fill", locator: "testid:password", secretRef: "locked_user_pw" },
              { action: "click", locator: "role:button:Sign in" }
            ],
            assertions: [
              { action: "url", value: "/login" },
              { action: "visible", locator: "testid:lockout-alert" }
            ],
            attempts: [
              {
                attemptId: "att-e03-1",
                attemptNumber: 1,
                status: "Failed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Assertion failed: navigated to /dashboard despite locked account",
                expected: "URL remains /login and lockout alert visible",
                actual: "Navigated to http://localhost:5173/dashboard (HTTP 200)",
                failedStep: "assert url /login",
                reproduction: "Open /login as guest, submit locked@example.com with valid password",
                diagnostics: [
                  "console.warn: Lockout guard bypassed on /api/auth/login",
                  "network: POST /api/auth/login -> 200 OK"
                ],
                durationMs: 3120,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: [
                  {
                    artifactId: "art-e03-png",
                    kind: "screenshot",
                    fileName: "e03-fail-attempt1.png",
                    contentType: "image/png",
                    sizeBytes: 42100,
                    sha256: "png3",
                    isSensitive: false,
                    redacted: false,
                    isDeleted: false,
                    createdAt: earlier,
                    deletedAt: null,
                    preview: "Failure screenshot on /dashboard",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-e03-png/content"
                  },
                  {
                    artifactId: "art-e03-trace",
                    kind: "trace",
                    fileName: "e03-trace.zip",
                    contentType: "application/zip",
                    sizeBytes: 84200,
                    sha256: "trace3",
                    isSensitive: true,
                    redacted: false,
                    isDeleted: false,
                    createdAt: earlier,
                    deletedAt: null,
                    preview: "Playwright trace archive (sensitive)",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-e03-trace/content"
                  },
                  {
                    artifactId: "art-e03-video",
                    kind: "video",
                    fileName: "e03-fail.webm",
                    contentType: "video/webm",
                    sizeBytes: 120400,
                    sha256: "vid3",
                    isSensitive: true,
                    redacted: false,
                    isDeleted: false,
                    createdAt: earlier,
                    deletedAt: null,
                    preview: "Failure recording",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-e03-video/content"
                  }
                ]
              },
              {
                attemptId: "att-e03-2",
                attemptNumber: 2,
                status: "Failed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Retry #2 reproduced redirect to /dashboard",
                expected: "URL remains /login and lockout alert visible",
                actual: "Still redirected to /dashboard on clean fixture",
                failedStep: "assert url /login",
                reproduction: "Clean fixture retry of E03",
                diagnostics: ["retry #2 confirmed regression"],
                durationMs: 2890,
                createdAt: now,
                completedAt: now,
                artifacts: [
                  {
                    artifactId: "art-e03-log-2",
                    kind: "log",
                    fileName: "e03-attempt2.log",
                    contentType: "text/plain",
                    sizeBytes: 320,
                    sha256: "log32",
                    isSensitive: false,
                    redacted: false,
                    isDeleted: false,
                    createdAt: now,
                    deletedAt: null,
                    preview: "[retry-2] Expected /login, got /dashboard",
                    contentUrl: "/api/runs/R042/evidence/artifacts/art-e03-log-2/content"
                  }
                ]
              }
            ]
          },
          {
            caseId: "E04",
            type: "browser",
            acIds: ["AC-03"],
            title: "Admin unlocks account and guest signs in",
            expected: "Guest signs in after admin unlock",
            expectedSource: "Ticket AC",
            pageId: "admin-users",
            role: "admin",
            source: "Playwright",
            status: "Passed",
            required: true,
            steps: [
              { action: "open", pageId: "admin-users", role: "admin" },
              { action: "click", locator: "role:button:Unlock" }
            ],
            assertions: [
              { action: "visible", locator: "text:Unlocked" }
            ],
            attempts: [
              {
                attemptId: "att-e04-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Admin unlocked and guest logged in",
                expected: "Guest signs in after admin unlock",
                actual: "Unlocked and signed in",
                failedStep: null,
                reproduction: "Admin unlock then guest login",
                diagnostics: [],
                durationMs: 2680,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: []
              }
            ]
          }
        ],
        events: [
          { seq: 1, type: "run.created", message: "Run R042 created", timestamp: earlier },
          { seq: 12, type: "run.completed", message: "Run completed with Failed verdict", timestamp: now }
        ]
      },
      R041: {
        runId: "R041",
        projectId: "auth-demo",
        ticketId: "AUTH-123",
        title: "Lock account after 5 failed logins (older run)",
        environment: "http://localhost:5173",
        revision: "8a11c02",
        status: "Completed",
        verdict: "Passed",
        seq: 5,
        planLocked: true,
        evidenceIncomplete: false,
        durationMs: 9100,
        createdAt: new Date("2026-12-29T18:00:00.000Z").toISOString(),
        updatedAt: new Date("2026-12-29T18:02:00.000Z").toISOString(),
        completedAt: new Date("2026-12-29T18:02:00.000Z").toISOString(),
        acceptanceCriteria: [{ id: "AC-01", description: "Lock account on 5th failure." }],
        steps: [
          { key: "ticket", label: "Ticket", status: "Passed", summary: "AUTH-123" },
          { key: "report", label: "Report", status: "Passed", summary: "1/1 passed" }
        ],
        cases: [
          {
            caseId: "E01",
            type: "browser",
            acIds: ["AC-01"],
            title: "Login lockout check",
            expected: "Locks on 5th attempt",
            expectedSource: "Ticket AC",
            source: "Playwright",
            status: "Passed",
            required: true,
            attempts: [
              {
                attemptId: "att-r041-e01-1",
                attemptNumber: 1,
                status: "Passed",
                source: "Playwright",
                evidenceState: "Complete",
                summary: "Passed",
                expected: "Locks on 5th attempt",
                actual: "Locked",
                failedStep: null,
                reproduction: null,
                diagnostics: [],
                durationMs: 1200,
                createdAt: earlier,
                completedAt: earlier,
                artifacts: []
              }
            ]
          }
        ],
        events: [{ seq: 5, type: "run.completed", message: "Completed", timestamp: earlier }]
      }
    },
    update: {
      currentVersion: "1.0.0",
      version: "1.1.0",
      available: true,
      busy: false,
      scheduled: false,
      message: "New version v1.1.0 is available.",
      notes: "Faster DOM diffing and improved screenshot capture stability.",
      url: "https://github.com/casesnap/casesnap-mcp/releases/tag/v1.1.0",
      showPopup: false
    },
    exports: {}
  };
}

export function createRunningFixtureRun() {
  const now = new Date("2026-12-30T01:35:00.000Z").toISOString();
  return {
    runId: "R043",
    projectId: "auth-demo",
    ticketId: "PAY-204",
    title: "Verify checkout idempotency guard",
    environment: "http://localhost:5174",
    revision: "c421ab9",
    status: "Running",
    verdict: "Pending",
    seq: 4,
    planLocked: true,
    evidenceIncomplete: false,
    durationMs: 1400,
    createdAt: now,
    updatedAt: now,
    completedAt: null,
    acceptanceCriteria: [
      { id: "AC-01", description: "Double click submit charges once" },
      { id: "AC-02", description: "Idempotency key logged" }
    ],
    steps: [
      { key: "ticket", label: "Ticket", status: "Passed", summary: "PAY-204 · 2 ACs" },
      { key: "dom_sync", label: "DOM sync", status: "Passed", summary: "2 pages synced" },
      { key: "context", label: "Context", status: "Passed", summary: "Matched checkout page" },
      { key: "plan", label: "Test plan", status: "Passed", summary: "1 browser, 1 unit" },
      { key: "unit", label: "Unit · Agent", status: "Running", summary: "Waiting for agent result for U01" },
      { key: "browser", label: "Browser · casesnap-mcp", status: "Running", summary: "Executing E01" },
      { key: "report", label: "Report", status: "Pending", summary: "Awaiting completion" }
    ],
    cases: [
      {
        caseId: "U01",
        type: "unit",
        acIds: ["AC-02"],
        title: "Idempotency key deduplicates retries",
        expected: "Single ledger entry",
        expectedSource: "Ticket AC",
        externalTestId: "CheckoutTests.DeduplicatesKey",
        source: "Agent reported",
        status: "Running",
        required: true,
        attempts: [
          {
            attemptId: "att-pay-u01-1",
            attemptNumber: 1,
            status: "Running",
            source: "Agent reported",
            evidenceState: "None",
            summary: "Waiting for agent unit test result",
            expected: "Single ledger entry",
            actual: null,
            failedStep: null,
            reproduction: null,
            diagnostics: [],
            durationMs: 0,
            createdAt: now,
            completedAt: null,
            artifacts: []
          }
        ]
      },
      {
        caseId: "E01",
        type: "browser",
        acIds: ["AC-01"],
        title: "Double click Pay charges once",
        expected: "Single receipt shown",
        expectedSource: "Ticket AC",
        pageId: "checkout",
        role: "buyer",
        source: "Playwright",
        status: "Running",
        required: true,
        steps: [{ action: "click", locator: "role:button:Pay now" }],
        assertions: [{ action: "count", locator: "testid:receipt", count: 1 }],
        attempts: [
          {
            attemptId: "att-pay-e01-1",
            attemptNumber: 1,
            status: "Running",
            source: "Playwright",
            evidenceState: "None",
            summary: "Running browser steps...",
            expected: "Single receipt shown",
            actual: null,
            failedStep: null,
            reproduction: null,
            diagnostics: [],
            durationMs: 0,
            createdAt: now,
            completedAt: null,
            artifacts: []
          }
        ]
      }
    ],
    events: [{ seq: 4, type: "browser.running", message: "Running E01", caseId: "E01", timestamp: now }]
  };
}

function buildProgress(run) {
  const cases = run.cases || [];
  const terminal = (s) => ["Passed", "Failed", "Blocked", "Cancelled"].includes(s);
  const completedCases = cases.filter((c) => terminal(c.status)).length;
  const passedCases = cases.filter((c) => c.status === "Passed").length;
  const failedCases = cases.filter((c) => c.status === "Failed").length;
  const blockedCases = cases.filter((c) => c.status === "Blocked").length;
  const pendingCases = cases.length - completedCases;
  const browserCases = cases.filter((c) => c.type === "browser").length;
  const unitCases = cases.filter((c) => c.type === "unit").length;
  const acs = run.acceptanceCriteria || [];
  const acPassed = acs.filter((ac) => {
    const linked = cases.filter((c) => (c.acIds || []).includes(ac.id));
    return linked.length > 0 && linked.every((c) => c.status === "Passed");
  }).length;
  const uncoveredAcIds = acs
    .filter((ac) => !cases.some((c) => (c.acIds || []).includes(ac.id)))
    .map((ac) => ac.id);

  return {
    totalCases: cases.length,
    completedCases,
    passedCases,
    failedCases,
    blockedCases,
    pendingCases,
    browserCases,
    unitCases,
    acTotal: acs.length,
    acPassed,
    uncoveredAcIds
  };
}

function buildRunSummary(run) {
  const p = buildProgress(run);
  return {
    runId: run.runId,
    projectId: run.projectId,
    ticketId: run.ticketId,
    title: run.title,
    environment: run.environment,
    revision: run.revision,
    status: run.status,
    verdict: run.verdict,
    totalCases: p.totalCases,
    completedCases: p.completedCases,
    passedCases: p.passedCases,
    failedCases: p.failedCases,
    evidenceIncomplete: run.evidenceIncomplete,
    seq: run.seq,
    createdAt: run.createdAt,
    updatedAt: run.updatedAt,
    url: `/runs/${run.ticketId}/${run.runId}`
  };
}

function buildPipelineView(run, afterSeq) {
  const events = Number.isFinite(afterSeq)
    ? (run.events || []).filter((e) => e.seq > afterSeq)
    : (run.events || []);
  return {
    runId: run.runId,
    projectId: run.projectId,
    ticketId: run.ticketId,
    title: run.title,
    environment: run.environment,
    revision: run.revision,
    status: run.status,
    verdict: run.verdict,
    seq: run.seq,
    planLocked: run.planLocked,
    evidenceIncomplete: run.evidenceIncomplete,
    durationMs: run.durationMs,
    createdAt: run.createdAt,
    updatedAt: run.updatedAt,
    completedAt: run.completedAt,
    progress: buildProgress(run),
    steps: run.steps,
    acceptanceCriteria: run.acceptanceCriteria,
    cases: run.cases,
    events
  };
}

function buildEvidenceView(run) {
  const cases = (run.cases || []).map((c) => {
    const activeArts = (c.attempts || []).flatMap((a) => a.artifacts || []).filter((a) => !a.isDeleted);
    const hasDeleted = (c.attempts || []).flatMap((a) => a.artifacts || []).some((a) => a.isDeleted);
    const evState = hasDeleted && activeArts.length === 0 ? "Deleted" : activeArts.length > 0 ? "Complete" : "None";
    return {
      caseId: c.caseId,
      type: c.type,
      acIds: c.acIds || [],
      title: c.title,
      expected: c.expected,
      source: c.source,
      status: c.status,
      evidenceState: evState,
      attempts: (c.attempts || []).map((a) => ({
        ...a,
        artifacts: (a.artifacts || []).map((art) => ({ ...art }))
      }))
    };
  });
  const firstFail = cases.find((c) => c.status === "Failed");
  const allActive = cases.flatMap((c) => c.attempts).flatMap((a) => a.artifacts).filter((a) => !a.isDeleted);

  return {
    runId: run.runId,
    projectId: run.projectId,
    ticketId: run.ticketId,
    status: run.status,
    verdict: run.verdict,
    evidenceIncomplete: run.evidenceIncomplete,
    warning: run.evidenceIncomplete ? "Some evidence files were deleted." : null,
    defaultCaseId: (firstFail && firstFail.caseId) || (cases[0] && cases[0].caseId) || null,
    cases,
    artifacts: allActive
  };
}

function readJsonBody(req) {
  return new Promise((resolve) => {
    const chunks = [];
    req.on("data", (chunk) => chunks.push(chunk));
    req.on("end", () => {
      const raw = Buffer.concat(chunks).toString("utf8");
      if (!raw) return resolve({});
      try {
        resolve(JSON.parse(raw));
      } catch {
        resolve({});
      }
    });
  });
}

function sendJson(res, status, payload) {
  const body = JSON.stringify(payload);
  res.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Content-Length": Buffer.byteLength(body)
  });
  res.end(body);
}

export async function startFixtureServer(initialState) {
  const state = initialState || createDefaultFixtureState();
  const requests = [];
  let exportCounter = 1;

  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url, "http://127.0.0.1");
    const pathname = url.pathname;
    const method = req.method || "GET";
    const body = method !== "GET" && method !== "HEAD" ? await readJsonBody(req) : null;

    requests.push({
      method,
      pathname,
      search: url.search,
      headers: { ...req.headers },
      body
    });

    // Enforce X-CaseSnap: 1 on API mutations
    if (pathname.startsWith("/api/") && method !== "GET" && method !== "HEAD") {
      if (req.headers["x-casesnap"] !== "1") {
        return sendJson(res, 403, { error: "Missing required X-CaseSnap: 1 header." });
      }
    }

    if (pathname === "/health" && method === "GET") {
      return sendJson(res, 200, { status: "ok", service: "casesnap-mcp", version: state.update.currentVersion });
    }

    // Update API
    if (pathname === "/api/update" && method === "GET") {
      return sendJson(res, 200, { ...state.update });
    }
    if (pathname === "/api/update/check" && method === "POST") {
      return sendJson(res, 200, { ...state.update });
    }
    if (pathname === "/api/update/claim" && method === "POST") {
      const result = { ...state.update };
      state.update.showPopup = false;
      return sendJson(res, 200, result);
    }
    if (pathname === "/api/update/defer" && method === "POST") {
      state.update.showPopup = false;
      state.update.message = `Deferred v${state.update.version} for 24 hours.`;
      return sendJson(res, 200, { ...state.update });
    }
    if (pathname === "/api/update/apply" && method === "POST") {
      if (state.update.busy) {
        state.update.scheduled = true;
        state.update.message = `Scheduled update to v${state.update.version} when active work completes.`;
      } else {
        state.update.scheduled = true;
        state.update.message = `Applying v${state.update.version}... server will restart shortly.`;
      }
      return sendJson(res, 200, { ...state.update });
    }
    if (pathname === "/api/update/cancel" && method === "POST") {
      state.update.scheduled = false;
      state.update.message = "Scheduled update cancelled.";
      return sendJson(res, 200, { ...state.update });
    }

    // Runs API
    if (pathname === "/api/runs" && method === "GET") {
      const list = Object.values(state.runs)
        .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))
        .map(buildRunSummary);
      return sendJson(res, 200, { runs: list });
    }

    const pipelineMatch = pathname.match(/^\/api\/runs\/([^/]+)\/pipeline$/);
    if (pipelineMatch && method === "GET") {
      const run = state.runs[decodeURIComponent(pipelineMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      const afterSeqParam = url.searchParams.get("afterSeq");
      const afterSeq = afterSeqParam !== null ? Number(afterSeqParam) : NaN;
      return sendJson(res, 200, buildPipelineView(run, afterSeq));
    }

    const evidenceMatch = pathname.match(/^\/api\/runs\/([^/]+)\/evidence$/);
    if (evidenceMatch && method === "GET") {
      const run = state.runs[decodeURIComponent(evidenceMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      return sendJson(res, 200, buildEvidenceView(run));
    }

    if (evidenceMatch && method === "DELETE") {
      const run = state.runs[decodeURIComponent(evidenceMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      const confirm = url.searchParams.get("confirm") === "true";
      const activeArts = (run.cases || [])
        .flatMap((c) => c.attempts || [])
        .flatMap((a) => a.artifacts || [])
        .filter((a) => !a.isDeleted);
      const totalBytes = activeArts.reduce((sum, a) => sum + (a.sizeBytes || 0), 0);
      if (!confirm) {
        return sendJson(res, 200, {
          runId: run.runId,
          deleted: false,
          fileCount: activeArts.length,
          totalBytes,
          evidenceIncomplete: run.evidenceIncomplete,
          deletedAt: null,
          message: "Confirmation required."
        });
      }
      const deletedAt = new Date().toISOString();
      activeArts.forEach((a) => {
        a.isDeleted = true;
        a.deletedAt = deletedAt;
      });
      if (activeArts.length > 0) run.evidenceIncomplete = true;
      run.seq += 1;
      return sendJson(res, 200, {
        runId: run.runId,
        deleted: true,
        fileCount: activeArts.length,
        totalBytes,
        evidenceIncomplete: run.evidenceIncomplete,
        deletedAt,
        message: "Evidence files deleted; case history preserved."
      });
    }

    const artifactMatch = pathname.match(/^\/api\/runs\/([^/]+)\/evidence\/artifacts\/([^/]+)\/content$/);
    if (artifactMatch && method === "GET") {
      const run = state.runs[decodeURIComponent(artifactMatch[1])];
      const aid = decodeURIComponent(artifactMatch[2]);
      const art = run && (run.cases || [])
        .flatMap((c) => c.attempts || [])
        .flatMap((a) => a.artifacts || [])
        .find((a) => a.artifactId === aid);
      if (!art || art.isDeleted) {
        res.writeHead(410);
        return res.end("Gone");
      }
      if (art.contentType.startsWith("image/")) {
        res.writeHead(200, { "Content-Type": "image/png" });
        return res.end(TINY_PNG);
      }
      res.writeHead(200, { "Content-Type": art.contentType || "text/plain" });
      return res.end(art.preview || "artifact content");
    }

    const cancelMatch = pathname.match(/^\/api\/runs\/([^/]+)\/cancel$/);
    if (cancelMatch && method === "POST") {
      const run = state.runs[decodeURIComponent(cancelMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      let cancelledBrowserCases = 0;
      const unitOpen = [];
      for (const c of run.cases || []) {
        const isTerminal = ["Passed", "Failed", "Blocked", "Cancelled"].includes(c.status);
        if (!isTerminal && c.type === "browser") {
          c.status = "Cancelled";
          if (c.attempts?.length) c.attempts[c.attempts.length - 1].status = "Cancelled";
          cancelledBrowserCases += 1;
        } else if (!isTerminal && c.type === "unit") {
          unitOpen.push(c.caseId);
        }
      }
      run.status = "Cancelled";
      run.verdict = "Blocked";
      run.seq += 1;
      return sendJson(res, 200, {
        runId: run.runId,
        status: run.status,
        verdict: run.verdict,
        cancelledBrowserCases,
        unitCasesRequiringAgentStop: unitOpen,
        message: unitOpen.length > 0
          ? "Browser queue stopped. Ask agent to stop running unit tests."
          : "Run cancelled."
      });
    }

    const finishMatch = pathname.match(/^\/api\/runs\/([^/]+)\/finish$/);
    if (finishMatch && method === "POST") {
      const run = state.runs[decodeURIComponent(finishMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      const blockedCases = [];
      for (const c of run.cases || []) {
        if (!["Passed", "Failed", "Blocked", "Cancelled"].includes(c.status)) {
          c.status = "Blocked";
          if (c.attempts?.length) {
            c.attempts[c.attempts.length - 1].status = "Blocked";
            c.attempts[c.attempts.length - 1].summary = "Run finished manually without agent result.";
          }
          blockedCases.push(c.caseId);
        }
      }
      run.status = "Completed";
      run.verdict = run.cases.some((c) => c.status === "Failed") ? "Failed" : "Blocked";
      run.completedAt = new Date().toISOString();
      run.seq += 1;
      return sendJson(res, 200, {
        runId: run.runId,
        status: run.status,
        verdict: run.verdict,
        blockedCaseIds: blockedCases,
        message: "Run finished; incomplete cases marked Blocked."
      });
    }

    const retryMatch = pathname.match(/^\/api\/runs\/([^/]+)\/retry$/);
    if (retryMatch && method === "POST") {
      const run = state.runs[decodeURIComponent(retryMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      const ids = Array.isArray(body?.caseIds) && body.caseIds.length > 0
        ? body.caseIds
        : run.cases.filter((c) => c.type === "browser" && c.status !== "Passed").map((c) => c.caseId);
      const retried = [];
      const unitRetry = [];
      for (const cid of ids) {
        const c = run.cases.find((item) => item.caseId === cid);
        if (!c) continue;
        if (c.type === "browser") {
          const nextNum = (c.attempts?.length || 0) + 1;
          const attId = `att-${cid.toLowerCase()}-${nextNum}`;
          c.attempts.push({
            attemptId: attId,
            attemptNumber: nextNum,
            status: "Queued",
            source: "Playwright",
            evidenceState: "None",
            summary: "Queued clean-fixture retry",
            expected: c.expected,
            actual: null,
            failedStep: null,
            reproduction: null,
            diagnostics: [],
            durationMs: 0,
            createdAt: new Date().toISOString(),
            completedAt: null,
            artifacts: []
          });
          c.status = "Queued";
          retried.push({ caseId: cid, attemptId: attId, attemptNumber: nextNum, status: "Queued", summary: "Queued" });
        } else {
          unitRetry.push(cid);
        }
      }
      if (retried.length > 0) run.status = "Running";
      run.seq += 1;
      return sendJson(res, 200, {
        runId: run.runId,
        status: run.status,
        retriedBrowserAttempts: retried,
        unitCasesRequiringAgentRetry: unitRetry,
        message: retried.length > 0
          ? `Queued ${retried.length} browser retry attempt(s).`
          : "Ask agent to retry unit cases."
      });
    }

    const exportMatch = pathname.match(/^\/api\/runs\/([^/]+)\/export$/);
    if (exportMatch && method === "POST") {
      const run = state.runs[decodeURIComponent(exportMatch[1])];
      if (!run) return sendJson(res, 404, { error: "Run not found." });
      const eid = `exp-${exportCounter++}`;
      const fmt = (body?.format || "html").toLowerCase();
      const scope = body?.scope || "run";
      const includeSensitive = Boolean(body?.includeSensitive);
      const warnings = [];
      if (!includeSensitive) warnings.push("Sensitive artifacts were excluded.");
      if (run.evidenceIncomplete) warnings.push("Evidence incomplete.");
      state.exports[eid] = {
        format: fmt,
        content: fmt === "zip" ? Buffer.from("PK\x03\x04fixture") : Buffer.from(`<!doctype html><title>${run.ticketId}</title><h1>Export ${scope}</h1>`),
        fileName: `${run.ticketId}-${run.runId}-${scope}.${fmt}`
      };
      return sendJson(res, 200, {
        exportId: eid,
        runId: run.runId,
        ticketId: run.ticketId,
        format: fmt,
        scope,
        fileCount: fmt === "zip" ? 4 : 1,
        sizeBytes: 2048,
        sha256: "exp-sha",
        isPartial: run.status !== "Completed",
        evidenceIncomplete: run.evidenceIncomplete,
        warnings,
        downloadUrl: `/api/exports/${eid}`,
        localPath: `/tmp/${run.ticketId}-${eid}.${fmt}`
      });
    }

    const downloadMatch = pathname.match(/^\/api\/exports\/([^/]+)$/);
    if (downloadMatch && method === "GET") {
      const exp = state.exports[decodeURIComponent(downloadMatch[1])];
      if (!exp) {
        res.writeHead(404);
        return res.end("Not found");
      }
      res.writeHead(200, {
        "Content-Type": exp.format === "zip" ? "application/zip" : "text/html; charset=utf-8",
        "Content-Disposition": `attachment; filename="${exp.fileName}"`
      });
      return res.end(exp.content);
    }

    // Static files & SPA deep link fallback
    const safeRel = pathname === "/" || pathname.startsWith("/runs/") || pathname === "/run.html"
      ? "index.html"
      : pathname.replace(/^\/+/, "");
    const shared = safeRel.startsWith("shared/");
    const root = shared ? path.resolve(WWWROOT, "../../../preview") : WWWROOT;
    const targetPath = path.resolve(root, shared ? safeRel.slice(7) : safeRel);
    if (!targetPath.startsWith(root + path.sep) || !fs.existsSync(targetPath) || fs.statSync(targetPath).isDirectory()) {
      const fallback = path.join(WWWROOT, "index.html");
      if (fs.existsSync(fallback)) {
        res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
        return res.end(fs.readFileSync(fallback));
      }
      res.writeHead(404);
      return res.end("Not found");
    }

    const ext = path.extname(targetPath).toLowerCase();
    res.writeHead(200, { "Content-Type": MIME_TYPES[ext] || "application/octet-stream" });
    return res.end(fs.readFileSync(targetPath));
  });

  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address();

  return {
    baseUrl: `http://127.0.0.1:${port}`,
    state,
    requests,
    close: () => new Promise((resolve) => {
      server.close(resolve);
      server.closeAllConnections();
    })
  };
}
