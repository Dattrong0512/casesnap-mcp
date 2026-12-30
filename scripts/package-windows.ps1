param(
    [string]$Version = "1.0.0",
    [string]$Configuration = "Release",
    [string]$PublishDir = "",
    [string]$OutputDir = "",
    [ValidateSet("auto", "inno", "bootstrapper")]
    [string]$InstallerEngine = "bootstrapper",
    [string]$IsccPath = "",
    [switch]$ProvisionInnoSetup,
    [string]$SignCertPath = $env:WINDOWS_SIGN_CERT_PATH,
    [string]$SignCertPassword = $env:WINDOWS_SIGN_CERT_PASSWORD,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $RepoRoot "artifacts\dist"
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$StageDir = if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    Join-Path $RepoRoot "artifacts\stage\win-x64"
} else {
    [System.IO.Path]::GetFullPath($PublishDir)
}

function Invoke-Checked {
    param([string]$FilePath, [string[]]$Arguments)
    Write-Host ">> $FilePath"
    if ($Arguments -contains '/p') {
        # Some native tools echo invalid command lines, including PFX credentials.
        try { & $FilePath @Arguments *> $null }
        catch { throw "Command failed: $FilePath" }
    } else {
        & $FilePath @Arguments
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath"
    }
}

function Find-Iscc {
    param([string]$ExplicitPath)
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) { $candidates += $ExplicitPath }
    if (-not [string]::IsNullOrWhiteSpace($env:CASESNAP_ISCC_PATH)) { $candidates += $env:CASESNAP_ISCC_PATH }
    $candidates += (Join-Path $RepoRoot "artifacts\tools\innosetup\ISCC.exe")
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    $candidates += @(
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    )
    foreach ($c in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($c) -and (Test-Path -LiteralPath $c)) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    return $null
}

function Provision-PortableInnoSetup {
    $toolsDir = Join-Path $RepoRoot "artifacts\tools\innosetup"
    $iscc = Join-Path $toolsDir "ISCC.exe"
    if (Test-Path -LiteralPath $iscc) { return $iscc }

    New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null
    $installer = Join-Path $toolsDir "innosetup-download.exe"
    $url = "https://jrsoftware.org/download.php/is.exe"
    Write-Host "Provisioning portable Inno Setup into $toolsDir (no admin/system changes)..."
    Invoke-WebRequest -Uri $url -OutFile $installer -UseBasicParsing
    # /CURRENTUSER /NOICONS /SILENT extracts per-user into repo-local artifacts/tools/innosetup
    Invoke-Checked $installer @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/CURRENTUSER", "/NOICONS", "/MERGETASKS=!desktopicon,!assoc", "/DIR=$toolsDir")
    Remove-Item -Force -ErrorAction SilentlyContinue $installer
    if (-not (Test-Path -LiteralPath $iscc)) {
        throw "Portable Inno Setup provisioning did not produce $iscc"
    }
    return $iscc
}

function Assert-ValidWindowsStage {
    param([string]$Dir)
    $exe = Join-Path $Dir "CaseSnap.Server.exe"
    $indexHtml = Join-Path $Dir "wwwroot\index.html"
    if (-not (Test-Path -LiteralPath $exe)) {
        throw "Staged Windows payload is missing CaseSnap.Server.exe at $Dir"
    }
    if (-not (Test-Path -LiteralPath $indexHtml)) {
        throw "Staged Windows payload is missing wwwroot\index.html at $Dir"
    }

    $depsFile = Join-Path $Dir "CaseSnap.Server.deps.json"
    if (Test-Path -LiteralPath $depsFile) {
        $deps = Get-Content -Raw -LiteralPath $depsFile
        if ($deps -match "Microsoft\.Playwright") {
            $pwNode = Join-Path $Dir ".playwright\node\win32_x64"
            $pwPs1 = Join-Path $Dir "playwright.ps1"
            if (-not (Test-Path -LiteralPath $pwNode) -and -not (Test-Path -LiteralPath $pwPs1)) {
                throw "Microsoft.Playwright is referenced in deps.json, but Playwright driver files (.playwright\node\win32_x64 or playwright.ps1) are missing from $Dir"
            }
        }
        if ($deps -match "Microsoft\.ML\.OnnxRuntime") {
            $onnx = @(
                (Join-Path $Dir "onnxruntime.dll"),
                (Join-Path $Dir "runtimes\win-x64\native\onnxruntime.dll")
            ) | Where-Object { Test-Path -LiteralPath $_ }
            if (@($onnx).Count -eq 0) {
                throw "Microsoft.ML.OnnxRuntime is referenced in deps.json, but onnxruntime.dll is missing from $Dir"
            }
        }
        if ($deps -match "SQLitePCLRaw|Microsoft\.Data\.Sqlite") {
            $sqlite = @(
                (Join-Path $Dir "e_sqlite3.dll"),
                (Join-Path $Dir "runtimes\win-x64\native\e_sqlite3.dll")
            ) | Where-Object { Test-Path -LiteralPath $_ }
            if (@($sqlite).Count -eq 0) {
                throw "SQLite is referenced in deps.json, but e_sqlite3.dll is missing from $Dir"
            }
        }
    }
}

