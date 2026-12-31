# Windows setup

1. Run `casesnap-mcp-desktop-*-win-x64.exe` from [Releases](https://github.com/Dattrong0512/casesnap-mcp/releases/latest). Windows SmartScreen may warn about unsigned builds.
2. Right-click the CaseSnap system tray icon, choose **Connect AI client**, select your client and confirm. Setup downloads Chromium and the E5 model if missing, registers the client and checks all 12 MCP tools. Starting at sign-in is optional.
3. Restart your AI client, start the app you want to test and send the [example prompt](../README.md#install). Select the ticket in **Pipeline** and inspect the results in **Evidence**.

## Accounts and evidence

Use **New project** or **Project URLs** in the sidebar. Add one URL per environment or portal. Open **Choose account** beside the URL and save an account name, username and password. Add more accounts for other roles. Notes are shared with the agent after login. Keep secrets out of notes.

The agent can call `search_context {}` to find the selected project and accounts. Windows protects passwords with DPAPI. Missing credentials are reported to the agent so you can add them in CaseSnap.

Use **Reproduce** to watch a failed browser case in Chromium. Its recording appears under the same case. The original verdict stays intact.

## FAQ

**Where did the window go?** Closing it keeps CaseSnap in the tray. Click the icon to reopen it. Right-click for **Host Status** or **Quit CaseSnap**.

**Why is my client missing or pending?** Install the client and make its CLI available on `PATH`. Check **Host Status**, reconnect and restart the client. For a name conflict, use `connect --clients <id> --name casesnap-mcp-local`.

**What if pairing expires?** Restart CaseSnap or run `pair` for a fresh single-use link. If port 5278 is busy, the host picks another loopback port.

**Can I work offline?** Without the E5 model, search uses SQLite keywords. Run `repair` online to restore missing components.

**How do I back up or remove CaseSnap?** Stop the host and back up `%LOCALAPPDATA%\casesnap-mcp\`, including the database, profiles, evidence and exports. Run `uninstall` on the server to remove managed client entries and autostart. Then remove the desktop app from Windows **Installed apps**. History is kept by default. Only use `uninstall --delete-data` to permanently erase local data.

## Client configuration

Setup backs up existing configurations under `backups/` before editing. Select only the clients you want to connect.

| Client | ID | Windows configuration |
|---|---|---|
| Claude Code | `claude` | `~/.claude.json` |
| Codex | `codex` | `~/.codex/config.toml` or `$CODEX_HOME/config.toml` |
| Gemini CLI | `gemini` | `~/.gemini/settings.json` |
| Cursor | `cursor` | `~/.cursor/mcp.json` |
| VS Code | `vscode` | `%APPDATA%\Code\User\mcp.json` |
| Antigravity | `agy` | `~/.gemini/antigravity-cli/mcp_config.json` or the existing config under `~/.gemini/config/` or `~/.gemini/antigravity/` |

## Optional CLI

The desktop app bundles `resources\backend\CaseSnap.Server.exe`. The standalone Windows installer uses `%LOCALAPPDATA%\casesnap-mcp\app\CaseSnap.Server.exe`.

| Task | Commands and options |
|---|---|
| Control the host | `host [--detached]`, `stdio`, `pair`, `status`, `stop` |
| Install or maintain | `setup`, `connect`, `repair`, `doctor [--json]`, `uninstall [--delete-data]` |
| Select clients | `--clients codex,cursor`, `--clients all`, `--clients none`, `--name <name>` |
| Configure setup | `--yes`, `--no-open`, `--terminal`, `--skip-model`, `--autostart`, `--no-autostart`, `--data-dir <path>` |
| Override defaults | `CaseSnap__DataDirectory`, `CaseSnap__Port`, `PLAYWRIGHT_BROWSERS_PATH` |

See [packaging](../packaging/README.md) for Linux and macOS server builds and [MCP flow](mcp-flow.md) for agent examples.
