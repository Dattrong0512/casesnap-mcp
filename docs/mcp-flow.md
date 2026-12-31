# MCP Tool Flow & Status Model

Reference for the 12 tools in `CaseSnap.Server` (`McpCatalog.cs`, `McpEndpoints.cs`).

## Transport & Conventions

- **Transport:** `<CaseSnap.Server> stdio` bridges newline-delimited JSON-RPC 2.0 to loopback `/mcp` with per-instance Bearer auth and `Mcp-Session-Id`.
- **Protocol versions:** `2025-06-18`, `2025-03-26` (default), `2024-11-05`.
- **Embedded UI resource:** `ui://casesnap-mcp/run.html` (`text/html;profile=mcp-app`), linked on run, test, coverage, evidence, and export tools.
- **IDs & JSON:** camelCase JSON. Safe IDs (`projectId`, `pageId`, `ticketId`, `runId`, `caseId`) match `^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$`.
- **Idempotency:** `create_run`, `register_tests`, `run_browser_test`, `update_result`, `update_coverage`, and `add_evidence` require `requestId` (`register_pages` accepts it optionally). Same `requestId` + same payload replays the result. A different payload returns `409`.

## Status vs. Verdict

- **Run `status`:** `Planning`, `Running`, `WaitingForAgent`, `Completed`, `Cancelled`, `Interrupted`.
- **Run `verdict`:** `Pending`, `Passed`, `Failed`, `Blocked`, `Flaky`, `NeedsVerification`.
- **Attempt `status`:** `Pending`, `Queued`, `Running`, `Passed`, `Failed`, `Blocked`, `Cancelled`.
- **Evidence state:** `None`, `Complete`, `Partial`, `Deleted`, `Missing`.

`Completed` means every case reached a terminal state, not that the ticket passed (e.g., `6` passed + `1` failed -> `status: Completed`, `verdict: Failed`).

## Project and account selection

1. Call `search_context {}` to read the desktop project's `projectId`, `urls`, `activeUrl` and `login.accounts`. For another target, call `search_context {"projectId":"qa","url":"https://localhost:44333/admin","role":"admin"}`. An explicit project takes precedence.
2. If `login.credentialsMissing` is true, tell the user which project, URL or role needs an account in CaseSnap. Never request a password in chat. Confirm ambiguous accounts with the user.
3. For a matching account, use its `usernameRef` and `passwordRef` as `fill` step `secretRef` values. They only work for that project and URL scope.

## Structured `BrowserStep` & Saved Logins

Browser cases use structured `steps` and `assertions` objects (`additionalProperties: false`):

- **Fields:** `action` (required), `locator`, `value`, `pageId`, `role`, `secretRef`, `count`.
- **Interactions (`steps`):** `open`, `fill`, `click`, `select`, `press`.
- **Assertions (`steps` or `assertions`):** `url`, `text`, `visible`, `hidden`, `count`, `enabled`, `disabled`, `checked`.
- **Locators:** `testid:<id>`, `label:<text>`, `role:<ariaRole>:<Name>`, `text:<text>`, `css:<selector>`.
- For the selected account, `account.username` and `account.password` also work. After a passing login assertion, `get_run.agentHandoff` returns the account's name, role and note. Keep secrets out of notes.

## 12-Tool Summary

| # | Tool | Purpose | Key Inputs |
|---|---|---|---|
| 1 | `register_pages` | Register allowed pages and origin for a project (no off-origin crawling). | `projectId`, `environment`, `pages[]`, optional `requestId` |
| 2 | `sync_pages` | Queue DOM sync for registered pages and return `jobId` immediately. | `projectId`, optional `pageIds[]` |
| 3 | `search_context` | Discover the selected project and accounts. Supply a query to search pages, DOM and prior cases. | Optional `projectId`, `url`, `query`, `role`, `topK` |
| 4 | `create_run` | Create a run and return `runId` plus local Pipeline/Evidence URLs. | `requestId`, `projectId`, `ticketId`, `title`, `environment`, `revision`, `acceptanceCriteria[]` |
| 5 | `register_tests` | Validate and lock browser + unit test plan and report uncovered ACs. | `requestId`, `runId`, `cases[]` (`type`: `browser` \| `unit`) |
| 6 | `run_browser_test` | Queue one, several, or all browser cases for serial Playwright execution. | `requestId`, `runId`, optional `caseId` or `caseIds[]` |
| 7 | `update_result` | Report unit test progress/outcome (`Running`, `Passed`, `Failed`, `Blocked`, `Cancelled`). Cannot overwrite browser results. | `requestId`, `runId`, `caseId`, `attemptId`, `status`, `summary`, optional `createNewAttempt` |
| 8 | `add_evidence` | Attach a size-checked text artifact (`kind`: `log`, `report`, `diagnostics`, `note`) to a unit case or as supplemental context on a browser case. Browser screenshots, traces and videos are captured only by CaseSnap. | `requestId`, `runId`, `caseId`, `attemptId`, `kind`, `fileName`, `contentText` \| `contentBase64` |
| 9 | `get_run` | Poll redacted run status/delta events (`runId` + `afterSeq`) or sync job (`jobId`). | `runId` + optional `afterSeq`, or `jobId` |
| 10 | `get_evidence` | List redacted artifact metadata and safe previews (`kind` includes `screenshot`, `trace`, `video`). | `runId`, optional `caseId`, `attemptId`, `attempt`, `artifactId`, `kind` |
| 11 | `export_report` | Generate offline redacted `html` or `zip` snapshot (excludes sensitive artifacts and local paths). | `runId`, `format` (`html` \| `zip`), optional `scope` (`run` \| `case` \| `failed` \| `filtered`), `caseIds[]` |
| 12 | `update_coverage` | Save project coverage preference or submit measured coverage for the exact run revision. | `requestId`, `runId`, `projectId`, plus `coveragePreference` or measured counts & `files[]` |