function Sign-WindowsBinary {
    param([string]$FilePath)
    if ([string]::IsNullOrWhiteSpace($SignCertPath)) { return }
    if (-not (Test-Path -LiteralPath $SignCertPath)) {
        throw "Signing certificate not found: $SignCertPath"
    }
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if (-not $signtool) {
        $kits = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
        if ($kits) { $signtool = $kits.FullName } else { throw "signtool.exe not found on PATH or Windows Kits." }
    } else {
        $signtool = $signtool.Source
    }
    $signArgs = @("sign", "/fd", "SHA256", "/tr", $TimestampUrl, "/td", "SHA256", "/f", $SignCertPath)
    if (-not [string]::IsNullOrWhiteSpace($SignCertPassword)) {
        $signArgs += @("/p", $SignCertPassword)
    }
    $signArgs += $FilePath
    Invoke-Checked $signtool $signArgs
}

# 1. Publish self-contained win-x64 unless a pre-staged PublishDir was provided
if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    if (Test-Path -LiteralPath $StageDir) {
        Remove-Item -Recurse -Force -LiteralPath $StageDir
    }
    New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
    $serverProj = Join-Path $RepoRoot "backend\CaseSnap.Server\CaseSnap.Server.csproj"
    Invoke-Checked "dotnet" @(
        "publish", $serverProj,
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "--disable-build-servers",
        "-p:Version=$Version",
        "-p:PublishTrimmed=false",
        "-o", $StageDir
    )
}

Assert-ValidWindowsStage -Dir $StageDir
Sign-WindowsBinary -FilePath (Join-Path $StageDir "CaseSnap.Server.exe")

# 2. Build Windows portable ZIP
$zipPath = Join-Path $OutputDir "casesnap-mcp-win-x64.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -Force -LiteralPath $zipPath }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Created portable ZIP: $zipPath"

# 3. Build per-user Windows setup.exe
$setupExe = Join-Path $OutputDir "casesnap-mcp-setup.exe"
if (Test-Path -LiteralPath $setupExe) { Remove-Item -Force -LiteralPath $setupExe }

$iscc = $null
if ($InstallerEngine -ne "bootstrapper") {
    $iscc = Find-Iscc -ExplicitPath $IsccPath
    if (-not $iscc -and $ProvisionInnoSetup) {
        $iscc = Provision-PortableInnoSetup
    }
}

if ($iscc -and $InstallerEngine -ne "bootstrapper") {
    Write-Host "Compiling Windows installer with Inno Setup: $iscc"
    $issPath = Join-Path $RepoRoot "packaging\windows\casesnap-mcp.iss"
    Invoke-Checked $iscc @(
        "/DAppVersion=$Version",
        "/DSourceDir=$StageDir",
        "/DOutputDir=$OutputDir",
        $issPath
    )
} elseif ($InstallerEngine -eq "inno") {
    throw "ISCC.exe (Inno Setup) not found. Pass -IsccPath, -ProvisionInnoSetup, or -InstallerEngine bootstrapper."
} else {
    Write-Host "Building self-contained per-user .NET 10 Windows bootstrapper installer..."
    $bootProj = Join-Path $RepoRoot "packaging\windows\bootstrapper\CaseSnap.Bootstrapper.csproj"
    $bootOut = Join-Path $OutputDir ".bootstrapper-out"
    if (Test-Path -LiteralPath $bootOut) { Remove-Item -Recurse -Force -LiteralPath $bootOut }

    $pubArgs = @(
        "publish", $bootProj,
        "--artifacts-path", (Join-Path $bootOut "build"),
        "-c", $Configuration,
        "-r", "win-x64",
        "--self-contained", "true",
        "--disable-build-servers",
        "-p:UseSharedCompilation=false",
        "-p:Version=$Version",
        "-p:PayloadZip=$zipPath",
        "-p:PublishSingleFile=true",
        "-p:DebugType=None",
        "-p:DebugSymbols=false",
        "-o", $bootOut
    )
    if (-not [string]::IsNullOrWhiteSpace($env:CASESNAP_NUGET_SOURCE)) {
        $pubArgs += @("--source", $env:CASESNAP_NUGET_SOURCE)
    }
    Invoke-Checked "dotnet" $pubArgs
    Copy-Item -Force -LiteralPath (Join-Path $bootOut "casesnap-mcp-setup.exe") -Destination $setupExe
    Remove-Item -Recurse -Force -LiteralPath $bootOut
}

if (-not (Test-Path -LiteralPath $setupExe)) {
    throw "Failed to produce Windows installer: $setupExe"
}

Sign-WindowsBinary -FilePath $setupExe
Write-Host "Created Windows installer: $setupExe"
