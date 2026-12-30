# Development & Test Commands

Always use an isolated `CaseSnap__DataDirectory` and `CaseSnap__Port` during development so tests never touch your user data directory or registered AI clients.

## Run Locally (Isolated)

Use the .NET 10 SDK and Node.js 22. From the repository root, build the UI before starting the server.

```powershell
$env:CaseSnap__DataDirectory = Join-Path $env:TEMP "casesnap-dev-data"
npm --prefix frontend ci
npm --prefix frontend run build
$env:CaseSnap__Port = "5288"
dotnet run --project backend/CaseSnap.Server -- host
```

Check the host from a second terminal using the same data directory.

```powershell
$env:CaseSnap__DataDirectory = Join-Path $env:TEMP "casesnap-dev-data"
dotnet run --project backend/CaseSnap.Server -- status
```

Start Electron from that second terminal.

```powershell
npm --prefix desktop ci
npm --prefix desktop run typecheck
npm --prefix desktop start
```

## Test Suites

Run the tests in another terminal with the same environment variables.

```powershell
npm --prefix tests/ui ci
Push-Location tests/ui
npx playwright install chromium
Pop-Location

# .NET server tests
dotnet test CaseSnap.sln

# Packaging contract, manifest, and installer tests
dotnet test tests/packaging/CaseSnap.Packaging.Tests.csproj

# Desktop shell & fixture acceptance tests
node --test tests/acceptance/desktop-shell.test.mjs
node --test tests/acceptance/fixture.test.mjs
python -m unittest discover -s fixtures/auth123-app/tests -t fixtures/auth123-app -v

# Black-box AUTH-123 MCP stdio E2E (against a built CaseSnap.Server.exe)
node scripts/accept-auth123.mjs --exe "C:\abs\path\to\CaseSnap.Server.exe"
# Or via node:test:
$env:CASESNAP_EXE = "C:\abs\path\to\CaseSnap.Server.exe"
node --test tests/acceptance/auth123.e2e.test.mjs

# UI Playwright tests (excludes @live-smoke) and live smoke
npm --prefix tests/ui test
$env:CASESNAP_PAIR_URL = dotnet run --no-build --project backend/CaseSnap.Server -- pair
npm --prefix tests/ui run smoke
dotnet run --project backend/CaseSnap.Server -- stop
```

See [`tests/acceptance/README.md`](../tests/acceptance/README.md) for full AUTH-123 acceptance expectations.

## Packaging & Signing

Local builds and Windows desktop packages are unsigned. Release packaging, signing, and update manifests are documented in [`packaging/README.md`](../packaging/README.md) and [`packaging/update/README.md`](../packaging/update/README.md).
