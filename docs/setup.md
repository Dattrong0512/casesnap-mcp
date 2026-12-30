# Setup, Data, Repair, Uninstall & Troubleshooting

This guide matches the CLI commands and paths implemented in `Launcher.cs`, `Setup.cs`, `SetupClients.cs`, `SetupAutostart.cs`, `SetupUi.cs`, and `HostRuntime.cs`.

## Platform Availability & Install Paths

| Platform | Package (when published) | Stable Install Path | Default Data Directory |
|---|---|---|---|
| Windows x64 | `casesnap-mcp-setup.exe` | `%LOCALAPPDATA%\casesnap-mcp\app\CaseSnap.Server.exe` | `%LOCALAPPDATA%\casesnap-mcp\` |
| Linux x64 *(conditional on available build)* | `casesnap-mcp-linux-x64.tar.gz` | `~/.local/lib/casesnap-mcp/CaseSnap.Server` (symlink `~/.local/bin/casesnap-mcp`) | `${XDG_DATA_HOME:-~/.local/share}/casesnap-mcp/` |
| macOS Apple Silicon (`osx-arm64`) *(conditional on available build)* | `casesnap-mcp-arm64.dmg` | `/Applications/CaseSnap MCP.app/Contents/MacOS/CaseSnap.Server` | `~/Library/Application Support/casesnap-mcp/` |
| macOS Intel (`osx-x64`) *(conditional on available build + native `x86_64` ONNX Runtime verification)* | `casesnap-mcp-x64.dmg` | `/Applications/CaseSnap MCP.app/Contents/MacOS/CaseSnap.Server` | `~/Library/Application Support/casesnap-mcp/` |

Local development builds are unsigned. Code signing, notarization, and signed update manifests apply only when a release is produced by a signed release pipeline.

## CLI Commands

The same binary (`CaseSnap.Server.exe` on Windows, `CaseSnap.Server` / `casesnap-mcp` on Unix) handles both launcher and setup commands:

### Host & Launcher (`Launcher.cs`)

| Command | Behavior |
|---|---|
| `host [--detached]` | Starts the single-instance loopback host (exits `0` immediately if a verified host is already running for the active data directory). |
| `stdio` | Runs the MCP JSON-RPC `stdio` bridge. Auto-starts the detached host if stopped, forwards requests to loopback `/mcp`, and keeps `stdout` strictly for MCP JSON-RPC frames. |
| `pair` | Requests a single-use 5-minute pairing URL (`http://127.0.0.1:<port>/pair?code=...`) from the running host and prints it to `stdout`. |
| `status` | Checks the verified host via HMAC identity proof and prints JSON (`running`, `baseUrl`, `mcpUrl`, `port`, `pid`, `dataDirectory`). Exits `0` when running, `1` otherwise. |
| `stop` | Gracefully stops the running host for the active data directory. |

### Setup & Maintenance (`Setup.cs`)

| Command | Behavior |
|---|---|
| `setup` | Full Install & Connect: verifies data directory, installs/reuses Chromium and E5 model, configures autostart, starts host, runs 12-tool `stdio` smoke check, registers selected clients, and opens a browser pairing link (unless `--no-open`). |
| `connect` | Connects selected clients and runs the `stdio` smoke check without reinstalling Chromium/model or changing autostart. |
| `repair` | Re-runs full setup checks, repairs CaseSnap-managed client entries, installs missing Chromium/model assets, and preserves your saved autostart preference unless overridden. |
| `doctor [--json]` | Inspects OS/arch, binary, data writability, free disk space, Chromium cache, E5 model, autostart, host reachability, 12-tool `stdio` smoke check, and all client configs. |
| `uninstall` | Removes autostart, stops the host, removes only CaseSnap-managed client entries (with backups), and **preserves** your data directory by default. |

Common setup flags:

- `--unattended` / `--yes` / `-y` — run non-interactively
- `--terminal` — force interactive terminal prompts instead of the local browser setup UI
- `--clients <ids|all|none>` — comma-separated client IDs (`claude`, `codex`, `gemini`, `cursor`, `vscode`, `agy`), `all`, or `none`
- `--autostart` / `--no-autostart` — explicitly enable or disable sign-in autostart
- `--skip-model` — skip downloading `intfloat/multilingual-e5-small` (falls back to keyword-only search)
- `--no-open` — do not open the browser pairing URL when finished
- `--name <serverName>` — custom MCP server alias (default `casesnap-mcp`, useful when resolving a name conflict)
- `--data-dir <path>` — override data directory for the command
- `--delete-data` / `--purge` — with `uninstall`, permanently delete the data directory (including runs and evidence)

