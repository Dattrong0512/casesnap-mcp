<#
.SYNOPSIS
Export or install an offline CaseSnap multilingual-e5-small ONNX model bundle with SHA-256 verification.

.EXAMPLE
# On an online machine (export from existing cache or download from pinned HuggingFace revision):
pwsh ./scripts/model-bundle.ps1 -Mode export -OutputDir ./e5-offline-bundle

.EXAMPLE
# On an offline machine (verify SHA-256 and install into CaseSnap data directory):
pwsh ./scripts/model-bundle.ps1 -Mode install -BundleDir ./e5-offline-bundle -TargetDataRoot "$env:LOCALAPPDATA/casesnap-mcp"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('export', 'install')]
    [string]$Mode,

    [string]$SourceDataRoot = '',
    [string]$OutputDir = './e5-offline-bundle',
    [string]$BundleDir = './e5-offline-bundle',
    [string]$TargetDataRoot = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ModelId = 'intfloat/multilingual-e5-small'
$Revision = '614241f622f53c4eeff9890bdc4f31cfecc418b3'
$Version = "${ModelId}@${Revision}:qint8"
$BaseUrl = "https://huggingface.co/$ModelId/resolve/$Revision/"

$Artifacts = @(
    @{ LocalName = 'model_qint8_avx512_vnni.onnx'; RemotePath = 'onnx/model_qint8_avx512_vnni.onnx'; Size = 118346824; Sha256 = 'dd476dd0c2514e9b9be83aeb3853fac0763e0bdf4a71645407587d77c48a2d88' },
    @{ LocalName = 'tokenizer.json'; RemotePath = 'onnx/tokenizer.json'; Size = 17082730; Sha256 = '0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39' },
    @{ LocalName = 'config.json'; RemotePath = 'onnx/config.json'; Size = 653; Sha256 = 'bbb7c1333fc4b3e27fbc9cd5d2070aabcc1d4dfb99917c3633e772f97545a6b6' }
)

function Get-FileSha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        [BitConverter]::ToString($sha.ComputeHash($fs)).Replace('-', '').ToLowerInvariant()
    }
    finally {
        $fs.Dispose()
        $sha.Dispose()
    }
}

function Test-ArtifactValid([string]$Path, [hashtable]$Artifact) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $len = (Get-Item -LiteralPath $Path).Length
    if ($len -ne $Artifact.Size) { return $false }
    return (Get-FileSha256 $Path) -eq $Artifact.Sha256
}

function Write-Metadata([string]$Dir) {
    $meta = [ordered]@{
        modelId = $ModelId
        revision = $Revision
        version = $Version
        dimensions = 384
        files = $Artifacts | ForEach-Object {
            [ordered]@{
                localName = $_.LocalName
                remotePath = $_.RemotePath
                size = $_.Size
                sha256 = $_.Sha256
            }
        }
        verifiedAtUtc = [DateTime]::UtcNow.ToString('O')
    }
    $metaPath = Join-Path $Dir 'metadata.json'
    $metaTmp = "$metaPath.tmp"
    $meta | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $metaTmp -Encoding UTF8
    Move-Item -LiteralPath $metaTmp -Destination $metaPath -Force
}

if ($Mode -eq 'export') {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    $sums = @()

    foreach ($a in $Artifacts) {
        $dest = Join-Path $OutputDir $a.LocalName
        if (-not (Test-ArtifactValid $dest $a)) {
            $copiedFromCache = $false
            if (-not [string]::IsNullOrWhiteSpace($SourceDataRoot)) {
                $src = Join-Path (Join-Path $SourceDataRoot 'models') $a.LocalName
                if (Test-ArtifactValid $src $a) {
                    Copy-Item -LiteralPath $src -Destination $dest -Force
                    $copiedFromCache = $true
                }
            }

            if (-not $copiedFromCache) {
                $part = "$dest.part"
                $url = "$BaseUrl$($a.RemotePath)"
                Write-Host "Downloading $($a.LocalName) from $url ..."
                Invoke-WebRequest -Uri $url -OutFile $part -UseBasicParsing
                if (-not (Test-ArtifactValid $part $a)) {
                    Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
                    throw "SHA-256 or size verification failed for downloaded $($a.LocalName)."
                }
                Move-Item -LiteralPath $part -Destination $dest -Force
            }
        }
        $sums += "$($a.Sha256)  $($a.LocalName)"
    }

    Write-Metadata $OutputDir
    $sums -join "`n" | Set-Content -LiteralPath (Join-Path $OutputDir 'SHA256SUMS.txt') -Encoding UTF8
    Write-Host "Exported verified offline model bundle to $OutputDir"
}
else {
    if ([string]::IsNullOrWhiteSpace($TargetDataRoot)) {
        throw 'TargetDataRoot is required when -Mode install.'
    }
    $modelsDir = Join-Path $TargetDataRoot 'models'
    New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null

    foreach ($a in $Artifacts) {
        $src = Join-Path $BundleDir $a.LocalName
        if (-not (Test-ArtifactValid $src $a)) {
            throw "Offline bundle file '$src' is missing or failed SHA-256/size verification."
        }
        $dest = Join-Path $modelsDir $a.LocalName
        $tmp = "$dest.part"
        Copy-Item -LiteralPath $src -Destination $tmp -Force
        if (-not (Test-ArtifactValid $tmp $a)) {
            Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            throw "Copied file '$tmp' failed SHA-256 verification."
        }
        Move-Item -LiteralPath $tmp -Destination $dest -Force
    }

    Write-Metadata $modelsDir
    Write-Host "Installed verified offline E5 model into $modelsDir"
}
