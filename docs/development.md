# Development & Test Commands

Use isolated temporary `CaseSnap__DataDirectory` and loopback `CaseSnap__Port` values during development so local testing never modifies your user data directory or registered AI client configs.

## Run Server Locally (Isolated)

Requires the .NET 10 SDK.

```powershell
$env:CaseSnap__DataDirectory = Join-Path $env:TEMP "casesnap-dev-data"
$env:CaseSnap__Port = "5288"
dotnet run --project backend/CaseSnap.Server -- host
```

In a second terminal (with the same `CaseSnap__DataDirectory`), generate a browser pairing link or inspect status:

```powershell
$env:CaseSnap__DataDirectory = Join-Path $env:TEMP "casesnap-dev-data"
dotnet run --project backend/CaseSnap.Server -- status
dotnet run --project backend/CaseSnap.Server -- pair
dotnet run --project backend/CaseSnap.Server -- stop
```

## .NET Test Suites

```powershell
# Server unit, storage, security, MCP, browser, context, setup, and update tests
dotnet test CaseSnap.sln

# Packaging contract, manifest, and installer tests
dotnet test tests/packaging/CaseSnap.Packaging.Tests.csproj
```

## AUTH-123 Acceptance Suite

See [`tests/acceptance/README.md`](../tests/acceptance/README.md) for full details.

```powershell
# 1. Fixture server (buggy + fixed modes) and Python unittest verification
node --test tests/acceptance/fixture.test.mjs

# 2. External Python unit tests directly
python -m unittest discover -s fixtures/auth123-app/tests -t fixtures/auth123-app -v

# 3. Full black-box MCP stdio E2E acceptance against a built CaseSnap.Server executable
node scripts/accept-auth123.mjs --exe "C:\abs\path\to\CaseSnap.Server.exe"

# Or via node:test
$env:CASESNAP_EXE = "C:\abs\path\to\CaseSnap.Server.exe"
node --test tests/acceptance/auth123.e2e.test.mjs
```

The AUTH-123 E2E suite uses an isolated temp `CaseSnap__DataDirectory` and free loopback port, verifies all 12 MCP tools over `stdio`, confirms Run 1 (`rev-buggy-1`: `7/7`, `6` pass, `1` fail on `E03`, `2/3` AC, screenshots + failure trace/video) and Run 2 (`rev-fixed-2`: `7/7`, `7` pass, `3/3` AC), verifies offline HTML/ZIP exports, and checks that Run 1 history remains preserved.

## UI Playwright Tests

Configured in `tests/ui/package.json` (`tests/ui/playwright.config.mjs`):

```powershell
# Real-browser UI test suite (excludes @live-smoke)
npm --prefix tests/ui test

# Live smoke test against a running server
npm --prefix tests/ui run smoke
```

## Packaging & Signing Note

Local builds and packages produced on a developer workstation are unsigned. Release signing, macOS notarization, and signed `update-manifest.sig` generation are separate release-pipeline steps documented in [`packaging/update/README.md`](../packaging/update/README.md).
