<div align="center">

<img src="docs/media/logo.svg" alt="CaseSnap MCP logo" width="68" height="68" />

# CaseSnap MCP

**Turn a ticket into a verified local test run, with the AI agent you already use.**

A local MCP server with a React + Electron desktop app (system tray included) that runs structured Playwright browser tests and collects evidence.

[![CI](https://img.shields.io/github/actions/workflow/status/Dattrong0512/casesnap-mcp/ci.yml?branch=main&style=flat-square&label=CI&logo=githubactions&logoColor=white)](https://github.com/Dattrong0512/casesnap-mcp/actions/workflows/ci.yml?query=branch%3Amain)
[![Release](https://img.shields.io/github/v/release/Dattrong0512/casesnap-mcp?style=flat-square&label=release)](https://github.com/Dattrong0512/casesnap-mcp/releases/latest)
![MCP](https://img.shields.io/badge/MCP-12%20tools-18181b?style=flat-square)
![Runtime](https://img.shields.io/badge/.NET%2010-self--contained-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Browser](https://img.shields.io/badge/Playwright-Chromium-2EAD33?style=flat-square&logo=playwright&logoColor=white)

[![Download for Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64%20(.exe)-0A84D8?style=for-the-badge&logo=data:image/svg%2bxml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI%2BPHBhdGggZmlsbD0iI2ZmZiIgZD0iTTMgM2g4LjV2OC41SDN6TTEyLjUgM0gyMXY4LjVoLTguNXpNMyAxMi41aDguNVYyMUgzek0xMi41IDEyLjVIMjFWMjFoLTguNXoiLz48L3N2Zz4%3D)](https://github.com/Dattrong0512/casesnap-mcp/releases/latest)

![CaseSnap MCP Pipeline view showing AUTH-123 test results](docs/media/pipeline.png)

**[Install](#install) · [Features](#features) · [Architecture](#architecture) · [Evidence](#evidence) · [MCP Flow](docs/mcp-flow.md) · [Setup](docs/setup.md)**

<kbd>Claude Code</kbd> &nbsp;
<kbd>Codex</kbd> &nbsp;
<kbd>Gemini CLI</kbd> &nbsp;
<kbd>Cursor</kbd> &nbsp;
<kbd>VS Code</kbd> &nbsp;
<kbd>Antigravity</kbd>

</div>

## Install

1. Download and run `casesnap-mcp-desktop-1.1.0-win-x64.exe` (or backend-only `casesnap-mcp-setup.exe`) from [the latest release](https://github.com/Dattrong0512/casesnap-mcp/releases/latest). *(Unsigned build; SmartScreen may warn.)*
2. With your app running locally, send this prompt to your AI agent:

> Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173, create the test cases, and collect evidence.

Your agent runs the tests and returns a local link like `http://127.0.0.1:5278/runs/AUTH-123/R001`.

## Features

- **Two screens.** Track live progress on **Pipeline**, then review screenshots, videos, traces, and logs on **Evidence**.
- **Desktop & system tray.** Open the React dashboard inside Electron; closing the window keeps the MCP host running in the tray.
- **Clear agent split.** Your agent runs unit tests (`Agent reported`). CaseSnap MCP executes Playwright browser steps and records real evidence.
- **Live Reproduce.** Re-run any browser case in a visible window with Pause/Resume/Stop while keeping original results intact.
- **Saved login profiles.** Save URL-scoped accounts and post-login notes for your agent.
- **Coverage diff.** Inspect line-level diffs and hover any line to see which tests hit it.
- **Offline exports.** Export runs or failed cases as HTML reports or ZIP bundles.

## Architecture

![CaseSnap MCP architecture and agent hook flow from Electron desktop down through .NET 10 backend, MCP instructions, AI agents, Playwright, and DPAPI storage](docs/media/architecture.png)

## Evidence

| Evidence & Failure Detail (`E03`) | Coverage Diff (sample `update_coverage` payload) |
|---|---|
| ![CaseSnap MCP Evidence view for failed case E03 with screenshot, video, and trace](docs/media/evidence-e03.png) | ![CaseSnap MCP Coverage diff inspector with hover attribution tooltip](docs/media/coverage-diff.png) |

## Privacy & Security

- **Loopback only.** Listens only on `127.0.0.1` with `Host`, `Origin`, and `Sec-Fetch-Site` checks.
- **Separated auth.** `stdio` uses a private Bearer token; the web UI uses a one-time `/pair` cookie.
- **No source indexing.** Stores only runs, evidence, and sanitized DOM context in local SQLite.
- **Protected secrets.** Saved passwords use Windows DPAPI; logs and default exports redact secrets.

## More

[Setup](docs/setup.md) · [MCP Flow](docs/mcp-flow.md)
