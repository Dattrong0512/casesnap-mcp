param(
    [Parameter(Mandatory = $true)]
    [string]$DistDir,
    [string]$Version = "",
    [string]$CommitSha = "",
    [string]$PrivateKeyPath = "",
    [string]$PrivateKeyPem = $env:UPDATE_MANIFEST_SIGNING_KEY_PEM,
    [string]$PublicKeyPath = "",
    [string]$PublicKeyPem = $env:UPDATE_MANIFEST_PUBLIC_KEY_PEM,
    [string]$AttestationDir = "",
    [switch]$RequireAllTargets,
    [switch]$Verify
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$DistFull = [System.IO.Path]::GetFullPath($DistDir)
if (-not (Test-Path -LiteralPath $DistFull)) {
    throw "Dist directory not found: $DistFull"
}

$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# Primary installer assets included in update-manifest.json (one per os/arch target)
$UpdateTargets = @(
    @{ os = "windows"; arch = "x64";   name = "casesnap-mcp-setup.exe" },
    @{ os = "macos";   arch = "arm64"; name = "casesnap-mcp-arm64.dmg" },
    @{ os = "macos";   arch = "x64";   name = "casesnap-mcp-x64.dmg" },
    @{ os = "linux";   arch = "x64";   name = "casesnap-mcp-linux-x64.tar.gz" }
)

# All release assets covered by SHA256SUMS and the release completeness gate
$AllReleaseAssets = @(
    "casesnap-mcp-setup.exe",
    "casesnap-mcp-win-x64.zip",
    "casesnap-mcp-arm64.dmg",
    "casesnap-mcp-x64.dmg",
    "casesnap-mcp-linux-x64.tar.gz"
)

function Get-FileSha256Hex {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            $hash = $sha.ComputeHash($stream)
            return ([System.BitConverter]::ToString($hash) -replace '-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
    } finally {
        $sha.Dispose()
    }
}

function Resolve-PemText {
    param([string]$FilePath, [string]$InlinePem)
    if (-not [string]::IsNullOrWhiteSpace($FilePath)) {
        if (-not (Test-Path -LiteralPath $FilePath)) {
            throw "PEM file not found: $FilePath"
        }
        return [System.IO.File]::ReadAllText([System.IO.Path]::GetFullPath($FilePath))
    }
    if (-not [string]::IsNullOrWhiteSpace($InlinePem)) {
        return $InlinePem
    }
    return $null
}

function Sign-BytesRsaSha256Pkcs1 {
    param([byte[]]$DataBytes, [string]$PemContent)

    if ($PSVersionTable.PSEdition -eq "Core") {
        $rsa = [System.Security.Cryptography.RSA]::Create()
        try {
            $rsa.ImportFromPem($PemContent.ToCharArray())
            $sig = $rsa.SignData(
                $DataBytes,
                [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
            return [System.Convert]::ToBase64String($sig)
        } finally {
            $rsa.Dispose()
        }
    }

    $openssl = Get-Command openssl -ErrorAction SilentlyContinue
    if (-not $openssl) {
        throw "Signing on Windows PowerShell 5.1 requires openssl on PATH (or run under pwsh 7+)."
    }

    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("casesnap-sign-" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    try {
        $keyFile = Join-Path $tmp "key.pem"
        $inFile = Join-Path $tmp "data.bin"
        $sigFile = Join-Path $tmp "sig.bin"
        [System.IO.File]::WriteAllText($keyFile, $PemContent, $Utf8NoBom)
        [System.IO.File]::WriteAllBytes($inFile, $DataBytes)
        & $openssl.Source dgst -sha256 -sign $keyFile -out $sigFile $inFile 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "openssl dgst -sha256 -sign failed with exit code $LASTEXITCODE"
        }
        return [System.Convert]::ToBase64String([System.IO.File]::ReadAllBytes($sigFile))
    } finally {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tmp
    }
}

function Verify-BytesRsaSha256Pkcs1 {
    param([byte[]]$DataBytes, [string]$SigBase64, [string]$PemContent)

    $sigBytes = [System.Convert]::FromBase64String($SigBase64.Trim())

    if ($PSVersionTable.PSEdition -eq "Core") {
        $rsa = [System.Security.Cryptography.RSA]::Create()
        try {
            $rsa.ImportFromPem($PemContent.ToCharArray())
            return $rsa.VerifyData(
                $DataBytes,
                $sigBytes,
                [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        } finally {
            $rsa.Dispose()
        }
    }

    $openssl = Get-Command openssl -ErrorAction SilentlyContinue
    if (-not $openssl) {
        throw "Signature verification on Windows PowerShell 5.1 requires openssl on PATH (or run under pwsh 7+)."
    }

    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("casesnap-verify-" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmp | Out-Null
    try {
        $pubFile = Join-Path $tmp "pub.pem"
        $inFile = Join-Path $tmp "data.bin"
        $sigFile = Join-Path $tmp "sig.bin"
        [System.IO.File]::WriteAllText($pubFile, $PemContent, $Utf8NoBom)
        [System.IO.File]::WriteAllBytes($inFile, $DataBytes)
        [System.IO.File]::WriteAllBytes($sigFile, $sigBytes)
        & $openssl.Source dgst -sha256 -verify $pubFile -signature $sigFile $inFile 2>&1 | Out-Null
        return ($LASTEXITCODE -eq 0)
    } finally {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tmp
    }
}

function Assert-AssetPresence {
    $missing = @()
    foreach ($name in $AllReleaseAssets) {
        if (-not (Test-Path -LiteralPath (Join-Path $DistFull $name))) {
            $missing += $name
        }
    }
    if ($RequireAllTargets -and $missing.Count -gt 0) {
        throw "Release gate failed: missing required assets: $($missing -join ', ')"
    }
}

function Verify-Attestations {
    if ([string]::IsNullOrWhiteSpace($AttestationDir)) { return }
    if (-not (Test-Path -LiteralPath $AttestationDir)) {
        throw "Attestation directory not found: $AttestationDir"
    }
    $attFiles = @(Get-ChildItem -LiteralPath $AttestationDir -Filter "smoke-*.json" -File)
    if ($attFiles.Count -lt 4) {
        throw "Release gate failed: expected at least 4 smoke attestations (win-x64, linux-x64, macos-arm64, macos-x64), found $($attFiles.Count)."
    }
    foreach ($af in $attFiles) {
        $att = Get-Content -Raw -LiteralPath $af.FullName | ConvertFrom-Json
        if (-not $att.passed) {
            throw "Release gate failed: smoke attestation $($af.Name) did not pass."
        }
        if (-not [string]::IsNullOrWhiteSpace($CommitSha) -and $att.commitSha -ne $CommitSha) {
            throw "Release gate failed: smoke attestation $($af.Name) commitSha '$($att.commitSha)' does not match expected '$CommitSha'."
        }
        $assetPath = Join-Path $DistFull $att.assetName
        if (-not (Test-Path -LiteralPath $assetPath)) {
            throw "Release gate failed: attested asset missing: $($att.assetName)"
        }
        $actualSha = Get-FileSha256Hex -Path $assetPath
        if ($actualSha -ne $att.assetSha256) {
            throw "Release gate failed: checksum mismatch for $($att.assetName) in $($af.Name) (expected $($att.assetSha256), actual $actualSha)."
        }
    }
    Write-Host "Verified $($attFiles.Count) smoke test attestations."
}

$manifestPath = Join-Path $DistFull "update-manifest.json"
$sigPath = Join-Path $DistFull "update-manifest.sig"
$sumsPath = Join-Path $DistFull "SHA256SUMS"
$buildManifestPath = Join-Path $DistFull "build-manifest.json"

if ($Verify) {
    Assert-AssetPresence

    if (-not (Test-Path -LiteralPath $sumsPath)) { throw "Missing SHA256SUMS at $sumsPath" }
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw "Missing update-manifest.json at $manifestPath" }

    # 1. Verify SHA256SUMS
    $sumLines = Get-Content -LiteralPath $sumsPath | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    foreach ($line in $sumLines) {
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') {
            throw "Invalid SHA256SUMS line format: $line"
        }
        $expectedHash = $Matches[1]
        $fileName = $Matches[2]
        $filePath = Join-Path $DistFull $fileName
        if (-not (Test-Path -LiteralPath $filePath)) {
            throw "SHA256SUMS references missing file: $fileName"
        }
        $actualHash = Get-FileSha256Hex -Path $filePath
        if ($actualHash -ne $expectedHash) {
            throw "SHA256 mismatch for ${fileName}: expected $expectedHash, got $actualHash"
        }
    }

    # 2. Verify update-manifest.json schema and hashes
    $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
    $manifestObj = ([System.Text.Encoding]::UTF8.GetString($manifestBytes)) | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($manifestObj.version)) {
        throw "update-manifest.json missing version."
    }
    foreach ($asset in $manifestObj.assets) {
        $assetFile = Join-Path $DistFull $asset.name
        if (-not (Test-Path -LiteralPath $assetFile)) {
            throw "update-manifest.json references missing asset: $($asset.name)"
        }
        $actualHash = Get-FileSha256Hex -Path $assetFile
        if ($actualHash -ne $asset.sha256) {
            throw "update-manifest.json hash mismatch for $($asset.name): expected $($asset.sha256), got $actualHash"
        }
    }
    if ($RequireAllTargets -and $manifestObj.assets.Count -lt 4) {
        throw "update-manifest.json must contain all 4 OS/arch targets; found $($manifestObj.assets.Count)."
    }

    # 3. Verify RSA SHA256 PKCS1 signature when public key is supplied
    $pubPem = Resolve-PemText -FilePath $PublicKeyPath -InlinePem $PublicKeyPem
    if (-not [string]::IsNullOrWhiteSpace($pubPem)) {
        if (-not (Test-Path -LiteralPath $sigPath)) {
            throw "Missing update-manifest.sig at $sigPath"
        }
        $sigBase64 = [System.IO.File]::ReadAllText($sigPath)
        $valid = Verify-BytesRsaSha256Pkcs1 -DataBytes $manifestBytes -SigBase64 $sigBase64 -PemContent $pubPem
        if (-not $valid) {
            throw "RSA SHA256 PKCS1 signature verification FAILED for update-manifest.json / update-manifest.sig"
        }
        Write-Host "Signature verified OK (RSA SHA256 PKCS1)."
    }

    Verify-Attestations
    Write-Host "All release manifest and checksum verifications passed."
    exit 0
}

# Generation mode
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "-Version is required when generating manifests."
}
$Version = $Version.TrimStart('v')

Assert-AssetPresence
Verify-Attestations

# 1. Generate SHA256SUMS for all present release assets
$sumsLines = New-Object System.Collections.Generic.List[string]
$buildAssets = New-Object System.Collections.Generic.List[object]
foreach ($name in $AllReleaseAssets) {
    $filePath = Join-Path $DistFull $name
    if (Test-Path -LiteralPath $filePath) {
        $hash = Get-FileSha256Hex -Path $filePath
        $size = (Get-Item -LiteralPath $filePath).Length
        $sumsLines.Add("$hash  $name")
        $buildAssets.Add([ordered]@{
            name      = $name
            sha256    = $hash
            sizeBytes = $size
        })
    }
}
[System.IO.File]::WriteAllText($sumsPath, (($sumsLines -join "`n") + "`n"), $Utf8NoBom)
Write-Host "Wrote $sumsPath ($($sumsLines.Count) assets)"

# 2. Generate update-manifest.json ({version, assets: [{os, arch, name, sha256}]})
$manifestAssets = New-Object System.Collections.Generic.List[object]
foreach ($t in $UpdateTargets) {
    $filePath = Join-Path $DistFull $t.name
    if (Test-Path -LiteralPath $filePath) {
        $manifestAssets.Add([ordered]@{
            os     = $t.os
            arch   = $t.arch
            name   = $t.name
            sha256 = (Get-FileSha256Hex -Path $filePath)
        })
    }
}
$manifestPayload = [ordered]@{
    version = $Version
    assets  = $manifestAssets.ToArray()
}
$manifestJson = (($manifestPayload | ConvertTo-Json -Depth 5) -replace "`r`n", "`n") + "`n"
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, $Utf8NoBom)
Write-Host "Wrote $manifestPath ($($manifestAssets.Count) update targets)"

# 3. Sign update-manifest.json -> update-manifest.sig (Base64 RSA SHA256 PKCS1)
$privPem = Resolve-PemText -FilePath $PrivateKeyPath -InlinePem $PrivateKeyPem
if (-not [string]::IsNullOrWhiteSpace($privPem)) {
    $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
    $sigBase64 = Sign-BytesRsaSha256Pkcs1 -DataBytes $manifestBytes -PemContent $privPem
    [System.IO.File]::WriteAllText($sigPath, ($sigBase64 + "`n"), $Utf8NoBom)
    Write-Host "Wrote $sigPath (RSA SHA256 PKCS1 base64)"

    $pubPem = Resolve-PemText -FilePath $PublicKeyPath -InlinePem $PublicKeyPem
    if (-not [string]::IsNullOrWhiteSpace($pubPem)) {
        $ok = Verify-BytesRsaSha256Pkcs1 -DataBytes $manifestBytes -SigBase64 $sigBase64 -PemContent $pubPem
        if (-not $ok) {
            throw "Self-verification of newly created update-manifest.sig failed!"
        }
    }
}

# 4. Generate build-manifest.json recording SDK & dependency versions
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$csprojPath = Join-Path $repoRoot "backend\CaseSnap.Server\CaseSnap.Server.csproj"
$csprojText = if (Test-Path -LiteralPath $csprojPath) { Get-Content -Raw -LiteralPath $csprojPath } else { "" }

function Get-PkgVer {
    param([string]$PkgName)
    if ($csprojText -match ('Include="' + [regex]::Escape($PkgName) + '"\s+Version="([^"]+)"')) {
        return $Matches[1]
    }
    return "unreferenced"
}

$dotnetSdk = (& dotnet --version 2>$null | Select-Object -First 1)
if (-not $dotnetSdk) { $dotnetSdk = "unknown" }

$buildManifest = [ordered]@{
    version        = $Version
    commitSha      = $CommitSha
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString("O")
    toolchain      = [ordered]@{
        dotnetSdk   = $dotnetSdk.Trim()
        playwright  = Get-PkgVer "Microsoft.Playwright"
        onnxRuntime = Get-PkgVer "Microsoft.ML.OnnxRuntime"
        sqlite      = Get-PkgVer "Microsoft.Data.Sqlite"
    }
    assets         = $buildAssets.ToArray()
}
$buildJson = (($buildManifest | ConvertTo-Json -Depth 6) -replace "`r`n", "`n") + "`n"
[System.IO.File]::WriteAllText($buildManifestPath, $buildJson, $Utf8NoBom)
Write-Host "Wrote $buildManifestPath"
