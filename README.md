<div align="center">

<img src="frontend/public/casesnap.png" alt="CaseSnap MCP logo" width="96" />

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

1. Download the Windows installer (`casesnap-mcp-desktop-*-win-x64.exe`) from [Releases](https://github.com/Dattrong0512/casesnap-mcp/releases) and run it. SmartScreen may warn about unsigned builds.
2. Right-click the CaseSnap icon in the system tray, choose **Connect AI client**, pick your client, and confirm setup.
3. Restart the client and start your app locally. Try this prompt with your ticket and URL.

> Use casesnap-mcp to test ticket AUTH-123 on http://localhost:5173, create the test cases, and collect evidence.

Select **AUTH-123** in the CaseSnap desktop app to follow the run in **Pipeline** and review the results in **Evidence**.

## Features

- **Two screens.** Track live progress on **Pipeline**, then review screenshots, videos, traces, and logs on **Evidence**.
- **System tray.** Close the window to keep CaseSnap running in the background. Click the tray icon to reopen it.
- **Test execution.** Your agent runs unit tests (`Agent reported`). CaseSnap MCP executes Playwright browser steps and records real evidence.
- **Live Reproduce.** Watch a failed browser case run again in Chromium. Pause, resume or stop without changing the original verdict.
- **Saved login profiles.** Save URL-scoped accounts and post-login notes for your agent.
- **Coverage diff.** Hover a line to see which tests covered it when the report includes per-test data.
- **Offline exports.** Export a run, failed cases, or a selection as an HTML report or ZIP bundle.

## Architecture

![CaseSnap MCP architecture and agent hook flow from Electron desktop down through .NET 10 backend, MCP instructions, AI agents, Playwright, and DPAPI storage](docs/media/architecture.png)

## Evidence

| Evidence & Failure Detail (`E03`) | Coverage Diff (sample `update_coverage` payload) |
|---|---|
| ![CaseSnap MCP Evidence view for failed case E03 with screenshot, video, and trace](docs/media/evidence-e03.png) | ![CaseSnap MCP Coverage diff inspector with hover attribution tooltip](docs/media/coverage-diff.png) |

## Privacy & Security

- **Loopback only.** Listens only on `127.0.0.1` with `Host`, `Origin`, and `Sec-Fetch-Site` checks.
- **Separated auth.** `stdio` uses a private Bearer token. The desktop app pairs with the local host on startup.
- **Local storage.** SQLite stores runs and sanitized DOM context. Evidence files stay on disk.
- **Protected secrets.** Windows DPAPI protects saved passwords. Review screenshots and recordings before sharing.

## More

[Setup](docs/setup.md) · [MCP Flow](docs/mcp-flow.md) · [Development](docs/development.md)
