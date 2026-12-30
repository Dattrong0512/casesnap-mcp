param(
    [Parameter(Mandatory = $true)]
    [string]$SetupExe,
    [string]$PortableZip = "",
    [string]$CommitSha = "",
    [string]$AttestationOut = "",
    [switch]$SkipLiveHostCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$SetupExe = [System.IO.Path]::GetFullPath($SetupExe)
if (-not (Test-Path -LiteralPath $SetupExe)) {
    throw "Windows installer not found: $SetupExe"
}

function Get-Sha256Hex {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $fs = [System.IO.File]::OpenRead($Path)
        try { return ([System.BitConverter]::ToString($sha.ComputeHash($fs)) -replace '-', '').ToLowerInvariant() }
        finally { $fs.Dispose() }
    } finally { $sha.Dispose() }
}

function Get-FreeLoopbackPort {
    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return $listener.LocalEndpoint.Port }
    finally { $listener.Stop() }
}

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("casesnap-smoke-win-" + [System.Guid]::NewGuid().ToString("N"))
$installDir = Join-Path $tempRoot "install\app"
$dataDir = Join-Path $tempRoot "data"
$fakeHome = Join-Path $tempRoot "home"
$fakeAppData = Join-Path $fakeHome "AppData\Roaming"
$fakeLocalAppData = Join-Path $fakeHome "AppData\Local"
$fakeCodexHome = Join-Path $fakeHome ".codex"
$fakeXdgConfig = Join-Path $fakeHome ".config"
New-Item -ItemType Directory -Force -Path $dataDir, $fakeHome, $fakeAppData, $fakeLocalAppData, $fakeCodexHome, $fakeXdgConfig | Out-Null

$savedEnv = @{
    CaseSnap__DataDirectory = $env:CaseSnap__DataDirectory
    USERPROFILE = $env:USERPROFILE
    HOME = $env:HOME
    APPDATA = $env:APPDATA
    LOCALAPPDATA = $env:LOCALAPPDATA
    CODEX_HOME = $env:CODEX_HOME
    XDG_CONFIG_HOME = $env:XDG_CONFIG_HOME
}
$env:USERPROFILE = $fakeHome
$env:HOME = $fakeHome
$env:APPDATA = $fakeAppData
$env:LOCALAPPDATA = $fakeLocalAppData
$env:CODEX_HOME = $fakeCodexHome
$env:XDG_CONFIG_HOME = $fakeXdgConfig

$checks = New-Object System.Collections.Generic.List[object]
$passed = $false
$hostProc = $null

