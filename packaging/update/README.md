# CaseSnap MCP — Release & Update Packaging Requirements

This document defines the release trust root, signed manifest contract, host CLI lifecycle hooks, and publish gates required for `casesnap-mcp` in-app updates.

## 1. Trust Root (Embedded at Build Time)

Updates fail closed and never trust remote keys, unsigned manifests, or dummy keys.

- Set the MSBuild properties `CaseSnapUpdateRepository` (owner/repository) and `CaseSnapUpdatePublicKeyPem` (public PEM contents) in the release build environment.
- The build embeds both values as assembly metadata. Builds without a configured repository and valid RSA key skip update requests.
- Keep the private signing key offline. Distribute a new public key in a trusted build before rotating the signing key.
- **Minimum Key Strength**: RSA >= 2048 bits (`UpdateTrust.CreateTrustedPublicRsa` rejects empty, malformed, or < 2048-bit keys).

## 2. Required GitHub Release Assets

Every published stable release tag (`vMAJOR.MINOR.PATCH`, non-draft, non-prerelease) must attach:

| Platform | `os` | `arch` | Asset File Name |
|---|---|---|---|
| Windows x64 | `windows` | `x64` | `casesnap-mcp-setup.exe` |
| macOS Apple Silicon | `macos` | `arm64` | `casesnap-mcp-arm64.dmg` |
| macOS Intel | `macos` | `x64` | `casesnap-mcp-x64.dmg` |
| Linux x64 | `linux` | `x64` | `casesnap-mcp-linux-x64.tar.gz` |
| Checksums | — | — | `SHA256SUMS` |
| Signed Manifest | — | — | `update-manifest.json` |
| Detached Signature | — | — | `update-manifest.sig` |

## 3. Signed Manifest Contract

### `update-manifest.json`

UTF-8 JSON (exact byte stream signed by the release private key):

```json
{
  "version": "1.1.0",
  "assets": [
    {
      "os": "windows",
      "arch": "x64",
      "name": "casesnap-mcp-setup.exe",
      "sha256": "64-lowercase-hex-chars"
    },
    {
      "os": "macos",
      "arch": "arm64",
      "name": "casesnap-mcp-arm64.dmg",
      "sha256": "64-lowercase-hex-chars"
    },
    {
      "os": "macos",
      "arch": "x64",
      "name": "casesnap-mcp-x64.dmg",
      "sha256": "64-lowercase-hex-chars"
    },
    {
      "os": "linux",
      "arch": "x64",
      "name": "casesnap-mcp-linux-x64.tar.gz",
      "sha256": "64-lowercase-hex-chars"
    }
  ]
}
```

### `update-manifest.sig`

Standard Base64 encoding of an RSA PKCS#1 v1.5 SHA-256 signature (`RSASignaturePadding.Pkcs1` + `SHA-256`) over the exact raw bytes of `update-manifest.json`.

### Signing & Verification Commands (Offline Release Pipeline)

```bash
# Sign with offline/HSM private key (never stored in repo)
openssl dgst -sha256 -sign /secure/path/release-private-key.pem update-manifest.json | base64 -w 0 > update-manifest.sig

# Verify against the public key used for this build
base64 -d update-manifest.sig > update-manifest.sig.bin
openssl dgst -sha256 -verify /secure/path/release-public-key.pem -signature update-manifest.sig.bin update-manifest.json
rm -f update-manifest.sig.bin
```

## 4. Verification Rules (Fail Closed)

Before staging or applying any update, `UpdateVerification` enforces all of the following:

1. Release must be non-draft, non-prerelease, and strictly newer SemVer (`MAJOR.MINOR.PATCH`) than the running version.
2. `update-manifest.sig` must verify cleanly against the exact `update-manifest.json` bytes using the embedded official RSA public key (`SHA256`, `PKCS#1 v1.5`).
3. Manifest `version` must match the release tag version and be strictly newer and stable.
4. Manifest must contain a compatible asset matching current `(os, arch)`.
5. Asset `name` must pass safe file-name validation (no path separators, `..`, or shell metacharacters).
6. Downloaded package (written atomically to isolated temp staging) must match the manifest `sha256` in constant time.
7. Manifests contain data only—no remote instructions, no arbitrary shell commands, no dynamic URLs outside the official release feed.

## 5. Host CLI Contract Used by Updates

The packaged binary (`CaseSnap.Server` / `CaseSnap.Server.exe`) supports:

- `CaseSnap.Server[.exe] host` — start the background loopback host
- `CaseSnap.Server[.exe] stop` — gracefully stop the running user host before binary swap
- `CaseSnap.Server[.exe] pair` — issue a local browser pairing session
- `CaseSnap.Server[.exe] status` — verify host readiness, port, and storage health
- `CaseSnap.Server[.exe] setup` — open Install & Connect / Repair without disturbing unrelated client configs

## 6. Safe Upgrade, Health Verification & Rollback

1. **Authenticated Local Confirmation Only**: `POST /api/update/apply` rejects unauthenticated, non-loopback, cross-origin, embedded MCP App, and MCP agent requests, and requires `{ "confirm": true }`.
2. **Single Cross-Tab Lock**: Only one upgrade can run at a time; concurrent apply requests are rejected cleanly.
3. **Activity Deferral & Cancellation**: If any run (`Planning`/`Running`), export, or evidence write is active, `apply` schedules a deferred install (`scheduled: true`) that can be cancelled via `POST /api/update/cancel` before switchover begins.
4. **Pre-Upgrade Backup**: Backs up `state.json`, `casesnap-mcp.db` (plus `-wal`/`-shm` if present), and current install files to `{DataDirectory}/updates/backups/{backupId}/`. Evidence under `projects/` and `exports/` is never deleted.
5. **Post-Upgrade Health Check**: After applying the verified package, verifies host `/health` / `status`, store/SQLite read-write integrity, and MCP `initialize` + `tools/list` (11 tools).
6. **Automatic Rollback**: On any installer, migration, health, or MCP check failure, restores both the previous installation files and the backed-up database/state while preserving all evidence files.

## 7. Release Publish Gate Checklist

- [ ] All 4 platform builds originate from the same git commit SHA and pass unit/integration tests.
- [ ] Smoke tests pass on each target (install, sign-in autostart, Chromium screenshot, `multilingual-e5-small` 384-dim embedding including macOS Intel `osx-x64`, MCP 11 tools, HTML/ZIP export).
- [ ] Draft GitHub Release contains all 4 assets, `SHA256SUMS`, `update-manifest.json`, and `update-manifest.sig`.
- [ ] Signature verifies with the embedded public key and every asset hash matches `update-manifest.json` and `SHA256SUMS`.
- [ ] Abort publish if any asset, signature, or smoke test fails. Never overwrite assets under an already-published version tag; issue a new patch version instead.
