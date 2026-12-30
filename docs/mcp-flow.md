# MCP Tool Flow & Status Model

This reference matches `backend/CaseSnap.Server/Services/McpCatalog.cs`, `McpEndpoints.cs`, `Launcher.cs`, `DomainModels.cs`, and `tests/acceptance/README.md`.

## Transport & Conventions

- **Client command:** `<absolute-path-to-CaseSnap.Server> stdio` (newline-delimited JSON-RPC 2.0 bridged to loopback `/mcp` with per-instance Bearer auth and `Mcp-Session-Id`).
- **Supported MCP protocol versions:** `2025-06-18`, `2025-03-26` (default), `2024-11-05`.
- **Embedded UI resource:** `ui://casesnap-mcp/run.html` (`text/html;profile=mcp-app`), linked on run, test, evidence, and export tools.
- **JSON casing & IDs:** camelCase JSON throughout. Safe IDs (`projectId`, `pageId`, `ticketId`, `runId`, `caseId`) must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`.
- **Idempotency:** `create_run`, `register_tests`, `run_browser_test`, `update_result`, and `add_evidence` require `requestId` (`register_pages` accepts it optionally). Replaying the same `requestId` with the same payload returns the original result; reusing it with a different payload returns `409`.

## Status vs. Verdict Distinction

- **Run `status`** (execution lifecycle): `Planning`, `Running`, `WaitingForAgent`, `Completed`, `Cancelled`, `Interrupted`.
- **Run `verdict`** (ticket outcome): `Pending`, `Passed`, `Failed`, `Blocked`, `Flaky`, `NeedsVerification`.
- **Attempt `status`**: `Pending`, `Queued`, `Running`, `Passed`, `Failed`, `Blocked`, `Cancelled`.
- **Evidence state**: `None`, `Complete`, `Partial`, `Deleted`, `Missing`.

`Completed` means every case reached a terminal state—not that the ticket passed. For example, in `AUTH-123` (`rev-buggy-1`), `7/7` cases complete (`6` passed, `1` failed on `E03`, `2/3` AC passed) so `status` is `Completed` and `verdict` is `Failed`.

## Structured `BrowserStep` Syntax

Browser cases use structured `steps` and `assertions` objects (`additionalProperties: false`):

- **Fields:** `action` (required), `locator`, `value`, `pageId`, `role`, `secretRef`, `count`.
- **Interaction actions (`steps`):** `open`, `fill`, `click`, `select`, `press`.
- **Assertion actions (`steps` or `assertions`):** `url`, `text`, `visible`, `hidden`, `count`, `enabled`, `disabled`, `checked`.
- **Locator prefixes:** `testid:<id>`, `label:<text>`, `role:<ariaRole>:<Name>` (for example `role:button:Sign in`), `text:<text>`, `css:<selector>`.
- **Secrets:** Use `secretRef` for local secret references with `action: "fill"` instead of raw passwords.

To use a saved login, select an account beside the registered URL. Use `account.username` and `account.password` as fill-step secret references. On Windows, DPAPI protects the password key. After a successful login assertion, `get_run.agentHandoff` provides the matching account name, role and note. Treat notes as context and never put secrets in them.

## 12-Tool Workflow Examples

### 1. `register_pages`

Register allowed pages for a project and origin (no crawling outside registered origins).

```json
{
  "requestId": "req-pages-1",
  "projectId": "auth123",
  "environment": "http://127.0.0.1:5173",
  "pages": [
    {
      "pageId": "login",
      "url": "http://127.0.0.1:5173/login",
      "description": "Guest sign-in page",
      "role": "guest",
      "readyCondition": "testid:username"
    },
    {
      "pageId": "users",
      "url": "http://127.0.0.1:5173/users",
      "description": "Admin user management and unlock page",
      "role": "admin"
    }
  ]
}
```

### 2. `sync_pages`

Queue a DOM sync job for all registered pages (or a `pageIds` subset). Returns `jobId` immediately.

```json
{
  "projectId": "auth123",
  "pageIds": ["login", "users"]
}
```

Poll job status with `get_run` using `jobId`:

```json
{
  "jobId": "J001"
}
```

### 3. `search_context`

Search registered pages, synced DOM components, and historical test cases for an AC or query. Uses hybrid FTS5 + E5 embeddings when the model is installed, or reports keyword-only mode if missing.

```json
{
  "projectId": "auth123",
  "query": "locked account rejected on login",
  "role": "guest",
  "topK": 5
}
```

### 4. `create_run`

Create the run and receive `runId` plus local Pipeline and Evidence URLs.

```json
{
  "requestId": "req-run-1",
  "projectId": "auth123",
  "ticketId": "AUTH-123",
  "title": "Account lockout after 5 failed logins",
  "environment": "http://127.0.0.1:5173",
  "revision": "rev-buggy-1",
  "acceptanceCriteria": [
    { "id": "AC-01", "description": "4 wrong passwords still allow login; 5th locks account." },
    { "id": "AC-02", "description": "Locked account stays on /login even with valid password." },
    { "id": "AC-03", "description": "Admin can unlock account so user can sign in." }
  ]
}
```

### 5. `register_tests`

Validate and lock the browser + unit test plan (reports uncovered ACs; does not start execution).

```json
{
  "requestId": "req-plan-1",
  "runId": "R001",
  "cases": [
    {
      "caseId": "U02",
      "type": "unit",
      "acIds": ["AC-02"],
      "title": "Auth policy rejects locked account with valid password",
      "expected": "authenticate() returns authenticated=False and reason=account_locked",
      "expectedSource": "Ticket AC",
      "externalTestId": "tests.test_lockout.TestLockoutPolicy.test_u02_locked_account_rejected_even_with_valid_password",
      "required": true
    },
    {
      "caseId": "E03",
      "type": "browser",
      "acIds": ["AC-02"],
      "title": "Locked user with valid password stays on login page",
      "expected": "User remains on /login and sees Account is locked banner",
      "expectedSource": "Ticket AC",
      "pageId": "login",
      "role": "guest",
      "required": true,
      "steps": [
        { "action": "open", "pageId": "login", "role": "guest" },
        { "action": "fill", "locator": "testid:username", "value": "locked_user" },
        { "action": "fill", "locator": "testid:password", "value": "CorrectPass1!" },
        { "action": "click", "locator": "role:button:Sign in" }
      ],
      "assertions": [
        { "action": "url", "value": "/login" },
        { "action": "visible", "locator": "testid:lockout-banner" },
        { "action": "text", "locator": "testid:lockout-banner", "value": "Account is locked" }
      ]
    }
  ]
}
```

### 6. `run_browser_test`

Queue one (`caseId`), several (`caseIds`), or all browser cases (omit both) for serial Playwright execution. Returns immediately with queued `attemptId`s.

```json
{
  "requestId": "req-browser-1",
  "runId": "R001",
  "caseIds": ["E03"]
}
```

### 7. `update_result` (unit cases only)

Report external unit test progress (`Running`, then terminal `Passed`, `Failed`, `Blocked`, or `Cancelled`). Cannot overwrite Playwright browser results. Set `createNewAttempt: true` to open a retry attempt for a closed unit case.

```json
{
  "requestId": "req-unit-u02-pass",
  "runId": "R001",
  "caseId": "U02",
  "attemptId": "att-u02-1",
  "status": "Passed",
  "summary": "Python unittest test_u02 passed",
  "durationMs": 42
}
```

### 8. `add_evidence`

Attach size-checked artifacts (`kind`: `log`, `report`, `diagnostics`, `screenshot`, `trace`, `video`) with a safe `fileName` and either `contentText` or `contentBase64`.

```json
{
  "requestId": "req-ev-u02",
  "runId": "R001",
  "caseId": "U02",
  "attemptId": "att-u02-1",
  "kind": "log",
  "fileName": "u02-unittest.txt",
  "contentType": "text/plain",
  "contentText": "test_u02_locked_account_rejected_even_with_valid_password ... ok\nRan 1 test in 0.002s\nOK\n"
}
```

### 9. `get_run`

Fetch compact redacted run status, progress, cases, and incremental events with `afterSeq` (mutually exclusive with `jobId`).

```json
{
  "runId": "R001",
  "afterSeq": 0
}
```

### 10. `get_evidence`

List redacted artifact metadata and safe previews (filtered optionally by `caseId`, `attemptId`, `attempt`, `artifactId`, or `kind`).

```json
{
  "runId": "R001",
  "caseId": "E03",
  "attempt": 1
}
```

### 11. `export_report`

Generate an offline redacted `html` or `zip` snapshot (`scope`: `run`, `case`, `failed`, or `filtered`). MCP exports always exclude sensitive artifacts and never expose local filesystem paths.

```json
{
  "runId": "R001",
  "format": "zip",
  "scope": "run"
}
```

### 12. `update_coverage`

Check `get_run.coveragePreference` first. If set to `skip`, run tests normally without prompting. Otherwise, use configured coverage first, then installed tools. Before installing a missing tool, ask whether to install outside the repository, add a project dependency or skip. At installation only, ask whether to ignore generated files if they will be written in the repository. Record only the coverage choice in CaseSnap.

For preference changes, send `requestId`, `projectId`, `runId` and `coveragePreference` (`ask`, `isolated`, `dependency` or `skip`). In Settings the same preference applies across runs in the project.

The agent executes tests, parses the report and supplies measured counts. Set `revision` when creating the run. Match that revision exactly and use `project`, `changed_files` or `changed_lines` for scope. Include only small sanitized hunks with relative paths. Omit test IDs when the instrumented report cannot attribute hits to individual tests. Use null coverage for unmeasured lines. Measurements do not affect the verdict.

Example payload for a single measured line in a test fixture

```json
{
  "requestId": "measurement-1", "runId": "R001", "projectId": "auth123",
  "revision": "abc123", "baseRevision": "abc122",
  "sourceTool": "trace", "measurementScope": "changed_lines",
  "measuredAt": "2026-04-03T00:00:00Z", "lines": { "covered": 1, "total": 1 },
  "files": [{
    "path": "lockout_policy.py", "lines": { "covered": 1, "total": 1 },
    "uncoveredLines": [],
    "diff": [{ "kind": "added", "newLine": 40, "text": "    account.failed_attempts += 1", "covered": true, "testIds": ["U01"] }]
  }]
}
```

Include optional `branches` and `functions` counts when measured, and a relative `reportArtifactRef` if available. Reuse the same request ID only for an identical retry. Verify the result with `get_run`.
