using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;

namespace CaseSnap.Server.Services;

internal static class SetupAutostart
{
    private const string ChromiumRevision = "1260";
    private const string FfmpegRevision = "1013";
    private const string WindowsRunKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsValueName = "CaseSnapMcp";
    private const string MacPlistLabel = "io.casesnap.mcp";
    private const string LinuxServiceName = "casesnap-mcp.service";

    public static async Task<SetupAutostartResult> RegisterAsync(SetupRuntime runtime, string binaryPath, CancellationToken ct)
    {
        if (runtime.Platform == OSPlatform.Windows)
        {
            var value = $"\"{binaryPath}\" host --detached";
            var existing = await runtime.RunProcessAsync("reg.exe", ["query", WindowsRunKey, "/v", WindowsValueName], ct);
            if (existing.ExitCode == 0 &&
                existing.StdOut.Contains(WindowsValueName, StringComparison.OrdinalIgnoreCase) &&
                !existing.StdOut.Contains(binaryPath, StringComparison.OrdinalIgnoreCase))
                return new SetupAutostartResult("Failed", "Windows HKCU Run", WindowsRunKey, "Existing autostart entry belongs to another application.");
            var res = await runtime.RunProcessAsync("reg.exe", ["add", WindowsRunKey, "/v", WindowsValueName, "/t", "REG_SZ", "/d", value, "/f"], ct);
            if (res.ExitCode != 0)
            {
                var err = string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut.Trim() : res.StdErr.Trim();
                return new SetupAutostartResult("Failed", "Windows HKCU Run", WindowsRunKey, $"Registry registration blocked: {err}");
            }
            return new SetupAutostartResult("Enabled", "Windows HKCU Run", WindowsRunKey, "Registered in current user Run key.");
        }

        if (runtime.Platform == OSPlatform.OSX)
        {
            var plistPath = Path.Combine(runtime.HomeDirectory, "Library", "LaunchAgents", $"{MacPlistLabel}.plist");
            var dir = Path.GetDirectoryName(plistPath)!;
            if (File.Exists(plistPath) && !File.ReadAllText(plistPath).Contains(binaryPath, StringComparison.Ordinal))
                return new SetupAutostartResult("Failed", "macOS LaunchAgent", plistPath, "Existing launch agent belongs to another application.");
            Directory.CreateDirectory(dir);
            var plistXml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{MacPlistLabel}</string>
                <key>ProgramArguments</key>
                <array>
                    <string>{SecurityElement.Escape(binaryPath)}</string>
                    <string>host</string>
                    <string>--detached</string>
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>KeepAlive</key>
                <false/>
            </dict>
            </plist>
            """;
            await WriteAtomicTextAsync(plistPath, plistXml, ct);

            var uid = runtime.GetEnv("UID") ?? "501";
            var boot = await runtime.RunProcessAsync("launchctl", ["bootstrap", $"gui/{uid}", plistPath], ct);
            if (boot.ExitCode != 0)
            {
                var err = (boot.StdErr + " " + boot.StdOut).Trim();
                if (err.Contains("permission", StringComparison.OrdinalIgnoreCase) || err.Contains("approval", StringComparison.OrdinalIgnoreCase))
                {
                    return new SetupAutostartResult("Pending", "macOS LaunchAgent", plistPath, "Approve CaseSnap in System Settings -> Login Items.");
                }
                // Bootstrap returns non-zero when already bootstrapped; plist is valid on disk.
                return new SetupAutostartResult("Pending", "macOS LaunchAgent", plistPath, $"LaunchAgent written; sign in or approve Login Items ({err}).");
            }
            return new SetupAutostartResult("Enabled", "macOS LaunchAgent", plistPath, "Registered user LaunchAgent.");
        }

        // Linux: XDG autostart on desktop, systemd user service on headless
        var xdgConfig = runtime.GetEnv("XDG_CONFIG_HOME") ?? Path.Combine(runtime.HomeDirectory, ".config");
        if (runtime.IsDesktopSession)
        {
            var desktopPath = Path.Combine(xdgConfig, "autostart", "casesnap-mcp.desktop");
            if (File.Exists(desktopPath) && !File.ReadAllText(desktopPath).Contains(binaryPath, StringComparison.Ordinal))
                return new SetupAutostartResult("Failed", "XDG Autostart", desktopPath, "Existing autostart entry belongs to another application.");
            Directory.CreateDirectory(Path.GetDirectoryName(desktopPath)!);
            var content = $"""
            [Desktop Entry]
            Type=Application
            Name=casesnap-mcp
            Comment=CaseSnap MCP local background host
            Exec="{binaryPath}" host --detached
            Terminal=false
            X-GNOME-Autostart-enabled=true
            """;
            await WriteAtomicTextAsync(desktopPath, content, ct);
            return new SetupAutostartResult("Enabled", "XDG Autostart", desktopPath, "Registered XDG autostart entry.");
        }

        var unitPath = Path.Combine(xdgConfig, "systemd", "user", LinuxServiceName);
        if (File.Exists(unitPath) && !File.ReadAllText(unitPath).Contains(binaryPath, StringComparison.Ordinal))
            return new SetupAutostartResult("Failed", "systemd --user", unitPath, "Existing user service belongs to another application.");
        Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
        var unit = $"""
        [Unit]
        Description=CaseSnap MCP User Host
        After=network.target

        [Service]
        Type=simple
        ExecStart="{binaryPath}" host --detached
        Restart=on-failure

        [Install]
        WantedBy=default.target
        """;
        await WriteAtomicTextAsync(unitPath, unit, ct);

        if (runtime.FindOnPath("systemctl") is null)
        {
            return new SetupAutostartResult("Pending", "systemd --user", unitPath, "systemd user manager not available; host will start on demand via MCP.");
        }

        await runtime.RunProcessAsync("systemctl", ["--user", "daemon-reload"], ct);
        var enable = await runtime.RunProcessAsync("systemctl", ["--user", "enable", "--now", LinuxServiceName], ct);
        if (enable.ExitCode != 0)
        {
            return new SetupAutostartResult("Pending", "systemd --user", unitPath, $"Unit written, enable pending: {enable.StdErr.Trim()}");
        }
        return new SetupAutostartResult("Enabled", "systemd --user", unitPath, "Enabled systemd user service.");
    }

    public static async Task<SetupAutostartResult> DisableAsync(SetupRuntime runtime, CancellationToken ct)
    {
        if (runtime.Platform == OSPlatform.Windows)
        {
            var q = await runtime.RunProcessAsync("reg.exe", ["query", WindowsRunKey, "/v", WindowsValueName], ct);
            if (q.ExitCode != 0 || !q.StdOut.Contains(WindowsValueName, StringComparison.OrdinalIgnoreCase))
                return new SetupAutostartResult("Disabled", "Windows HKCU Run", WindowsRunKey, "No CaseSnap autostart entry was present.");
            if (!q.StdOut.Contains(runtime.BinaryPath, StringComparison.OrdinalIgnoreCase))
                return new SetupAutostartResult("Skipped", "Windows HKCU Run", WindowsRunKey, "Existing autostart entry belongs to another installation; preserved.");
            var removed = await runtime.RunProcessAsync("reg.exe", ["delete", WindowsRunKey, "/v", WindowsValueName, "/f"], ct);
            return removed.ExitCode == 0
                ? new SetupAutostartResult("Disabled", "Windows HKCU Run", WindowsRunKey, "Removed CaseSnap HKCU Run entry.")
                : new SetupAutostartResult("Failed", "Windows HKCU Run", WindowsRunKey, "Could not remove CaseSnap HKCU Run entry.");
        }

        if (runtime.Platform == OSPlatform.OSX)
        {
            var plistPath = Path.Combine(runtime.HomeDirectory, "Library", "LaunchAgents", $"{MacPlistLabel}.plist");
            var uid = runtime.GetEnv("UID") ?? "501";
            if (File.Exists(plistPath) && File.ReadAllText(plistPath).Contains(runtime.BinaryPath, StringComparison.Ordinal))
            {
                await runtime.RunProcessAsync("launchctl", ["bootout", $"gui/{uid}", plistPath], ct);
                File.Delete(plistPath);
            }
            return new SetupAutostartResult("Disabled", "macOS LaunchAgent", plistPath, "Removed user LaunchAgent.");
        }

        var xdgConfig = runtime.GetEnv("XDG_CONFIG_HOME") ?? Path.Combine(runtime.HomeDirectory, ".config");
        var desktopPath = Path.Combine(xdgConfig, "autostart", "casesnap-mcp.desktop");
        if (File.Exists(desktopPath) && File.ReadAllText(desktopPath).Contains(runtime.BinaryPath, StringComparison.Ordinal))
            File.Delete(desktopPath);

        var unitPath = Path.Combine(xdgConfig, "systemd", "user", LinuxServiceName);
        if (File.Exists(unitPath) && File.ReadAllText(unitPath).Contains(runtime.BinaryPath, StringComparison.Ordinal))
        {
            if (runtime.FindOnPath("systemctl") is not null)
            {
                await runtime.RunProcessAsync("systemctl", ["--user", "disable", "--now", LinuxServiceName], ct);
            }
            File.Delete(unitPath);
        }

        return new SetupAutostartResult("Disabled", "Linux User Autostart", desktopPath, "Removed CaseSnap autostart entries.");
    }

    public static async Task<SetupAutostartResult> InspectAsync(SetupRuntime runtime, CancellationToken ct)
    {
        if (runtime.Platform == OSPlatform.Windows)
        {
            var q = await runtime.RunProcessAsync("reg.exe", ["query", WindowsRunKey, "/v", WindowsValueName], ct);
            return q.ExitCode == 0
                ? new SetupAutostartResult("Enabled", "Windows HKCU Run", WindowsRunKey, "Entry present.")
                : new SetupAutostartResult("Disabled", "Windows HKCU Run", WindowsRunKey, "Not registered.");
        }

        if (runtime.Platform == OSPlatform.OSX)
        {
            var plistPath = Path.Combine(runtime.HomeDirectory, "Library", "LaunchAgents", $"{MacPlistLabel}.plist");
            return File.Exists(plistPath)
                ? new SetupAutostartResult("Enabled", "macOS LaunchAgent", plistPath, "LaunchAgent plist present.")
                : new SetupAutostartResult("Disabled", "macOS LaunchAgent", plistPath, "Not registered.");
        }

        var xdgConfig = runtime.GetEnv("XDG_CONFIG_HOME") ?? Path.Combine(runtime.HomeDirectory, ".config");
        var desktopPath = Path.Combine(xdgConfig, "autostart", "casesnap-mcp.desktop");
        if (File.Exists(desktopPath))
        {
            return new SetupAutostartResult("Enabled", "XDG Autostart", desktopPath, "Desktop entry present.");
        }

        var unitPath = Path.Combine(xdgConfig, "systemd", "user", LinuxServiceName);
        return File.Exists(unitPath)
            ? new SetupAutostartResult("Enabled", "systemd --user", unitPath, "Systemd user unit present.")
            : new SetupAutostartResult("Disabled", "Linux User Autostart", desktopPath, "Not registered.");
    }

    public static SetupComponentCheck InspectChromium(SetupRuntime runtime)
    {
        var cacheRoot = ResolvePlaywrightCacheRoot(runtime);
        var exe = FindCachedChromiumExecutable(cacheRoot);
        if (exe is not null)
        {
            return new SetupComponentCheck(true, true, "Cached", exe, $"Using cached Chromium in {cacheRoot}.");
        }

        return new SetupComponentCheck(false, false, "Missing", cacheRoot, "Playwright Chromium not cached.");
    }

    public static async Task<SetupComponentCheck> EnsureChromiumAsync(SetupRuntime runtime, CancellationToken ct)
    {
        var existing = InspectChromium(runtime);
        if (existing.Installed)
        {
            var linuxHint = await CheckLinuxChromiumLibsAsync(runtime, existing.Path!, ct);
            if (linuxHint is not null) return existing with { Installed = false, Status = "Failed", Message = linuxHint };
            if (FindCachedFfmpegExecutable(ResolvePlaywrightCacheRoot(runtime), runtime.Platform) is null)
            {
                try
                {
                    var reinstall = await runtime.InstallPlaywrightChromiumAsync(["install", "chromium"]);
                    if (reinstall != 0 || FindCachedFfmpegExecutable(ResolvePlaywrightCacheRoot(runtime), runtime.Platform) is null)
                        return existing with { Installed = false, Status = "Failed", Message = $"Pinned Playwright ffmpeg {FfmpegRevision} is missing." };
                }
                catch (Exception ex)
                {
                    return existing with { Installed = false, Status = "Failed", Message = $"Playwright repair failed: {ex.Message}" };
                }
            }
            try
            {
                await runtime.SmokeChromiumAsync(ct);
            }
            catch (Exception ex)
            {
                return existing with { Installed = false, Status = "Failed", Message = $"Chromium smoke failed: {ex.Message}" };
            }
            return existing;
        }

        try
        {
            var exit = await runtime.InstallPlaywrightChromiumAsync(["install", "chromium"]);
            if (exit != 0)
            {
                return new SetupComponentCheck(false, false, "Failed", existing.Path, $"Playwright install chromium exited with code {exit}.");
            }
        }
        catch (Exception ex)
        {
            return new SetupComponentCheck(false, false, "Failed", existing.Path, ex.Message);
        }

        var after = InspectChromium(runtime);
        if (!after.Installed)
        {
            return new SetupComponentCheck(false, false, "Failed", after.Path, "Chromium binary not found after Playwright install.");
        }

        var postLinuxHint = await CheckLinuxChromiumLibsAsync(runtime, after.Path!, ct);
        if (postLinuxHint is not null)
            return new SetupComponentCheck(false, false, "Failed", after.Path, postLinuxHint);
        if (FindCachedFfmpegExecutable(ResolvePlaywrightCacheRoot(runtime), runtime.Platform) is null)
            return new SetupComponentCheck(false, false, "Failed", after.Path, $"Pinned Playwright ffmpeg {FfmpegRevision} is missing.");
        try
        {
            await runtime.SmokeChromiumAsync(ct);
        }
        catch (Exception ex)
        {
            return new SetupComponentCheck(false, false, "Failed", after.Path, $"Chromium smoke failed: {ex.Message}");
        }
        return new SetupComponentCheck(true, false, "Installed", after.Path, "Installed and smoke-tested Playwright Chromium.");
    }

    public static string ResolvePlaywrightCacheRoot(SetupRuntime runtime)
    {
        var envPath = runtime.GetEnv("PLAYWRIGHT_BROWSERS_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && !string.Equals(envPath, "0", StringComparison.Ordinal))
        {
            return Path.GetFullPath(envPath);
        }

        if (runtime.Platform == OSPlatform.Windows)
        {
            var localAppData = runtime.GetEnv("LOCALAPPDATA") ?? Path.Combine(runtime.HomeDirectory, "AppData", "Local");
            return Path.GetFullPath(Path.Combine(localAppData, "ms-playwright"));
        }

        if (runtime.Platform == OSPlatform.OSX)
        {
            return Path.GetFullPath(Path.Combine(runtime.HomeDirectory, "Library", "Caches", "ms-playwright"));
        }

        var xdgCache = runtime.GetEnv("XDG_CACHE_HOME") ?? Path.Combine(runtime.HomeDirectory, ".cache");
        return Path.GetFullPath(Path.Combine(xdgCache, "ms-playwright"));
    }

    private static string? FindCachedChromiumExecutable(string cacheRoot)
    {
        if (!Directory.Exists(cacheRoot)) return null;

        string[] candidates = ["chrome.exe", "chrome", "chrome-headless-shell.exe", "chrome-headless-shell",
            "headless_shell.exe", "headless_shell", "Chromium", "Google Chrome for Testing"];
        foreach (var dir in Directory.EnumerateDirectories(cacheRoot, "chromium*", SearchOption.TopDirectoryOnly)
            .Where(d => Path.GetFileName(d).EndsWith($"-{ChromiumRevision}", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (candidates.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }

        return null;
    }

    private static string? FindCachedFfmpegExecutable(string cacheRoot, OSPlatform platform)
    {
        if (!Directory.Exists(cacheRoot)) return null;
        foreach (var dir in Directory.EnumerateDirectories(cacheRoot, $"ffmpeg-{FfmpegRevision}", SearchOption.TopDirectoryOnly))
        {
            var expected = platform == OSPlatform.Windows ? "ffmpeg-win64.exe" :
                platform == OSPlatform.OSX ? "ffmpeg-mac" : "ffmpeg-linux";
            var file = Directory.EnumerateFiles(dir, expected, SearchOption.AllDirectories).FirstOrDefault();
            if (file is not null) return file;
        }
        return null;
    }

    public static async Task SmokeChromiumAsync(CancellationToken ct)
    {
        using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new Microsoft.Playwright.BrowserTypeLaunchOptions
        {
            Headless = true
        });
        var page = await browser.NewPageAsync();
        await page.GotoAsync("about:blank", new Microsoft.Playwright.PageGotoOptions { Timeout = 15_000 });
        var screenshot = Path.Combine(Path.GetTempPath(), $"casesnap-smoke-{Guid.NewGuid():N}.png");
        try
        {
            await page.ScreenshotAsync(new Microsoft.Playwright.PageScreenshotOptions { Path = screenshot });
            if (!File.Exists(screenshot) || new FileInfo(screenshot).Length == 0)
                throw new InvalidOperationException("Chromium screenshot was empty.");
        }
        finally
        {
            try { if (File.Exists(screenshot)) File.Delete(screenshot); } catch { }
            await page.CloseAsync();
        }
    }

    private static async Task<string?> CheckLinuxChromiumLibsAsync(SetupRuntime runtime, string chromeExe, CancellationToken ct)
    {
        if (runtime.Platform != OSPlatform.Linux || runtime.FindOnPath("ldd") is null)
        {
            return null;
        }

        var res = await runtime.RunProcessAsync("ldd", [chromeExe], ct);
        if (res.ExitCode == 0 && res.StdOut.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return "Missing Linux shared libraries for Chromium. Run without elevation check: 'pwsh playwright.ps1 install-deps chromium' or install required libnss3/libatk/libgbm packages.";
        }
        return null;
    }

    public static Task<int> InvokePlaywrightMainAsync(string[] args) =>
        Task.FromResult(Microsoft.Playwright.Program.Main(args));

    public static async Task<SetupStdioSmokeResult> RunRealStdioSmokeAsync(string binaryPath, string dataRoot, CancellationToken ct)
    {
        if (!File.Exists(binaryPath))
        {
            return new SetupStdioSmokeResult(false, null, null, [], $"Launcher binary not found: {binaryPath}");
        }

        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo
        {
            FileName = binaryPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        proc.StartInfo.ArgumentList.Add("stdio");
        proc.StartInfo.Environment["CaseSnap__DataDirectory"] = dataRoot;

        try
        {
            if (!proc.Start())
            {
                return new SetupStdioSmokeResult(false, null, null, [], "Failed to launch stdio process.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            return await ExecuteStdioProtocolAsync(proc.StandardInput.BaseStream, proc.StandardOutput.BaseStream, timeoutCts.Token);
        }
        catch (Exception ex)
        {
            return new SetupStdioSmokeResult(false, null, null, [], ex.Message);
        }
        finally
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore cleanup races.
            }
        }
    }

    public static async Task<SetupStdioSmokeResult> ExecuteStdioProtocolAsync(Stream stdin, Stream stdout, CancellationToken ct)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var writer = new StreamWriter(stdin, utf8NoBom, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
        using var reader = new StreamReader(stdout, utf8NoBom, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        const string initReq = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"casesnap-setup","version":"1.0.0"}}}""";
        const string initializedNotif = """{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""";
        const string listToolsReq = """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""";

        await writer.WriteLineAsync(initReq.AsMemory(), ct);
        var initLine = await ReadJsonRpcResponseLineAsync(reader, expectedId: 1, ct);
        if (initLine is null)
        {
            return new SetupStdioSmokeResult(false, null, null, [], "No JSON-RPC initialize response received over stdio.");
        }

        string? serverName = null;
        string? serverVersion = null;
        using (var initDoc = JsonDocument.Parse(initLine))
        {
            if (initDoc.RootElement.TryGetProperty("error", out var err))
            {
                return new SetupStdioSmokeResult(false, null, null, [], $"initialize error: {err}");
            }
            if (initDoc.RootElement.TryGetProperty("result", out var res) && res.TryGetProperty("serverInfo", out var info))
            {
                serverName = info.TryGetProperty("name", out var n) ? n.GetString() : null;
                serverVersion = info.TryGetProperty("version", out var v) ? v.GetString() : null;
            }
        }

        await writer.WriteLineAsync(initializedNotif.AsMemory(), ct);
        await writer.WriteLineAsync(listToolsReq.AsMemory(), ct);

        var toolsLine = await ReadJsonRpcResponseLineAsync(reader, expectedId: 2, ct);
        if (toolsLine is null)
        {
            return new SetupStdioSmokeResult(false, serverName, serverVersion, [], "No JSON-RPC tools/list response received over stdio.");
        }

        var tools = new List<string>();
        using (var toolsDoc = JsonDocument.Parse(toolsLine))
        {
            if (toolsDoc.RootElement.TryGetProperty("error", out var err))
            {
                return new SetupStdioSmokeResult(false, serverName, serverVersion, [], $"tools/list error: {err}");
            }
            if (toolsDoc.RootElement.TryGetProperty("result", out var res) &&
                res.TryGetProperty("tools", out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameProp) && nameProp.GetString() is string toolName)
                    {
                        tools.Add(toolName);
                    }
                }
            }
        }

        var missing = Setup.ExpectedToolNames.Where(t => !tools.Contains(t, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            return new SetupStdioSmokeResult(false, serverName, serverVersion, tools, $"Missing required MCP tools: {string.Join(", ", missing)}");
        }

        return new SetupStdioSmokeResult(true, serverName ?? Setup.DefaultServerName, serverVersion ?? "1.0.0", tools, null);
    }

    private static async Task<string?> ReadJsonRpcResponseLineAsync(StreamReader reader, int expectedId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) return null;
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('{')) continue;

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.TryGetProperty("id", out var idEl) &&
                    idEl.ValueKind == JsonValueKind.Number &&
                    idEl.TryGetInt32(out var idVal) &&
                    idVal == expectedId)
                {
                    return trimmed;
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON lines if any stray text appears.
            }
        }

        return null;
    }

    private static Task WriteAtomicTextAsync(string path, string content, CancellationToken ct) =>
        Setup.WriteTextAtomicAsync(path, content, ct);
}
