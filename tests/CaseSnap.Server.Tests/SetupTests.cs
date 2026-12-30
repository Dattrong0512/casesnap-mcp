using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using CaseSnap.Server.Services;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _homeDir;
    private readonly string _dataDir;
    private readonly string _binPath;
    private readonly string _playwrightCacheDir;

    public SetupTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "casesnap-setup-tests", Guid.NewGuid().ToString("N"));
        _homeDir = Path.Combine(_sandboxRoot, "home");
        _dataDir = Path.Combine(_sandboxRoot, "data");
        _playwrightCacheDir = Path.Combine(_sandboxRoot, "ms-playwright");
        var binDir = Path.Combine(_sandboxRoot, "bin");
        Directory.CreateDirectory(_homeDir);
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_playwrightCacheDir);
        Directory.CreateDirectory(binDir);
        _binPath = Path.Combine(binDir, "CaseSnap.Server.exe");
        File.WriteAllText(_binPath, "stub-binary-marker");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandboxRoot))
            {
                Directory.Delete(_sandboxRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup locks.
        }
    }

    private void SeedCachedChromium()
    {
        var chromeDir = Path.Combine(_playwrightCacheDir, "chromium_headless_shell-1260", "chrome-headless-shell-win64");
        Directory.CreateDirectory(chromeDir);
        File.WriteAllText(Path.Combine(chromeDir, "chrome-headless-shell.exe"), "chromium-binary");
        File.WriteAllText(Path.Combine(chromeDir, "chrome-headless-shell"), "chromium-binary");
        var media = Directory.CreateDirectory(Path.Combine(_playwrightCacheDir, "ffmpeg-1013")).FullName;
        foreach (var file in new[] { "ffmpeg-win64.exe", "ffmpeg-linux", "ffmpeg-mac" })
            File.WriteAllText(Path.Combine(media, file), "ffmpeg");
    }

    private static SetupStdioSmokeResult HealthySmoke() =>
        new(true, "casesnap-mcp", "1.0.0", Setup.ExpectedToolNames.ToList(), null);

    private SetupRuntime CreateRuntime(
        OSPlatform? platform = null,
        bool isDesktop = true,
        HashSet<string>? pathTools = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<SetupProcessResult>>? processRunner = null,
        Func<string[], Task<int>>? playwrightInstaller = null,
        Func<string, CancellationToken, Task>? modelInstaller = null,
        Func<CancellationToken, Task<string>>? ensureHost = null,
        Func<CancellationToken, Task<string>>? pairUrl = null,
        Func<CancellationToken, Task>? stopHost = null,
        Func<string, string, CancellationToken, Task<SetupStdioSmokeResult>>? stdioSmoke = null,
        List<string>? openedUrls = null,
        TextReader? input = null,
        TextWriter? output = null)
    {
        var tools = pathTools ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var envVars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["CaseSnap__DataDirectory"] = _dataDir,
            ["PLAYWRIGHT_BROWSERS_PATH"] = _playwrightCacheDir,
            ["LOCALAPPDATA"] = Path.Combine(_homeDir, "AppData", "Local"),
            ["APPDATA"] = Path.Combine(_homeDir, "AppData", "Roaming"),
            ["XDG_CONFIG_HOME"] = Path.Combine(_homeDir, ".config"),
            ["XDG_DATA_HOME"] = Path.Combine(_homeDir, ".local", "share"),
            ["DISPLAY"] = isDesktop ? ":0" : null
        };

        return new SetupRuntime
        {
            Platform = platform ?? OSPlatform.Windows,
            Architecture = Architecture.X64,
            HomeDirectory = _homeDir,
            BinaryPath = _binPath,
            IsDesktopSession = isDesktop,
            IsInteractive = input is not null,
            Input = input ?? TextReader.Null,
            Output = output ?? new StringWriter(),
            GetEnv = key => envVars.TryGetValue(key, out var val) ? val : null,
            FindOnPath = name => tools.Contains(name) ? Path.Combine(_sandboxRoot, "tools", name) : null,
            RunProcessAsync = processRunner ?? ((_, _, _) => Task.FromResult(new SetupProcessResult(0, "", ""))),
            InstallPlaywrightChromiumAsync = playwrightInstaller ?? (_ => Task.FromResult(0)),
            SmokeChromiumAsync = _ => Task.CompletedTask,
            InstallE5ModelAsync = modelInstaller ?? ((dataRoot, _) =>
            {
                var modelsDir = Path.Combine(dataRoot, "models", "multilingual-e5-small");
                Directory.CreateDirectory(modelsDir);
                File.WriteAllText(Path.Combine(modelsDir, "model.onnx"), "e5");
                return Task.CompletedTask;
            }),
            InspectE5Model = dataRoot =>
            {
                var onnx = Directory.Exists(Path.Combine(dataRoot, "models"))
                    ? Directory.EnumerateFiles(Path.Combine(dataRoot, "models"), "*.onnx", SearchOption.AllDirectories).FirstOrDefault()
                    : null;
                return onnx is not null
                    ? new SetupComponentCheck(true, true, "Installed", onnx, "Test model present.")
                    : Setup.InspectModelReal(dataRoot);
            },
            EnsureHostAsync = ensureHost ?? (_ => Task.FromResult("http://127.0.0.1:5278")),
            PairUrlAsync = pairUrl ?? (_ => Task.FromResult("http://127.0.0.1:5278/pair?token=onetime")),
            StopHostAsync = stopHost ?? (_ => Task.CompletedTask),
            RunStdioSmokeAsync = stdioSmoke ?? ((_, _, _) => Task.FromResult(HealthySmoke())),
            OpenBrowser = url => openedUrls?.Add(url)
        };
    }

    [Fact]
    public async Task UninstallRejectsForeignDataBeforeAnySideEffectAndReportsCancellation()
    {
        var precious = Path.Combine(_dataDir, "unrelated");
        File.WriteAllText(precious, "keep");
        var touched = false;
        var runtime = CreateRuntime(stopHost: _ => { touched = true; return Task.CompletedTask; });
        Assert.NotEqual(0, await Setup.RunAsync(["uninstall", "--yes", "--delete-data"], runtime));
        Assert.False(touched);
        Assert.Equal("keep", File.ReadAllText(precious));
        Assert.Equal(0, await Setup.RunAsync(["uninstall"], CreateRuntime(input: new StringReader("n\n"))));
    }

    [Fact]
    public async Task SetupAndUninstallNeverReplaceForeignAutostartOrRemoveUnmanagedCli()
    {
        SeedCachedChromium();
        var calls = new List<string>();
        var runtime = CreateRuntime(pathTools: ["codex"], processRunner: (file, args, _) =>
        {
            calls.Add(args[0]);
            return Task.FromResult(new SetupProcessResult(0, "CaseSnapMcp    REG_SZ    OtherApp.exe", ""));
        });
        Assert.NotEqual(0, await Setup.RunAsync(["setup", "--clients", "none", "--no-open", "--skip-model"], runtime));
        await Setup.RunAsync(["uninstall", "--yes"], runtime);
        Assert.DoesNotContain(calls, c => c is "add" or "delete" or "remove");
        // Foreign casesnap-mcp path must never be treated as owned by this binary.
        var foreignCursor = Path.Combine(_homeDir, ".cursor", "mcp.json");
        Directory.CreateDirectory(Path.GetDirectoryName(foreignCursor)!);
        var foreignBin = Path.Combine(_sandboxRoot, "other", "casesnap-mcp", "app", "CaseSnap.Server.exe");
        File.WriteAllText(foreignCursor, System.Text.Json.JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["casesnap-mcp"] = new { command = foreignBin, args = new[] { "stdio" } }
            }
        }));
        var codexCfg = Path.Combine(_homeDir, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(codexCfg)!);
        File.WriteAllText(codexCfg, $"[mcp_servers.casesnap-mcp]\ncommand = '{foreignBin}'\n");
        var cliCalls = new List<string>();
        var foreignRuntime = CreateRuntime(pathTools: ["codex", "claude", "gemini", "agy"], processRunner: (file, args, _) =>
        {
            if (args.Contains("remove")) cliCalls.Add($"{file}:{string.Join(' ', args)}");
            return Task.FromResult(new SetupProcessResult(0, "", ""));
        });
        await Setup.RunAsync(["uninstall", "--yes"], foreignRuntime);
        Assert.Empty(cliCalls);
        Assert.Contains(foreignBin.Replace("\\", "\\\\"), File.ReadAllText(foreignCursor));
        var desktop = Path.Combine(_homeDir, ".config", "autostart", "casesnap-mcp.desktop");
        Directory.CreateDirectory(Path.GetDirectoryName(desktop)!);
        File.WriteAllText(desktop, "Exec=someone-else");
        runtime = CreateRuntime(platform: OSPlatform.Linux);
        Assert.NotEqual(0, await Setup.RunAsync(["setup", "--clients", "none", "--no-open", "--skip-model"], runtime));
        await Setup.RunAsync(["uninstall", "--yes"], runtime);
        Assert.Equal("Exec=someone-else", File.ReadAllText(desktop));
    }

    [Fact]
    public async Task HeadlessSetupWithoutChoicesDoesNotEditClientsAndCustomCodexHomeProtectsConflicts()
    {
        var calls = new List<string>();
        var runtime = CreateRuntime(isDesktop: false, pathTools: ["codex"], processRunner: (file, args, _) =>
        {
            calls.Add(file);
            return Task.FromResult(new SetupProcessResult(0, "", ""));
        });
        Assert.NotEqual(0, await Setup.RunAsync(["setup"], runtime));
        Assert.Empty(calls);
        var custom = Directory.CreateDirectory(Path.Combine(_homeDir, "custom codex")).FullName;
        File.WriteAllText(Path.Combine(custom, "config.toml"), "[mcp_servers.casesnap-mcp]\ncommand = '/other/CaseSnap.Server'\n");
        var customRuntime = runtime with { GetEnv = k => k == "CODEX_HOME" ? custom : runtime.GetEnv(k) };
        Assert.NotEqual(0, await Setup.RunAsync(["connect", "--clients", "codex", "--no-open"], customRuntime));
        Assert.DoesNotContain("codex", calls);
    }

    [Fact]
    public async Task WindowsNpmCmdSupportsSpacedPathsAndRejectsUnsafeArguments()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cmd = Path.Combine(_sandboxRoot, "test client.cmd");
        File.WriteAllText(cmd, "@echo off\r\necho %~1\r\n");
        var runner = SetupRuntime.Default.RunProcessAsync;
        var ok = await runner(cmd, ["a b"], default);
        Assert.Equal(0, ok.ExitCode);
        Assert.Equal("a b", ok.StdOut.Trim());
        var bad = await runner(cmd, ["a\" & echo unexpected"], default);
        Assert.NotEqual(0, bad.ExitCode);
        Assert.Empty(bad.StdOut);
    }

    [Fact]
    public async Task OldChromiumOrMissingFfmpegNeverClaimsReady()
    {
        var old = Directory.CreateDirectory(Path.Combine(_playwrightCacheDir, "chromium-1169")).FullName;
        File.WriteAllText(Path.Combine(old, "chrome.exe"), "old");
        var installs = 0;
        var runtime = CreateRuntime(playwrightInstaller: _ => { installs++; return Task.FromResult(1); });
        string[] args = ["setup", "--clients", "none", "--no-autostart", "--skip-model", "--no-open"];
        Assert.NotEqual(0, await Setup.RunAsync(args, runtime));
        SeedCachedChromium();
        Directory.Delete(Path.Combine(_playwrightCacheDir, "ffmpeg-1013"), recursive: true);
        Assert.NotEqual(0, await Setup.RunAsync(args, runtime));
        Assert.Equal(2, installs);
    }

    [Fact]
    public async Task UnattendedSetup_NoAutostartClientsNoneNoOpenSkipModel_SucceedsWithoutSideEffects()
    {
        SeedCachedChromium();
        var processCalls = new List<(string File, string[] Args)>();
        var openedUrls = new List<string>();
        var modelCalled = false;
        var playwrightCalled = false;
        var output = new StringWriter();

        var runtime = CreateRuntime(
            pathTools: ["claude", "codex", "gemini", "code", "agy"],
            processRunner: (file, args, _) =>
            {
                processCalls.Add((file, args.ToArray()));
                return Task.FromResult(new SetupProcessResult(0, "ok", ""));
            },
            playwrightInstaller: _ =>
            {
                playwrightCalled = true;
                return Task.FromResult(0);
            },
            modelInstaller: (_, _) =>
            {
                modelCalled = true;
                return Task.CompletedTask;
            },
            openedUrls: openedUrls,
            output: output);

        var exitCode = await Setup.RunAsync(
            ["setup", "--no-autostart", "--clients", "none", "--no-open", "--skip-model"],
            runtime);

        Assert.Equal(0, exitCode);
        Assert.False(modelCalled);
        Assert.False(playwrightCalled);
        Assert.Empty(openedUrls);
        Assert.DoesNotContain(processCalls, c => c.File.Contains("reg", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(processCalls, c => c.Args.Contains("mcp"));

        var statePath = Path.Combine(_dataDir, "setup-state.json");
        Assert.True(File.Exists(statePath));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(statePath));
        Assert.Equal(typeof(Setup).Assembly.GetName().Version!.ToString(3), doc.RootElement.GetProperty("version").GetString());
        Assert.False(doc.RootElement.GetProperty("autostartEnabled").GetBoolean());
        Assert.Equal(_binPath, doc.RootElement.GetProperty("binaryPath").GetString());
    }

    [Fact]
    public async Task Setup_DefaultAutostart_RegistersWindowsHkcuRunAndFailsHonestyCheckWhenBlocked()
    {
        SeedCachedChromium();
        var regCalls = new List<string[]>();
        var runtime = CreateRuntime(
            platform: OSPlatform.Windows,
            processRunner: (file, args, _) =>
            {
                if (file.Equals("reg.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("reg", StringComparison.OrdinalIgnoreCase))
                {
                    regCalls.Add(args.ToArray());
                }
                return Task.FromResult(new SetupProcessResult(0, "The operation completed successfully.", ""));
            });

        var exitCode = await Setup.RunAsync(
            ["setup", "--clients", "none", "--no-open", "--skip-model"],
            runtime);

        Assert.Equal(0, exitCode);
        Assert.Contains(regCalls, a =>
            a.Contains("add") &&
            a.Any(x => x.Contains(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", StringComparison.OrdinalIgnoreCase)) &&
            a.Contains("CaseSnapMcp") &&
            a.Any(x => x.Contains(_binPath) && x.Contains("host")));

        // Verify blocked autostart reports Failed/Pending even when host is running.
        var blockedOut = new StringWriter();
        var blockedRuntime = CreateRuntime(
            platform: OSPlatform.Windows,
            processRunner: (file, _, _) =>
            {
                if (file.Contains("reg", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new SetupProcessResult(1, "", "ERROR: Access is denied."));
                }
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            },
            output: blockedOut);

        var blockedExit = await Setup.RunAsync(
            ["setup", "--clients", "none", "--no-open", "--skip-model"],
            blockedRuntime);

        Assert.NotEqual(0, blockedExit);
        Assert.Contains("Failed", blockedOut.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Setup_AutostartCrossPlatform_MacOsLinuxDesktopAndLinuxHeadless()
    {
        SeedCachedChromium();
        // macOS LaunchAgent
        var macCommands = new List<(string File, string[] Args)>();
        var macRuntime = CreateRuntime(
            platform: OSPlatform.OSX,
            processRunner: (file, args, _) =>
            {
                macCommands.Add((file, args.ToArray()));
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            });
        Assert.Equal(0, await Setup.RunAsync(["setup", "--clients", "none", "--no-open", "--skip-model"], macRuntime));
        var plistPath = Path.Combine(_homeDir, "Library", "LaunchAgents", "io.casesnap.mcp.plist");
        Assert.True(File.Exists(plistPath));
        var plistContent = await File.ReadAllTextAsync(plistPath);
        Assert.Contains("io.casesnap.mcp", plistContent);
        Assert.Contains(_binPath, plistContent);
        Assert.Contains("<string>host</string>", plistContent);

        // Linux Desktop XDG Autostart
        var linuxDesktopRuntime = CreateRuntime(platform: OSPlatform.Linux, isDesktop: true);
        Assert.Equal(0, await Setup.RunAsync(["setup", "--clients", "none", "--no-open", "--skip-model"], linuxDesktopRuntime));
        var desktopPath = Path.Combine(_homeDir, ".config", "autostart", "casesnap-mcp.desktop");
        Assert.True(File.Exists(desktopPath));
        var desktopContent = await File.ReadAllTextAsync(desktopPath);
        Assert.Contains("Terminal=false", desktopContent);
        Assert.Contains(_binPath, desktopContent);
        Assert.Contains("host", desktopContent);

        // Linux Headless systemd user service
        var sysdCalls = new List<(string File, string[] Args)>();
        var linuxHeadlessRuntime = CreateRuntime(
            platform: OSPlatform.Linux,
            isDesktop: false,
            pathTools: ["systemctl"],
            processRunner: (file, args, _) =>
            {
                sysdCalls.Add((file, args.ToArray()));
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            });
        Assert.Equal(0, await Setup.RunAsync(["setup", "--clients", "none", "--no-open", "--skip-model"], linuxHeadlessRuntime));
        var servicePath = Path.Combine(_homeDir, ".config", "systemd", "user", "casesnap-mcp.service");
        Assert.True(File.Exists(servicePath));
        var serviceContent = await File.ReadAllTextAsync(servicePath);
        Assert.Contains("ExecStart=", serviceContent);
        Assert.Contains(_binPath, serviceContent);
        Assert.Contains(sysdCalls, c => c.File == "systemctl" && c.Args.Contains("--user") && c.Args.Contains("enable"));
    }

    [Fact]
    public async Task Connect_RegistersAllSixClientsSelectivelyWithExactCommandsAndBackups()
    {
        SeedCachedChromium();
        // Seed existing Cursor & VS Code configs with another server that MUST be preserved.
        var cursorDir = Path.Combine(_homeDir, ".cursor");
        Directory.CreateDirectory(cursorDir);
        var cursorConfigPath = Path.Combine(cursorDir, "mcp.json");
        await File.WriteAllTextAsync(cursorConfigPath, """
        {
          "mcpServers": {
            "other-tool": { "command": "/usr/local/bin/other", "args": [] }
          }
        }
        """);

        var vscodeDir = Path.Combine(_homeDir, "AppData", "Roaming", "Code", "User");
        Directory.CreateDirectory(vscodeDir);
        var vscodeConfigPath = Path.Combine(vscodeDir, "mcp.json");
        await File.WriteAllTextAsync(vscodeConfigPath, """
        {
          "servers": {
            "existing-vscode-mcp": { "type": "stdio", "command": "npx", "args": ["-y", "foo"] }
          }
        }
        """);

        var cliCalls = new List<(string File, string[] Args)>();
        var runtime = CreateRuntime(
            pathTools: ["claude", "codex", "gemini", "cursor", "code", "agy"],
            processRunner: (file, args, _) =>
            {
                cliCalls.Add((file, args.ToArray()));
                if (file == "code" && args.Contains("--help"))
                {
                    return Task.FromResult(new SetupProcessResult(0, "--add-mcp <json>", ""));
                }
                return Task.FromResult(new SetupProcessResult(0, "Added", ""));
            });

        var exitCode = await Setup.RunAsync(
            ["connect", "--clients", "claude,codex,gemini,cursor,vscode,agy", "--no-open"],
            runtime);

        Assert.Equal(0, exitCode);

        // Verify exact CLI invocations for CLI-managed clients including agy
        Assert.Contains(cliCalls, c => c.File == "agy" &&
            c.Args.SequenceEqual(["mcp", "add", "casesnap-mcp", _binPath, "stdio"]));
        Assert.Contains(cliCalls, c => c.File == "claude" &&
            c.Args.Contains("mcp") && c.Args.Contains("add") && c.Args.Contains("user") && c.Args.Contains(_binPath) && c.Args.Contains("stdio"));
        Assert.Contains(cliCalls, c => c.File == "codex" &&
            c.Args.Contains("mcp") && c.Args.Contains("add") && c.Args.Contains("casesnap-mcp") && c.Args.Contains(_binPath) && c.Args.Contains("stdio"));
        Assert.Contains(cliCalls, c => c.File == "gemini" &&
            c.Args.Contains("mcp") && c.Args.Contains("add") && c.Args.Contains("user") && c.Args.Contains(_binPath) && c.Args.Contains("stdio"));
        Assert.Contains(cliCalls, c => c.File == "code" &&
            c.Args.Contains("--add-mcp") && c.Args.Any(a => a.Contains("casesnap-mcp") && a.Contains("stdio")));

        // Verify Cursor JSON merged safely without losing other-tool and without auto-trust flags
        var cursorJson = await File.ReadAllTextAsync(cursorConfigPath);
        using var cursorDoc = JsonDocument.Parse(cursorJson);
        var servers = cursorDoc.RootElement.GetProperty("mcpServers");
        Assert.True(servers.TryGetProperty("other-tool", out _));
        Assert.True(servers.TryGetProperty("casesnap-mcp", out var cs));
        Assert.Equal(_binPath, cs.GetProperty("command").GetString());
        Assert.Equal("stdio", cs.GetProperty("args")[0].GetString());
        Assert.False(cs.TryGetProperty("autoApprove", out _));
        Assert.False(cs.TryGetProperty("alwaysAllow", out _));

        // Verify backups were created before editing
        var backupDir = Path.Combine(_dataDir, "backups");
        Assert.True(Directory.Exists(backupDir));
        Assert.NotEmpty(Directory.GetFiles(backupDir, "*cursor*"));
    }

    [Fact]
    public async Task Connect_ProtectsConflictsAndCorruptJson_AndDoesNotRollbackOtherClients()
    {
        SeedCachedChromium();
        // Cursor has a conflicting entry named casesnap-mcp pointing elsewhere
        var cursorDir = Path.Combine(_homeDir, ".cursor");
        Directory.CreateDirectory(cursorDir);
        var cursorConfigPath = Path.Combine(cursorDir, "mcp.json");
        var originalCursorJson = """
        {
          "mcpServers": {
            "casesnap-mcp": { "command": "/some/other/binary", "args": ["serve"] }
          }
        }
        """;
        await File.WriteAllTextAsync(cursorConfigPath, originalCursorJson);

        // VS Code has corrupt JSON (and no --add-mcp support so it tries JSON merge)
        var vscodeDir = Path.Combine(_homeDir, "AppData", "Roaming", "Code", "User");
        Directory.CreateDirectory(vscodeDir);
        var vscodeConfigPath = Path.Combine(vscodeDir, "mcp.json");
        const string corruptJson = "{ broken json :::";
        await File.WriteAllTextAsync(vscodeConfigPath, corruptJson);

        var agyRegistered = false;
        var runtime = CreateRuntime(
            pathTools: ["cursor", "code", "agy"],
            processRunner: (file, args, _) =>
            {
                if (file == "agy" && args.SequenceEqual(["mcp", "add", "casesnap-mcp", _binPath, "stdio"]))
                {
                    agyRegistered = true;
                    return Task.FromResult(new SetupProcessResult(0, "ok", ""));
                }
                if (file == "code" && args.Contains("--help"))
                {
                    return Task.FromResult(new SetupProcessResult(0, "no mcp flag", ""));
                }
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            });

        var output = new StringWriter();
        runtime = runtime with { Output = output };

        var exitCode = await Setup.RunAsync(
            ["connect", "--clients", "cursor,vscode,agy", "--no-open"],
            runtime);

        // Non-zero because cursor conflicted and vscode had corrupt JSON
        Assert.NotEqual(0, exitCode);
        // Neither conflicting nor corrupt file was overwritten
        Assert.Equal(originalCursorJson, await File.ReadAllTextAsync(cursorConfigPath));
        Assert.Equal(corruptJson, await File.ReadAllTextAsync(vscodeConfigPath));
        // agy still succeeded and was NOT rolled back
        Assert.True(agyRegistered);

        // Now connect cursor with alternate name --name casesnap-alt succeeds without overwriting original
        var altExit = await Setup.RunAsync(
            ["connect", "--clients", "cursor", "--name", "casesnap-alt", "--no-open"],
            runtime);
        Assert.Equal(0, altExit);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(cursorConfigPath));
        Assert.Equal("/some/other/binary", doc.RootElement.GetProperty("mcpServers").GetProperty("casesnap-mcp").GetProperty("command").GetString());
        Assert.Equal(_binPath, doc.RootElement.GetProperty("mcpServers").GetProperty("casesnap-alt").GetProperty("command").GetString());
    }

    [Fact]
    public async Task Setup_InstallsMissingChromiumAndE5Model_ReusesWhenCached()
    {
        var playwrightArgs = new List<string[]>();
        var modelRoots = new List<string>();
        var runtime = CreateRuntime(
            playwrightInstaller: args =>
            {
                playwrightArgs.Add(args);
                SeedCachedChromium();
                return Task.FromResult(0);
            },
            modelInstaller: (dataRoot, _) =>
            {
                modelRoots.Add(dataRoot);
                var modelsDir = Path.Combine(dataRoot, "models", "multilingual-e5-small");
                Directory.CreateDirectory(modelsDir);
                File.WriteAllText(Path.Combine(modelsDir, "model.onnx"), "e5");
                return Task.CompletedTask;
            });

        var firstExit = await Setup.RunAsync(["setup", "--no-autostart", "--clients", "none", "--no-open"], runtime);
        Assert.Equal(0, firstExit);
        Assert.Single(playwrightArgs);
        Assert.Equal(["install", "chromium"], playwrightArgs[0]);
        Assert.Single(modelRoots);
        Assert.Equal(_dataDir, modelRoots[0]);

        // Second run via repair reuses cached Chromium (does not re-run Playwright install)
        var secondExit = await Setup.RunAsync(["repair", "--no-autostart", "--clients", "none", "--no-open"], runtime);
        Assert.Equal(0, secondExit);
        Assert.Single(playwrightArgs); // still 1: reused cache!
    }

    [Fact]
    public async Task StdioSmokeHandshake_VerifiesInitializeAndAllTwelveTools()
    {
        // Use a real child process? Better: test Setup.RunStdioHandshakeAsync against an in-memory pipe stream pair
        // speaking real newline-delimited JSON-RPC 2.0 to prove zero mocking of protocol framing & validation.
        var toolListJson = JsonSerializer.Serialize(
            Setup.ExpectedToolNames.Select(n => new { name = n, description = n }));

        var serverOutput = new MemoryStream();
        await using (var writer = new StreamWriter(serverOutput, leaveOpen: true))
        {
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-03-26","serverInfo":{"name":"casesnap-mcp","version":"1.0.0"}}}""");
            await writer.WriteLineAsync($"{{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{{\"tools\":{toolListJson}}}}}");
            await writer.FlushAsync();
        }
        serverOutput.Position = 0;
        var serverInput = new MemoryStream();

        var result = await Setup.ExecuteStdioProtocolAsync(serverInput, serverOutput, CancellationToken.None);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("casesnap-mcp", result.ServerName);
        Assert.Equal(12, result.Tools.Count);
        Assert.Contains("update_coverage", result.Tools);

        serverInput.Position = 0;
        var sentText = await new StreamReader(serverInput).ReadToEndAsync();
        Assert.Contains("\"method\":\"initialize\"", sentText);
        Assert.Contains("\"method\":\"notifications/initialized\"", sentText);
        Assert.Contains("\"method\":\"tools/list\"", sentText);

        // Missing tools must fail validation
        var incompleteOutput = new MemoryStream();
        await using (var writer = new StreamWriter(incompleteOutput, leaveOpen: true))
        {
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-03-26","serverInfo":{"name":"casesnap-mcp","version":"1.0.0"}}}""");
            await writer.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"result":{"tools":[{"name":"create_run"}]}}""");
            await writer.FlushAsync();
        }
        incompleteOutput.Position = 0;

        var failedResult = await Setup.ExecuteStdioProtocolAsync(new MemoryStream(), incompleteOutput, CancellationToken.None);
        Assert.False(failedResult.Succeeded);
        Assert.Contains("missing", failedResult.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Doctor_OutputsJsonDiagnosticsAndReflectsHealth()
    {
        SeedCachedChromium();
        var modelsDir = Path.Combine(_dataDir, "models", "multilingual-e5-small");
        Directory.CreateDirectory(modelsDir);
        await File.WriteAllTextAsync(Path.Combine(modelsDir, "model.onnx"), "e5");

        var output = new StringWriter();
        var runtime = CreateRuntime(
            pathTools: ["agy", "claude"],
            output: output);

        var exitCode = await Setup.RunAsync(["doctor", "--json"], runtime);

        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(output.ToString());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("chromium").GetProperty("installed").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("model").GetProperty("installed").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("stdioSmoke").GetProperty("succeeded").GetBoolean());
        Assert.Equal(6, doc.RootElement.GetProperty("clients").GetArrayLength());
    }

    [Fact]
    public async Task Uninstall_RemovesOnlyManagedEntriesAndAutostart_PreservesDataByDefault_PurgesOnlyOnRequest()
    {
        SeedCachedChromium();
        var cursorDir = Path.Combine(_homeDir, ".cursor");
        Directory.CreateDirectory(cursorDir);
        var cursorConfigPath = Path.Combine(cursorDir, "mcp.json");
        await File.WriteAllTextAsync(cursorConfigPath, JsonSerializer.Serialize(new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["other-tool"] = new { command = "/usr/bin/other", args = Array.Empty<string>() },
                ["casesnap-mcp"] = new { command = _binPath, args = new[] { "stdio" } }
            }
        }));

        File.WriteAllText(Path.Combine(_dataDir, ".casesnap-data"), "casesnap-mcp/v1");
        var evidenceFile = Path.Combine(_dataDir, "projects", "p1", "evidence.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(evidenceFile)!);
        await File.WriteAllTextAsync(evidenceFile, "important-evidence");

        var stopCalled = false;
        var regDeleted = false;
        var runtime = CreateRuntime(
            platform: OSPlatform.Windows,
            pathTools: ["cursor"],
            processRunner: (file, args, _) =>
            {
                if (file.Contains("reg", StringComparison.OrdinalIgnoreCase) && args.Contains("delete"))
                {
                    regDeleted = true;
                }
                if (args.Contains("query"))
                    return Task.FromResult(new SetupProcessResult(0, $"CaseSnapMcp    REG_SZ    \"{_binPath}\" host --detached", ""));
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            },
            stopHost: _ =>
            {
                stopCalled = true;
                return Task.CompletedTask;
            });

        // Default uninstall keeps data!
        var exitCode = await Setup.RunAsync(["uninstall", "--yes"], runtime);
        Assert.Equal(0, exitCode);
        Assert.True(stopCalled);
        Assert.True(regDeleted);
        Assert.True(File.Exists(evidenceFile));

        using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(cursorConfigPath)))
        {
            var servers = doc.RootElement.GetProperty("mcpServers");
            Assert.True(servers.TryGetProperty("other-tool", out _));
            Assert.False(servers.TryGetProperty("casesnap-mcp", out _));
        }

        // Now place a user-modified entry pointing to another binary; uninstall MUST NOT delete it!
        await File.WriteAllTextAsync(cursorConfigPath, """
        {
          "mcpServers": {
            "casesnap-mcp": { "command": "/custom/user/server", "args": [] }
          }
        }
        """);
        var purgeExit = await Setup.RunAsync(["uninstall", "--yes", "--delete-data"], runtime);
        Assert.Equal(0, purgeExit);
        Assert.False(Directory.Exists(_dataDir));
        using (var doc2 = JsonDocument.Parse(await File.ReadAllTextAsync(cursorConfigPath)))
        {
            Assert.True(doc2.RootElement.GetProperty("mcpServers").TryGetProperty("casesnap-mcp", out _));
        }
    }

    [Fact]
    public async Task DesktopWebSetupUi_RequiresTokenServesWizardAndAppliesSelections()
    {
        SeedCachedChromium();
        var cursorDir = Path.Combine(_homeDir, ".cursor");
        Directory.CreateDirectory(cursorDir);
        var cursorConfigPath = Path.Combine(cursorDir, "mcp.json");
        await File.WriteAllTextAsync(cursorConfigPath, """{"mcpServers":{}}""");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        string? capturedUrl = null;
        var urlReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runtime = CreateRuntime(
            isDesktop: true,
            pathTools: ["cursor"],
            openedUrls: null,
            output: new StringWriter());
        runtime = runtime with
        {
            IsInteractive = false,
            OpenBrowser = url =>
            {
                capturedUrl = url;
                urlReady.TrySetResult(url);
            }
        };

        var wizardTask = Setup.RunAsync(["setup"], runtime, cts.Token);
        var setupUrl = await urlReady.Task.WaitAsync(cts.Token);
        Assert.NotNull(capturedUrl);
        Assert.StartsWith("http://127.0.0.1:", setupUrl);
        Assert.Contains("token=", setupUrl);

        using var http = new HttpClient();
        var uri = new Uri(setupUrl);
        var baseUrl = uri.GetLeftPart(UriPartial.Authority);

        // Unauthorized request without token must be rejected
        var unauth = await http.GetAsync($"{baseUrl}/api/state", cts.Token);
        Assert.Equal(HttpStatusCode.Forbidden, unauth.StatusCode);

        // Authorized page renders Install & Connect UI
        var html = await http.GetStringAsync(setupUrl, cts.Token);
        Assert.Contains("Install &amp; Connect", html);
        Assert.Contains("Start casesnap-mcp at sign-in", html);
        Assert.DoesNotContain(".innerHTML", html);
        Assert.Contains("Retry", html);

        // Apply selections via API
        var token = uri.Query.Split("token=")[1];
        var applyResp = await http.PostAsJsonAsync(
            $"{baseUrl}/api/apply?token={token}",
            new { clients = new[] { "cursor" }, autostart = false, skipModel = true },
            cts.Token);
        Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);

        // Complete wizard
        var doneResp = await http.PostAsync($"{baseUrl}/api/done?token={token}", null, cts.Token);
        Assert.Equal(HttpStatusCode.OK, doneResp.StatusCode);

        var exitCode = await wizardTask.WaitAsync(cts.Token);
        Assert.Equal(0, exitCode);

        using var cursorDoc = JsonDocument.Parse(await File.ReadAllTextAsync(cursorConfigPath));
        Assert.True(cursorDoc.RootElement.GetProperty("mcpServers").TryGetProperty("casesnap-mcp", out _));
    }

    [Fact]
    public async Task TerminalInteractiveSetup_AppliesPromptedChoices()
    {
        SeedCachedChromium();
        var agyCalled = false;
        // Answers: clients = "agy", autostart = "n", model = "n", confirm = "y"
        var input = new StringReader("agy\nn\nn\ny\n");
        var output = new StringWriter();
        var runtime = CreateRuntime(
            isDesktop: false,
            pathTools: ["agy"],
            processRunner: (file, args, _) =>
            {
                if (file == "agy" && args.SequenceEqual(["mcp", "add", "casesnap-mcp", _binPath, "stdio"]))
                {
                    agyCalled = true;
                }
                return Task.FromResult(new SetupProcessResult(0, "ok", ""));
            },
            input: input,
            output: output);

        var exitCode = await Setup.RunAsync(["setup", "--terminal"], runtime);

        Assert.Equal(0, exitCode);
        Assert.True(agyCalled);
        Assert.Contains("AUTH-123", output.ToString());
    }

    [Fact]
    public async Task CodexQuotedTomlConflict_AndLinuxMissingLibsHint_NeverUsesSudo()
    {
        SeedCachedChromium();

        var codexDir = Path.Combine(_homeDir, ".codex");
        Directory.CreateDirectory(codexDir);
        await File.WriteAllTextAsync(Path.Combine(codexDir, "config.toml"), """
        [mcp_servers."casesnap-mcp"]
        command = "/usr/local/bin/unrelated-mcp"
        """);

        var commands = new List<string>();
        var output = new StringWriter();
        var runtime = CreateRuntime(
            platform: OSPlatform.Linux,
            isDesktop: false,
            pathTools: ["codex", "ldd"],
            processRunner: (file, args, _) =>
            {
                commands.Add(file);
                if (file == "ldd")
                {
                    return Task.FromResult(new SetupProcessResult(0, "libnss3.so => not found", ""));
                }
                return Task.FromResult(new SetupProcessResult(0, "", ""));
            },
            output: output);

        var exitCode = await Setup.RunAsync(["repair", "--no-autostart", "--clients", "codex", "--no-open", "--skip-model"], runtime);

        Assert.NotEqual(0, exitCode); // conflict on codex
        Assert.DoesNotContain("sudo", commands, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Missing Linux shared libraries", output.ToString());
        Assert.Contains("Conflict", output.ToString());
    }
}