try {
    # 1. Portable ZIP check (optional)
    if (-not [string]::IsNullOrWhiteSpace($PortableZip)) {
        $PortableZip = [System.IO.Path]::GetFullPath($PortableZip)
        if (-not (Test-Path -LiteralPath $PortableZip)) {
            throw "Portable ZIP not found: $PortableZip"
        }
        $zipExtract = Join-Path $tempRoot "portable"
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($PortableZip, $zipExtract)
        if (-not (Test-Path -LiteralPath (Join-Path $zipExtract "CaseSnap.Server.exe")) -or
            -not (Test-Path -LiteralPath (Join-Path $zipExtract "wwwroot\index.html"))) {
            throw "Portable ZIP missing CaseSnap.Server.exe or wwwroot\index.html"
        }
        $checks.Add([ordered]@{ name = "portable-zip-layout"; passed = $true })
    }

    # Seed sentinel file in isolated data dir to verify install/repair/uninstall never wipe user data
    $sentinel = Join-Path $dataDir "sentinel-evidence.txt"
    [System.IO.File]::WriteAllText($sentinel, "preserve-me")

    # 2. Isolated install (never touches real %LOCALAPPDATA%, registry, or autostart)
    $setupArgs = "setup --no-open --clients none --no-autostart --skip-model"
    $env:CaseSnap__DataDirectory = $dataDir

    # Detect whether SetupExe is our .NET bootstrapper (supports --install-dir) or Inno Setup (/DIR=)
    $helpOut = (& $SetupExe --help 2>&1 | Out-String)
    $isBootstrapper = ($LASTEXITCODE -eq 0 -and $helpOut -match "--install-dir")

    if ($isBootstrapper) {
        & $SetupExe --install-dir $installDir --data-dir $dataDir --silent --no-setup
        if ($LASTEXITCODE -ne 0) { throw "Bootstrapper install failed with exit code $LASTEXITCODE" }
    } else {
        $p = Start-Process -FilePath $SetupExe -ArgumentList @(
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOSETUP", "/DIR=$installDir"
        ) -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -ne 0) { throw "Inno Setup silent install failed with exit code $($p.ExitCode)" }
    }

    $serverExe = Join-Path $installDir "CaseSnap.Server.exe"
    if (-not (Test-Path -LiteralPath $serverExe) -or -not (Test-Path -LiteralPath (Join-Path $installDir "wwwroot\index.html"))) {
        throw "Installed layout missing CaseSnap.Server.exe or wwwroot\index.html in $installDir"
    }
    $checks.Add([ordered]@{ name = "isolated-install"; passed = $true })

    # 3. Live isolated host + /health + MCP initialize & tools/list check
    if (-not $SkipLiveHostCheck) {
        $port = Get-FreeLoopbackPort
        $baseUrl = "http://127.0.0.1:$port"

        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $serverExe
        $psi.WorkingDirectory = $installDir
        $psi.Arguments = "host"
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.CreateNoWindow = $true
        $psi.Environment["CaseSnap__DataDirectory"] = $dataDir
        $psi.Environment["CaseSnap__Port"] = "$port"

        $hostProc = [System.Diagnostics.Process]::Start($psi)

        $healthy = $false
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Milliseconds 500
            if ($hostProc.HasExited) {
                throw "Server exited early ($($hostProc.ExitCode)): $($hostProc.StandardError.ReadToEnd())"
            }
            try {
                $endpoint = Get-Content -Raw -LiteralPath (Join-Path $dataDir 'runtime/host.json') -ErrorAction Stop | ConvertFrom-Json
                if ($endpoint.pid -ne $hostProc.Id -or !$endpoint.mcpToken) { continue }
                $baseUrl = "http://127.0.0.1:$([int]$endpoint.port)"
                $resp = Invoke-RestMethod -Uri "$baseUrl/health" -TimeoutSec 2
                if ($resp.status -eq "ok") { $healthy = $true; break }
            } catch { }
        }
        if (-not $healthy) { throw "Server failed /health readiness check at $baseUrl/health" }
        $checks.Add([ordered]@{ name = "host-health"; passed = $true })

        # Verify MCP initialize + tools/list returns 12 tools
        $initBody = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}'
        $headers = @{ Authorization = "Bearer $($endpoint.mcpToken)" }
        $initResp = Invoke-RestMethod -Method Post -Uri "$baseUrl/mcp" -Headers $headers -ContentType "application/json" -Body $initBody -TimeoutSec 5
        if ($initResp.result.serverInfo.name -ne "casesnap-mcp") {
            throw "Unexpected MCP initialize response."
        }
        $listBody = '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'
        $listResp = Invoke-RestMethod -Method Post -Uri "$baseUrl/mcp" -Headers $headers -ContentType "application/json" -Body $listBody -TimeoutSec 5
        if ($listResp.result.tools.Count -ne 12) {
            throw "Expected exactly 12 MCP tools, got $($listResp.result.tools.Count)"
        }
        $checks.Add([ordered]@{ name = "mcp-12-tools"; passed = $true })

        if (-not $hostProc.HasExited) {
            $hostProc.Kill()
            $hostProc.WaitForExit(5000) | Out-Null
        }
    }

    # 4. Repair & Uninstall preserve isolated user data
    if ($isBootstrapper) {
        & $SetupExe --install-dir $installDir --data-dir $dataDir --repair --silent --no-setup
        if ($LASTEXITCODE -ne 0) { throw "Bootstrapper repair failed with exit code $LASTEXITCODE" }
        if (-not (Test-Path -LiteralPath $sentinel)) { throw "Repair deleted user data!" }
        $checks.Add([ordered]@{ name = "repair-preserves-data"; passed = $true })

        & $SetupExe --install-dir $installDir --data-dir $dataDir --uninstall --silent
        if ($LASTEXITCODE -ne 0) { throw "Bootstrapper uninstall failed with exit code $LASTEXITCODE" }
        if (Test-Path -LiteralPath $serverExe) { throw "Uninstall did not remove CaseSnap.Server.exe" }
        if (-not (Test-Path -LiteralPath $sentinel)) { throw "Uninstall deleted user data!" }
        $checks.Add([ordered]@{ name = "uninstall-preserves-data"; passed = $true })
    }

    $passed = $true
    Write-Host "Windows isolated smoke test PASSED."
} finally {
    if ($hostProc -and -not $hostProc.HasExited) {
        try { $hostProc.Kill() } catch { }
    }
    if (-not [string]::IsNullOrWhiteSpace($AttestationOut)) {
        $attDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($AttestationOut))
        if (-not [string]::IsNullOrWhiteSpace($attDir)) {
            New-Item -ItemType Directory -Force -Path $attDir | Out-Null
        }
        $att = [ordered]@{
            platform     = "windows"
            arch         = "x64"
            commitSha    = $CommitSha
            assetName    = [System.IO.Path]::GetFileName($SetupExe)
            assetSha256  = Get-Sha256Hex -Path $SetupExe
            passed       = $passed
            checks       = $checks.ToArray()
            timestampUtc = [DateTimeOffset]::UtcNow.ToString("O")
        }
        $utf8 = [System.Text.UTF8Encoding]::new($false)
        $jsonText = (($att | ConvertTo-Json -Depth 5) -replace "`r`n", "`n") + "`n"
        [System.IO.File]::WriteAllText(
            [System.IO.Path]::GetFullPath($AttestationOut),
            $jsonText,
            $utf8)
    }
    foreach ($kv in $savedEnv.GetEnumerator()) {
        if ($null -eq $kv.Value) { Remove-Item "Env:$($kv.Key)" -ErrorAction SilentlyContinue }
        else { Set-Item "Env:$($kv.Key)" $kv.Value }
    }
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $tempRoot
}
