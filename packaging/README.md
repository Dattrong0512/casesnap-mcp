# CaseSnap MCP Packaging & Release Guide

Builds self-contained `.NET 10` distributions for Windows x64, macOS arm64, macOS x64 (Intel), and Linux x64, including `wwwroot/`, Playwright driver assets, and native libraries.

## Release Assets

| Platform | Asset Name | Default Stable Install Path |
|---|---|---|
| Windows x64 (Installer) | `casesnap-mcp-setup.exe` | `%LOCALAPPDATA%\casesnap-mcp\app\CaseSnap.Server.exe` |
| Windows x64 (Portable) | `casesnap-mcp-win-x64.zip` | User-chosen extract folder |
| macOS Apple Silicon | `casesnap-mcp-arm64.dmg` | `/Applications/CaseSnap MCP.app/Contents/MacOS/CaseSnap.Server` |
| macOS Intel (`osx-x64`) | `casesnap-mcp-x64.dmg` | `/Applications/CaseSnap MCP.app/Contents/MacOS/CaseSnap.Server` |
| Linux x64 | `casesnap-mcp-linux-x64.tar.gz` | `~/.local/lib/casesnap-mcp/CaseSnap.Server` (`~/.local/bin/casesnap-mcp`) |

All installers invoke `CaseSnap.Server[.exe] setup` after install and `CaseSnap.Server[.exe] uninstall` on uninstall while preserving user data by default.

## Local Build Commands

### Windows x64

```powershell
# Auto mode: uses Inno Setup (ISCC.exe) if installed or under artifacts/tools/innosetup,
# otherwise builds the self-contained per-user .NET 10 bootstrapper setup.exe.
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-windows.ps1 -Version 1.0.0

# Optional: provision portable Inno Setup into artifacts/tools/innosetup (no admin/system changes):
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-windows.ps1 -Version 1.0.0 -ProvisionInnoSetup

# Optional: force Inno Setup or .NET bootstrapper explicitly:
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-windows.ps1 -Version 1.0.0 -InstallerEngine bootstrapper
```

Outputs in `artifacts/dist/`:
- `casesnap-mcp-win-x64.zip`
- `casesnap-mcp-setup.exe` (works on double-click; supports `--install-dir`, `--data-dir`, `--repair`, `--uninstall`, `--silent`, `--no-setup`, `--setup-args`)

Optional Authenticode signing: set `WINDOWS_SIGN_CERT_PATH` and `WINDOWS_SIGN_CERT_PASSWORD`.

### Linux x64 (Ubuntu 24.04 reference)

```bash
./scripts/package-linux.sh --version 1.0.0
```

Produces `artifacts/dist/casesnap-mcp-linux-x64.tar.gz` containing `app/`, `install.sh`, `uninstall.sh`, and `check-deps.sh` with executable bits preserved. `check-deps.sh` checks Chromium shared libraries without silently calling `sudo`.

### macOS Apple Silicon & Intel

```bash
# Apple Silicon
./scripts/package-macos.sh --arch arm64 --version 1.0.0

# Intel (requires verified native x86_64 libonnxruntime.dylib when ONNX Runtime NuGet omits osx-x64)
CASESNAP_OSX_X64_ONNXRUNTIME_LIB=/path/to/x86_64/libonnxruntime.dylib \
  ./scripts/package-macos.sh --arch x64 --version 1.0.0
```

`package-macos.sh` verifies Mach-O architecture (`arm64` vs `x86_64`) via `lipo`/`file` on `CaseSnap.Server`, `libonnxruntime.dylib`, `libe_sqlite3.dylib`, and Playwright Node driver, signs/notarizes/staples when `MACOS_CODESIGN_IDENTITY` and notary credentials are configured, creates the DMG, copies out the `.app`, detaches the DMG, and verifies launcher integrity.

## Isolated Smoke Tests

Never modifies real user config, registry, autostart, or `%LOCALAPPDATA%` / `~/Library` / `~/.local`.

```powershell
# Windows isolated smoke test (temp install dir, temp CaseSnap__DataDirectory, ephemeral port)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/smoke-package.ps1 `
  -SetupExe artifacts/dist/casesnap-mcp-setup.exe `
  -PortableZip artifacts/dist/casesnap-mcp-win-x64.zip `
  -AttestationOut artifacts/dist/smoke-windows-x64.json
```

```bash
# Linux or macOS isolated smoke test
./scripts/smoke-package.sh --artifact artifacts/dist/casesnap-mcp-linux-x64.tar.gz --attestation-out artifacts/dist/smoke-linux-x64.json
./scripts/smoke-package.sh --artifact artifacts/dist/casesnap-mcp-arm64.dmg --attestation-out artifacts/dist/smoke-macos-arm64.json
./scripts/smoke-package.sh --artifact artifacts/dist/casesnap-mcp-x64.dmg --expected-arch x86_64 --attestation-out artifacts/dist/smoke-macos-x64.json
```

## Release Manifest, Checksums & RSA Signing

Update agent contract:
- `update-manifest.json`: `{"version":"1.0.0","assets":[{"os":"windows|macos|linux","arch":"x64|arm64","name":"...","sha256":"..."}]}`
- `update-manifest.sig`: Base64-encoded RSA SHA-256 PKCS#1 v1.5 signature over exact UTF-8 bytes of `update-manifest.json`
- `SHA256SUMS`: Lowercase SHA-256 checksums for all release assets
- `build-manifest.json`: Commit SHA, .NET/Playwright/ONNX versions, and asset checksums

```powershell
# Generate and sign (use ephemeral key locally; CI injects UPDATE_MANIFEST_SIGNING_KEY_PEM)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release-manifest.ps1 `
  -DistDir artifacts/dist `
  -Version 1.0.0 `
  -CommitSha <git-sha> `
  -PrivateKeyPath <private.pem> `
  -PublicKeyPath <public.pem> `
  -RequireAllTargets

# Verify hashes, manifest schema, and RSA signature
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package-release-manifest.ps1 `
  -DistDir artifacts/dist `
  -PublicKeyPath <public.pem> `
  -Verify `
  -RequireAllTargets
```

## Packaging Test Suite

```powershell
dotnet test tests/packaging/CaseSnap.Packaging.Tests.csproj
```

## CI Release Gates (`.github/workflows/release.yml`)

1. `test`: Runs server and packaging tests on the exact commit SHA.
2. Parallel packaging + signing + isolated smoke tests for Windows x64, Linux x64, macOS arm64, and macOS x64 (Intel native runtime verified).
3. `draft-release`: Verifies all 5 assets + smoke attestations match `${{ github.sha }}`, generates `SHA256SUMS`, `update-manifest.json`, `update-manifest.sig`, and `build-manifest.json`, verifies signatures, and creates a **Draft** GitHub Release.
4. `publish-release`: Requires the protected `release-publish` environment approval, re-verifies checksums/signature, publishes the draft release, and re-downloads public assets to verify published SHA-256 checksums.
