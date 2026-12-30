param(
    [string]$Version = "1.1.0",
    [string]$StageDir = "",
    [string]$OutputDir = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($StageDir)) {
    $StageDir = Join-Path $RepoRoot "artifacts\stage\win-x64"
}
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot "artifacts\dist"
}
$StageDir = [System.IO.Path]::GetFullPath($StageDir)
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$DesktopDir = Join-Path $RepoRoot "desktop"
$ResourceDir = Join-Path $DesktopDir "resources\x64"

if (-not (Test-Path -LiteralPath (Join-Path $StageDir "CaseSnap.Server.exe"))) {
    throw "Backend stage missing CaseSnap.Server.exe at $StageDir. Run scripts/package-windows.ps1 first."
}
if (-not (Test-Path -LiteralPath (Join-Path $StageDir "wwwroot\index.html"))) {
    throw "Backend stage missing wwwroot\index.html at $StageDir. Build frontend/ first."
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
if (Test-Path -LiteralPath $ResourceDir) {
    Remove-Item -Recurse -Force -LiteralPath $ResourceDir
}
New-Item -ItemType Directory -Force -Path $ResourceDir | Out-Null
Copy-Item -Recurse -Force -Path (Join-Path $StageDir "*") -Destination $ResourceDir

Push-Location $DesktopDir
try {
    npm run typecheck
    if ($LASTEXITCODE -ne 0) { throw "desktop typecheck failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "desktop build failed" }
    npx electron-builder --win nsis --x64 --publish never "-c.extraMetadata.version=$Version"
    if ($LASTEXITCODE -ne 0) { throw "electron-builder failed" }
} finally {
    Pop-Location
}

$installer = Get-ChildItem (Join-Path $DesktopDir "out") -Filter "casesnap-mcp-desktop-*-win-x64.exe" |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $installer) {
    throw "electron-builder did not produce casesnap-mcp-desktop-*-win-x64.exe"
}

$dest = Join-Path $OutputDir $installer.Name
Copy-Item -Force -LiteralPath $installer.FullName -Destination $dest
Write-Host "Created Electron desktop installer: $dest"