## Key Payload Examples

### `register_pages` & `create_run`

```json
{
  "requestId": "req-pages-1",
  "projectId": "auth123",
  "environment": "http://127.0.0.1:5173",
  "pages": [
    { "pageId": "login", "url": "http://127.0.0.1:5173/login", "role": "guest", "readyCondition": "testid:username" }
  ]
}
```

```json
{
  "requestId": "req-run-1",
  "projectId": "auth123",
  "ticketId": "AUTH-123",
  "title": "Account lockout after 5 failed logins",
  "environment": "http://127.0.0.1:5173",
  "revision": "rev-buggy-1",
  "acceptanceCriteria": [
    { "id": "AC-02", "description": "Locked account stays on /login even with valid password." }
  ]
}
```

### `register_tests` (unit + browser)

Select a saved test account for the login URL before running this example.

```json
{
  "requestId": "req-plan-1",
  "runId": "R001",
  "cases": [
    {
      "caseId": "U02", "type": "unit", "acIds": ["AC-02"], "required": true,
      "title": "Auth policy rejects locked account with valid password",
      "expected": "authenticate() returns authenticated=False and reason=account_locked",
      "externalTestId": "tests.test_lockout.TestLockoutPolicy.test_u02"
    },
    {
      "caseId": "E03", "type": "browser", "acIds": ["AC-02"], "pageId": "login", "role": "guest", "required": true,
      "title": "Locked user with valid password stays on login page",
      "expected": "User remains on /login and sees Account is locked banner",
      "steps": [
        { "action": "open", "pageId": "login", "role": "guest" },
        { "action": "fill", "locator": "testid:username", "secretRef": "account.username" },
        { "action": "fill", "locator": "testid:password", "secretRef": "account.password" },
        { "action": "click", "locator": "role:button:Sign in" }
      ],
      "assertions": [
        { "action": "url", "value": "/login" },
        { "action": "text", "locator": "testid:lockout-banner", "value": "Account is locked" }
      ]
    }
  ]
}
```

### `update_result` & `add_evidence`

```json
{
  "requestId": "req-unit-u02", "runId": "R001", "caseId": "U02", "attemptId": "att-u02-1",
  "status": "Passed", "summary": "Python unittest test_u02 passed", "durationMs": 42
}
```

```json
{
  "requestId": "req-ev-u02", "runId": "R001", "caseId": "U02", "attemptId": "att-u02-1",
  "kind": "log", "fileName": "u02-unittest.txt", "contentType": "text/plain",
  "contentText": "test_u02 ... ok\nOK\n"
}
```

### `update_coverage`

Check `get_run.coveragePreference` first (`skip` runs normally without prompting). Otherwise use existing coverage config first, then standalone tools. Before installing missing tooling, ask whether to install isolated outside the repository, add a project dependency, or skip. Record preference changes with `requestId`, `projectId`, `runId`, and `coveragePreference` (`ask`, `isolated`, `dependency`, or `skip`, also editable in **Settings → Project**).

Submit measured counts matching the run's exact `revision` (`measurementScope`: `project`, `changed_files`, or `changed_lines`) with small sanitized diff hunks and relative paths. For `changed_lines`, calculate the source rows from `git diff $(git merge-base main HEAD)..HEAD`, then measure every executable changed row. Use `null` for unmeasured lines, omit `testIds` unless measured per-test attribution is available, and include optional `branches`, `functions`, or relative `reportArtifactRef`. Coverage does not affect verdict.

```json
{
  "requestId": "measurement-1", "runId": "R001", "projectId": "auth123",
  "revision": "rev-buggy-1", "baseRevision": "rev-base",
  "sourceTool": "trace", "measurementScope": "changed_lines",
  "measuredAt": "2026-04-03T00:00:00Z", "lines": { "covered": 1, "total": 1 },
  "files": [{
    "path": "lockout_policy.py", "lines": { "covered": 1, "total": 1 }, "uncoveredLines": [],
    "diff": [{ "kind": "added", "newLine": 40, "text": "    account.failed_attempts += 1", "covered": true, "testIds": ["U02"] }]
  }]
}
```