## Supported AI Clients & Exact Config Locations

Setup backs up each existing config file to `<DataDirectory>/backups/` before editing, never modifies unselected clients, and never overwrites an entry owned by another server.

| Client ID | Client | Registration Mechanism | User Config Path |
|---|---|---|---|
| `claude` | Claude Code | `claude mcp add --scope user <name> -- <binary> stdio` | `~/.claude.json` (`mcpServers`) |
| `codex` | Codex CLI | `codex mcp add <name> -- <binary> stdio` | `~/.codex/config.toml` (`[mcp_servers.<name>]`) |
| `gemini` | Gemini CLI | `gemini mcp add --scope user <name> <binary> stdio` | `~/.gemini/settings.json` (`mcpServers`) |
| `cursor` | Cursor | Atomic JSON merge | `~/.cursor/mcp.json` (`mcpServers`) |
| `vscode` | VS Code | `code --add-mcp <json>` (falls back to atomic JSON merge) | Windows: `%APPDATA%\Code\User\mcp.json`<br>macOS: `~/Library/Application Support/Code/User/mcp.json`<br>Linux: `${XDG_CONFIG_HOME:-~/.config}/Code/User/mcp.json` (`servers`) |
| `agy` | Antigravity (`agy`) | `agy mcp add <name> <binary> stdio` | `~/.gemini/antigravity-cli/mcp_config.json` (or `~/.gemini/antigravity/mcp_config.json`, `mcpServers`) |

## Sign-In Autostart Mechanisms

| Platform | Mechanism | Registered Target |
|---|---|---|
| Windows | Current-user Registry `Run` key (`CaseSnapMcp`) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` -> `"<binary>" host --detached` |
| macOS | Per-user LaunchAgent (`launchctl bootstrap gui/<uid>`) | `~/Library/LaunchAgents/io.casesnap.mcp.plist` |
| Linux (desktop) | XDG Autostart (`Terminal=false`) | `${XDG_CONFIG_HOME:-~/.config}/autostart/casesnap-mcp.desktop` |
| Linux (headless) | `systemd --user` service | `${XDG_CONFIG_HOME:-~/.config}/systemd/user/casesnap-mcp.service` |

## Status Distinction

Setup and `doctor` report separate statuses instead of collapsing them into a generic "OK":

- **Client statuses (`ClientStatus`)**
  - `NotInstalled` — client binary/config not detected.
  - `Detected` — installed, not yet registered for CaseSnap MCP.
  - `Registered` — entry written/verified and the `stdio` launcher passed its 12-tool handshake.
  - `Connected` — reserved for a client confirmed calling a CaseSnap MCP tool.
  - `Pending` — entry written, but launcher smoke check failed or the host requires restart/approval.
  - `Conflict` — existing `<serverName>` points to a different server; left untouched.
  - `Skipped` — installed client was not selected (or modified entry preserved during uninstall).
  - `Removed` — CaseSnap-managed entry removed during uninstall.
  - `Failed` — malformed config JSON, missing CLI on `PATH`, or non-zero CLI exit.
- **Autostart statuses**
  - `Enabled` — sign-in registration succeeded.
  - `Pending` — manifest written, awaiting OS approval (for example macOS **System Settings -> Login Items**) or `systemd --user` activation.
  - `Disabled` — autostart is turned off or removed.
  - `Failed` — OS blocked registration (reported honestly even if the current host is running).
- **Component statuses (Chromium / E5 model)**: `Cached`, `Installed`, `Missing`, `Skipped`, `Failed`.

## Data Directory & Environment Overrides

Override runtime paths/ports via environment variables:

- `CaseSnap__DataDirectory` — absolute path for all state, SQLite, models, runtime files, and evidence.
- `CaseSnap__Port` — preferred loopback port (default `5278`; `0` picks any free loopback port; if the preferred port is occupied, the host automatically falls back to a free loopback port).
- `PLAYWRIGHT_BROWSERS_PATH` — custom Playwright browser cache directory (defaults: `%LOCALAPPDATA%\ms-playwright` on Windows, `~/Library/Caches/ms-playwright` on macOS, `${XDG_CACHE_HOME:-~/.cache}/ms-playwright` on Linux).

Inside `<DataDirectory>`:

| Relative Path | Contents |
|---|---|
| `casesnap-mcp.db` | SQLite database for projects, pages, DOM components, FTS5/vector context index, runs, attempts, and artifact metadata. |
| `setup-state.json` | Saved setup choices (binary path, server name, autostart preference, registered client IDs). |
| `runtime/host.json` | Verified loopback host metadata (`baseUrl`, `mcpUrl`, `port`, `pid`, per-instance tokens). |
| `runtime/host.lock`, `runtime/startup.lock` | Single-instance host and startup coordination locks. |
| `runtime/sessions.json` | Hashed persistent local browser sessions (90-day TTL). |
| `runtime/host.log` | Detached host log file. |
| `models/` | Pinned `intfloat/multilingual-e5-small` (`614241f622f53c4eeff9890bdc4f31cfecc418b3`) ONNX model, tokenizer, config, and `metadata.json`. |
| `backups/` | Timestamped copies of client config files taken before any edit. |
| `projects/<projectId>/runs/<runId>/...` | Browser screenshots, traces, videos, diagnostics, and agent-uploaded unit logs/reports. |
| `exports/` | Generated offline HTML and ZIP reports. |

## Repair & Uninstall

```powershell
# Re-detect clients, repair managed entries, and fetch missing Chromium/model assets
& "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" repair

