# AUTH-123 Acceptance Suite

Black-box acceptance suite for CaseSnap v1 implementing Section 9 (`AUTH-123`) with zero external Node or Python dependencies.

## Layout

- `fixtures/auth123-app/server.mjs` — Local HTTP demo app with `/login` (`guest`), `/users` (`admin`), `/orders` (`guest` control), and `/dashboard`. Supports `rev-buggy-1` (locked account enters `/dashboard` on valid password, causing `E03` to fail) and `rev-fixed-2` (locked account stays on `/login`).
- `fixtures/auth123-app/lockout_policy.py` and `fixtures/auth123-app/tests/test_lockout.py` — Real external Python `unittest` suite for `U01`, `U02`, and `U03`.
- `scripts/accept-auth123.mjs` — Black-box MCP `stdio` acceptance runner against a supplied absolute `CaseSnap.Server` executable path.
- `tests/acceptance/fixture.test.mjs` — Independent verification of the fixture server (buggy + fixed modes) and Python `unittest` suite.
- `tests/acceptance/auth123.e2e.test.mjs` — Executable `node:test` wrapper around `scripts/accept-auth123.mjs`.

## Run Fixture & External Unit Tests

```powershell
node --test tests/acceptance/fixture.test.mjs
```

Run the external Python unit tests directly:

```powershell
python -m unittest discover -s fixtures/auth123-app/tests -t fixtures/auth123-app -v
```

Run the fixture server manually (optional):

```powershell
node fixtures/auth123-app/server.mjs --port 5173 --mode buggy
node fixtures/auth123-app/server.mjs --port 5173 --mode fixed
```

## Run Full Black-Box MCP E2E Acceptance

Provide the absolute path to the built `CaseSnap.Server` executable via `--exe` or `CASESNAP_EXE`:

```powershell
# Direct runner (prints Run 1/2 report links, export paths, and preserved temp data dir)
node scripts/accept-auth123.mjs --exe "C:\abs\path\to\CaseSnap.Server.exe"

# Via node:test
$env:CASESNAP_EXE = "C:\abs\path\to\CaseSnap.Server.exe"
node --test tests/acceptance/auth123.e2e.test.mjs
```

What the E2E suite verifies:
1. Spawns `<exe> stdio` with an isolated temp `CaseSnap__DataDirectory` and free loopback `CaseSnap__Port`.
2. Exercises all 12 MCP tools over newline-delimited JSON-RPC with unique `requestId` on every write.
3. Registers `/login` (`guest`), `/users` (`admin`), `/orders` (`guest`), runs `sync_pages` (polling async job if needed), and verifies `search_context` (model optional: semantic or keyword).
4. Runs `rev-buggy-1` with structured `BrowserStep` definitions and real external Python `unittest` execution (`Running` -> `add_evidence` log -> final `Passed`). Asserts `7/7`, `6` pass, `1` fail (`E03`), `2/3` AC passed, screenshots on all browser cases, plus `trace` and `video` on `E03`.
5. Switches the fixture to `rev-fixed-2` on the same port and runs Run 2. Asserts `7/7`, `7` pass, `0` fail, `3/3` AC passed, screenshots on all browser cases, and logs on all unit cases.
6. Exports offline HTML and ZIP reports and verifies `index.html`, `manifest.json`, `results.json`, and embedded artifacts.
7. Confirms Run 1 history and `E03` evidence remain preserved after Run 2.
8. Stops the isolated host via `<exe> stop` and keeps the temp `CaseSnap__DataDirectory` on disk for manual UI inspection.
