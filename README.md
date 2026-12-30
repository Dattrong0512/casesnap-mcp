<div align="center">

<img src="docs/media/logo.svg" alt="CaseSnap MCP logo" width="68" height="68" />

# CaseSnap MCP

**Turn a ticket into a verified local test run, with the AI agent you already use.**

A local MCP server that runs structured Playwright browser tests and collects evidence.<br />
Follow progress live on **Pipeline**, then inspect failures, replays, and coverage on **Evidence**.

[![CI](https://img.shields.io/github/actions/workflow/status/Dattrong0512/casesnap-mcp/ci.yml?branch=main&style=flat-square&label=CI&logo=githubactions&logoColor=white)](https://github.com/Dattrong0512/casesnap-mcp/actions/workflows/ci.yml?query=branch%3Amain)
[![Release](https://img.shields.io/github/v/release/Dattrong0512/casesnap-mcp?style=flat-square&label=release)](https://github.com/Dattrong0512/casesnap-mcp/releases/latest)
![MCP](https://img.shields.io/badge/MCP-12%20tools-18181b?style=flat-square)
![Runtime](https://img.shields.io/badge/.NET%2010-self--contained-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Browser](https://img.shields.io/badge/Playwright-Chromium-2EAD33?style=flat-square&logo=playwright&logoColor=white)

[![Download for Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64%20(.exe)-0A84D8?style=for-the-badge&logo=data:image/svg%2bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI%2BPHBhdGggZmlsbD0iI2ZmZiIgZD0iTTMgM2g4LjV2OC41SDN6TTEyLjUgM0gyMXY4LjVoLTguNXpNMyAxMi41aDguNVYyMUgzek0xMi41IDEyLjVIMjFWMjFoLTguNXoiLz48L3N2Zz4%3D)](https://github.com/Dattrong0512/casesnap-mcp/releases/latest)

![CaseSnap MCP Pipeline view showing AUTH-123 test results](docs/media/pipeline.png)

**[Install](#install) · [Features](#features) · [Evidence](#evidence) · [MCP Flow](docs/mcp-flow.md) · [Setup](docs/setup.md) · [Development](docs/development.md)**

<kbd>Claude Code</kbd> &nbsp;
<kbd>Codex</kbd> &nbsp;
<kbd>Gemini CLI</kbd> &nbsp;
<kbd>Cursor</kbd> &nbsp;
<kbd>VS Code</kbd> &nbsp;
<kbd>Antigravity</kbd>

</div>

## Install

No .NET SDK, Node.js, Python, or Docker required for the packaged Windows build.

1. Download `casesnap-mcp-setup.exe` (or portable `casesnap-mcp-win-x64.zip`) from [the latest release](https://github.com/Dattrong0512/casesnap-mcp/releases/latest) and run it (installs per-user to `%LOCALAPPDATA%\casesnap-mcp\app\CaseSnap.Server.exe`).
2. Launch setup, pick your AI clients, and confirm:

   ```powershell
   & "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" setup
   ```

   Setup caches Playwright Chromium and the local E5 model, registers selected clients, starts the loopback host, and opens your browser pairing link.
3. Verify or re-pair anytime:

   ```powershell
   & "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" doctor
   & "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" pair
   ```

**Local builds are unsigned**, so Windows SmartScreen may show a warning. macOS and Linux packaging scripts live in [packaging/README.md](packaging/README.md) (Windows x64 is built first).

## Features

- **Two screens.** Track live progress on **Pipeline**, then review screenshots, videos, traces, and logs on **Evidence**.
- **Clear agent split.** Your AI agent reads the ticket and runs unit tests (`Agent reported`). CaseSnap MCP executes structured Playwright browser steps and records real evidence.
- **Live Reproduce.** Re-run any browser case in a visible browser window on the same case, with Pause/Resume/Stop while keeping the original verdict and evidence intact.
- **Saved login profiles.** Save URL-scoped accounts (`name`, optional `role`, `username`, `password`, and `note`) so agents sign in and follow your post-login instructions.
- **Coverage diff.** Inspect line-level coverage diffs inside the dashboard and hover any line to see which tests hit it (enabled only when your project allows coverage).
- **Offline exports.** Export runs or failed cases as self-contained HTML reports or ZIP bundles, and delete evidence files without losing test results.
- **Honest status vs. verdict.** Run progress (`Completed`) stays separate from ticket verdict (`Passed`, `Failed`, `Blocked`, `Flaky`, `NeedsVerification`).

## Evidence

Real captures from the local `AUTH-123` (`rev-buggy-1`) acceptance run:

| Evidence & Failure Detail (`E03`) | Coverage Diff (sample `update_coverage` payload) |
|---|---|
| ![CaseSnap MCP Evidence view for failed case E03 with screenshot, video, and trace](docs/media/evidence-e03.png) | ![CaseSnap MCP Coverage diff inspector with hover attribution tooltip](docs/media/coverage-diff.png) |

## Try it

With your app running locally (for example `http://localhost:5173`), send this prompt to your AI agent:

> Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173, create the test cases, and collect evidence.

Your agent registers pages, locks browser and unit tests, runs them, and returns a local link like `http://127.0.0.1:5278/runs/AUTH-123/R001`.

## Privacy & Security

- **Loopback only.** Listens only on `127.0.0.1` with `Host`, `Origin`, and `Sec-Fetch-Site` checks.
- **Separated auth.** `stdio` MCP calls use a private per-instance Bearer token; the web UI uses a one-time `/pair?code=...` link and `HttpOnly` cookie.
- **No source indexing.** Indexes only registered page URLs, sanitized DOM elements, and past test cases in local SQLite.
- **Protected secrets & exports.** Saved passwords use Windows DPAPI, logs and previews redact secrets, and sensitive artifacts stay out of default exports.

## Known Limitations

- **Windows x64 first.** Linux x64 and macOS builds are deferred.
- **One active run at a time** with serial desktop Chromium execution.
- **No direct Jira sync** or external CI/LLM orchestration.

## Local Development

```powershell
# Run server, packaging, and fixture tests
dotnet test CaseSnap.sln
dotnet test tests/packaging/CaseSnap.Packaging.Tests.csproj
node --test tests/acceptance/fixture.test.mjs

# Run live UI contract tests
npm --prefix tests/ui test

# Build Windows installer (artifacts/dist/casesnap-mcp-setup.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-windows.ps1 -Version 1.0.0
```

## More

[Setup & Troubleshooting](docs/setup.md) · [MCP Tool Flow](docs/mcp-flow.md) · [Development](docs/development.md) · [Packaging](packaging/README.md) · [AUTH-123 Acceptance](tests/acceptance/README.md)