# Uninstall autostart + managed client entries while KEEPING run history and evidence
& "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" uninstall

# Uninstall AND permanently delete all local data, runs, and evidence
& "$env:LOCALAPPDATA\casesnap-mcp\app\CaseSnap.Server.exe" uninstall --delete-data
```

On Windows, using Add/Remove Programs (`Uninstall CaseSnap MCP`) invokes `CaseSnap.Server.exe uninstall` automatically and preserves `%LOCALAPPDATA%\casesnap-mcp\` data.

## Troubleshooting

- **Web UI returns `401` / "Pair this browser to open CaseSnap":** Your browser lacks the `casesnap_session` cookie or a pairing link expired (links are single-use and expire after 5 minutes). Run `CaseSnap.Server.exe pair` and open the printed `http://127.0.0.1:<port>/pair?code=...` URL in your browser.
- **Client shows `Conflict`:** Another MCP server is already registered under `casesnap-mcp`. CaseSnap will not overwrite it. Re-run with an alias: `CaseSnap.Server.exe connect --clients <id> --name casesnap-mcp-local`.
- **Client shows `Failed` (malformed JSON or missing CLI):** Check the config path reported by `doctor`. Fix any JSON syntax error or ensure the client CLI (`claude`, `codex`, `gemini`, `code`, `agy`) is on `PATH`, then run `repair`.
- **Client shows `Pending`:** Run `CaseSnap.Server.exe doctor` to inspect `Stdio Smoke`. If smoke passed, restart or reload the AI client so it picks up the new MCP entry.
- **Port `5278` is already in use:** CaseSnap automatically binds a free loopback port and writes the active URL to `runtime/host.json`. Run `CaseSnap.Server.exe status` to see the active `baseUrl`, or set `CaseSnap__Port`.
- **Playwright Chromium missing or Linux shared libraries missing:** Run `CaseSnap.Server.exe repair`. On Linux, `doctor` and `packaging/linux/check-deps.sh` report missing libraries via `ldd`; install the reported packages manually (CaseSnap never elevates privileges automatically).
- **E5 model missing or offline:** `search_context` automatically runs in `keyword-only` mode using SQLite FTS5 and reports its mode honestly without claiming semantic search. Run `CaseSnap.Server.exe repair` when online to download and checksum-verify the pinned model.
- **Autostart shows `Pending` or `Failed`:**
  - Windows: Group Policy or endpoint protection blocked `HKCU\...\Run`.
  - macOS: Approve CaseSnap in **System Settings -> Login Items**.
  - Linux headless without `systemd --user`: autostart is unavailable; the host will still start on demand whenever an AI client launches `stdio`.
