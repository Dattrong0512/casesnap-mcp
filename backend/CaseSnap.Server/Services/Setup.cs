using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaseSnap.Server.Options;

namespace CaseSnap.Server.Services;

public sealed record SetupProcessResult(int ExitCode, string StdOut, string StdErr);

public sealed record SetupStdioSmokeResult(
    bool Succeeded,
    string? ServerName,
    string? ServerVersion,
    List<string> Tools,
    string? Error);

public sealed record SetupAutostartResult(
    string Status,
    string Mechanism,
    string? TargetPath,
    string? Message);

public sealed record SetupComponentCheck(
    bool Installed,
    bool ReusedCache,
    string Status,
    string? Path,
    string? Message);

public sealed record SetupState(
    string Version,
    string BinaryPath,
    string DataDirectory,
    string ServerName,
    bool AutostartEnabled,
    string AutostartStatus,
    List<string> RegisteredClients,
    DateTimeOffset UpdatedAt);

public sealed record SetupExecutionResult(
    int ExitCode,
    string Command,
    string DataDirectory,
    string BinaryPath,
    SetupComponentCheck Chromium,
    SetupComponentCheck Model,
    SetupAutostartResult Autostart,
    string? HostUrl,
    string? PairUrl,
    string? HostError,
    SetupStdioSmokeResult StdioSmoke,
    List<ClientRegistrationResult> Clients);

public sealed record SetupRuntime
{
    public OSPlatform Platform { get; init; } = DetectPlatform();
    public Architecture Architecture { get; init; } = RuntimeInformation.OSArchitecture;
    public string HomeDirectory { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string BinaryPath { get; init; } = ResolveDefaultBinaryPath();
    public bool IsDesktopSession { get; init; } = DetectDesktopSession();
    public bool IsInteractive { get; init; } = !Console.IsInputRedirected;
    public TextReader Input { get; init; } = Console.In;
    public TextWriter Output { get; init; } = Console.Out;
    public Func<string, string?> GetEnv { get; init; } = Environment.GetEnvironmentVariable;
    public Func<string, string?> FindOnPath { get; init; } = FindExecutableOnPath;
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<SetupProcessResult>> RunProcessAsync { get; init; } = RunProcessRealAsync;
    public Func<string[], Task<int>> InstallPlaywrightChromiumAsync { get; init; } = SetupAutostart.InvokePlaywrightMainAsync;
    public Func<CancellationToken, Task> SmokeChromiumAsync { get; init; } = SetupAutostart.SmokeChromiumAsync;
    public Func<string, CancellationToken, Task> InstallE5ModelAsync { get; init; } = E5Model.InstallAsync;
    public Func<string, SetupComponentCheck> InspectE5Model { get; init; } = Setup.InspectModelReal;
    public Func<CancellationToken, Task<string>> EnsureHostAsync { get; init; } = _ => Launcher.EnsureHostAsync();
    public Func<CancellationToken, Task<string>> PairUrlAsync { get; init; } = _ => Launcher.PairUrlAsync();
    public Func<CancellationToken, Task> StopHostAsync { get; init; } = _ => Launcher.StopAsync();
    public Func<string, string, CancellationToken, Task<SetupStdioSmokeResult>> RunStdioSmokeAsync { get; init; } = SetupAutostart.RunRealStdioSmokeAsync;
    public Action<string> OpenBrowser { get; init; } = OpenBrowserDefault;

    public static SetupRuntime Default => new();

    public string ResolveDataDirectory(string? explicitDataDir = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDataDir))
        {
            return Path.GetFullPath(explicitDataDir);
        }

        var envDir = GetEnv("CaseSnap__DataDirectory");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return Path.GetFullPath(envDir);
        }

        if (Platform == DetectPlatform() && string.Equals(HomeDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(CaseSnapOptions.DefaultDataDirectory);
        }

        if (Platform == OSPlatform.Windows)
        {
            var localAppData = GetEnv("LOCALAPPDATA") ?? Path.Combine(HomeDirectory, "AppData", "Local");
            return Path.GetFullPath(Path.Combine(localAppData, "casesnap-mcp"));
        }

        if (Platform == OSPlatform.OSX)
        {
            return Path.GetFullPath(Path.Combine(HomeDirectory, "Library", "Application Support", "casesnap-mcp"));
        }

        var xdgData = GetEnv("XDG_DATA_HOME");
        var linuxBase = !string.IsNullOrWhiteSpace(xdgData)
            ? xdgData
            : Path.Combine(HomeDirectory, ".local", "share");
        return Path.GetFullPath(Path.Combine(linuxBase, "casesnap-mcp"));
    }

    private static OSPlatform DetectPlatform()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return OSPlatform.Windows;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return OSPlatform.OSX;
        return OSPlatform.Linux;
    }

    private static string ResolveDefaultBinaryPath()
    {
        var proc = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(proc))
        {
            return Path.GetFullPath(proc);
        }

        var exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "CaseSnap.Server.exe" : "CaseSnap.Server";
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, exeName));
    }

    private static bool DetectDesktopSession()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return Environment.UserInteractive;
        }

        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
    }

    private static string? FindExecutableOnPath(string name)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;

        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var extensions = isWindows ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? name : name + ext);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }

    private static async Task<SetupProcessResult> RunProcessRealAsync(string fileName, IReadOnlyList<string> args, CancellationToken ct)
    {
        using var proc = new System.Diagnostics.Process();
        proc.StartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (OperatingSystem.IsWindows())
            proc.StartInfo.FileName = Path.IsPathRooted(fileName) ? fileName : FindExecutableOnPath(fileName) ?? fileName;
        if (OperatingSystem.IsWindows() &&
            Path.GetExtension(proc.StartInfo.FileName).ToLowerInvariant() is ".cmd" or ".bat")
        {
            var parts = args.Prepend(proc.StartInfo.FileName).ToList();
            if (parts.Any(p => p.IndexOfAny(['"', '\r', '\n', '%', '&', '|', '<', '>', '^']) >= 0))
                return new SetupProcessResult(-1, "", "Unsafe argument for a Windows command script.");
            proc.StartInfo.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            proc.StartInfo.Arguments = "/d /v:off /s /c \"" + string.Join(" ", parts.Select(p => $"\"{p}\"")) + "\"";
        }
        else foreach (var arg in args) proc.StartInfo.ArgumentList.Add(arg);

        try
        {
            if (!proc.Start())
            {
                return new SetupProcessResult(-1, "", $"Failed to start '{fileName}'.");
            }
        }
        catch (Exception ex)
        {
            return new SetupProcessResult(-1, "", ex.Message);
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return new SetupProcessResult(proc.ExitCode, await stdoutTask, await stderrTask);
    }

    private static void OpenBrowserDefault(string url)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                System.Diagnostics.Process.Start("open", url);
            }
            else
            {
                System.Diagnostics.Process.Start("xdg-open", url);
            }
        }
        catch
        {
            // Caller already prints the URL to terminal as fallback.
        }
    }
}

internal sealed class SetupCliOptions
{
    public string Command { get; set; } = "setup";
    public bool Unattended { get; set; }
    public bool? Autostart { get; set; }
    public bool HasClientsFlag { get; set; }
    public bool ClientsNone { get; set; }
    public bool ClientsAll { get; set; }
    public List<string> SelectedClients { get; } = [];
    public bool NoOpen { get; set; }
    public bool SkipModel { get; set; }
    public bool ForceTerminal { get; set; }
    public bool DeleteData { get; set; }
    public bool JsonOutput { get; set; }
    public string ServerName { get; set; } = Setup.DefaultServerName;
    public string? ExplicitDataDir { get; set; }
}

public static class Setup
{
    public const string DefaultServerName = "casesnap-mcp";
    public const string SamplePrompt =
        "Sử dụng casesnap-mcp để test ticket AUTH-123 trên localhost:5173, tạo test case và thu thập evidence.";

    public static readonly IReadOnlyList<string> ExpectedToolNames =
    [
        "register_pages",
        "sync_pages",
        "search_context",
        "create_run",
        "register_tests",
        "run_browser_test",
        "update_result",
        "update_coverage",
        "get_run",
        "add_evidence",
        "get_evidence",
        "export_report"
    ];

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static Task<int> RunAsync(string[] args) =>
        RunAsync(args, SetupRuntime.Default, CancellationToken.None);

    public static async Task<int> RunAsync(string[] args, SetupRuntime runtime, CancellationToken ct = default)
    {
        var opts = ParseArgs(args ?? []);
        var dataRoot = runtime.ResolveDataDirectory(opts.ExplicitDataDir);

        return opts.Command switch
        {
            "doctor" => await RunDoctorAsync(opts, runtime, dataRoot, ct),
            "uninstall" => await RunUninstallAsync(opts, runtime, dataRoot, ct),
            "setup" or "connect" or "repair" => await RunInstallOrConnectAsync(opts, runtime, dataRoot, ct),
            _ => WriteUsageError(runtime, $"Unknown setup command '{opts.Command}'. Expected: setup, connect, repair, doctor, uninstall.")
        };
    }

    public static Task<SetupStdioSmokeResult> ExecuteStdioProtocolAsync(Stream stdin, Stream stdout, CancellationToken ct = default) =>
        SetupAutostart.ExecuteStdioProtocolAsync(stdin, stdout, ct);

    private static int WriteUsageError(SetupRuntime runtime, string message)
    {
        runtime.Output.WriteLine($"Error: {message}");
        return 2;
    }

    internal static SetupCliOptions ParseArgs(string[] args)
    {
        var opts = new SetupCliOptions();
        var i = 0;

        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            opts.Command = args[0].Trim().ToLowerInvariant();
            i = 1;
        }

        while (i < args.Length)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--unattended":
                case "--yes":
                case "-y":
                    opts.Unattended = true;
                    break;
                case "--no-autostart":
                    opts.Autostart = false;
                    break;
                case "--autostart":
                    opts.Autostart = true;
                    break;
                case "--no-open":
                    opts.NoOpen = true;
                    break;
                case "--skip-model":
                    opts.SkipModel = true;
                    break;
                case "--terminal":
                    opts.ForceTerminal = true;
                    break;
                case "--delete-data":
                case "--purge":
                    opts.DeleteData = true;
                    break;
                case "--json":
                    opts.JsonOutput = true;
                    break;
                case "--clients" when i + 1 < args.Length:
                    ParseClientsValue(args[++i], opts);
                    break;
                case "--name" when i + 1 < args.Length:
                    opts.ServerName = PathSafety.ValidateSafeId(args[++i], "name");
                    break;
                case "--data-dir" when i + 1 < args.Length:
                    opts.ExplicitDataDir = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--clients=", StringComparison.Ordinal))
                    {
                        ParseClientsValue(arg["--clients=".Length..], opts);
                    }
                    else if (arg.StartsWith("--name=", StringComparison.Ordinal))
                    {
                        opts.ServerName = PathSafety.ValidateSafeId(arg["--name=".Length..], "name");
                    }
                    else if (arg.StartsWith("--data-dir=", StringComparison.Ordinal))
                    {
                        opts.ExplicitDataDir = arg["--data-dir=".Length..];
                    }
                    break;
            }
            i++;
        }

        return opts;
    }

    private static void ParseClientsValue(string value, SetupCliOptions opts)
    {
        opts.HasClientsFlag = true;
        var trimmed = value.Trim().ToLowerInvariant();
        if (trimmed == "none")
        {
            opts.ClientsNone = true;
            opts.SelectedClients.Clear();
            return;
        }

        if (trimmed == "all")
        {
            opts.ClientsAll = true;
            opts.SelectedClients.Clear();
            opts.SelectedClients.AddRange(SetupClients.AllClientIds);
            return;
        }

        foreach (var item in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!opts.SelectedClients.Contains(item, StringComparer.OrdinalIgnoreCase))
            {
                opts.SelectedClients.Add(item);
            }
        }
    }

    private static async Task<int> RunInstallOrConnectAsync(SetupCliOptions opts, SetupRuntime runtime, string dataRoot, CancellationToken ct)
    {
        var shouldRunInteractive =
            !opts.Unattended &&
            !opts.HasClientsFlag &&
            !opts.NoOpen &&
            opts.Autostart is null &&
            !opts.SkipModel;

        if (shouldRunInteractive)
        {
            if (runtime.IsDesktopSession && !opts.ForceTerminal)
            {
                return await SetupUi.RunDesktopWebSetupAsync(opts, runtime, dataRoot, ct);
            }

            if (runtime.IsInteractive)
                return await SetupUi.RunTerminalInteractiveAsync(opts, runtime, dataRoot, ct);
            return WriteUsageError(runtime, "Choose clients with --clients <list> or --clients none when no terminal is available.");
        }

        var existingState = await LoadStateAsync(dataRoot, ct);
        var detections = SetupClients.DetectAll(runtime, opts.ServerName);

        var selectedClients = ResolveSelectedClients(opts, detections);
        // Default autostart is opt-in (true), respecting saved preference on repair/upgrade unless explicitly overridden.
        var enableAutostart = opts.Autostart ?? existingState?.AutostartEnabled ?? true;

        var result = await ExecuteWorkflowAsync(
            opts.Command,
            opts.ServerName,
            dataRoot,
            selectedClients,
            enableAutostart,
            opts.SkipModel,
            opts.NoOpen,
            runtime,
            ct);

        PrintSummary(runtime.Output, result);
        return result.ExitCode;
    }

    internal static List<string> ResolveSelectedClients(SetupCliOptions opts, IReadOnlyList<ClientDetectionResult> detections)
    {
        if (opts.ClientsNone || !opts.HasClientsFlag) return [];
        if (opts.HasClientsFlag && !opts.ClientsAll) return opts.SelectedClients.ToList();
        return detections.Where(d => d.IsInstalled).Select(d => d.Id).ToList();
    }

    internal static async Task<SetupExecutionResult> ExecuteWorkflowAsync(
        string command,
        string serverName,
        string dataRoot,
        IReadOnlyList<string> selectedClientIds,
        bool enableAutostart,
        bool skipModel,
        bool noOpen,
        SetupRuntime runtime,
        CancellationToken ct)
    {
        var binaryPath = Path.GetFullPath(runtime.BinaryPath);
        var fresh = !Directory.Exists(dataRoot) || Directory.EnumerateFileSystemEntries(dataRoot).All(entry =>
            Path.GetFileName(entry) == "app" && File.Exists(Path.Combine(entry, ".casesnap-install")) &&
            Path.GetFullPath(entry) == Path.GetDirectoryName(binaryPath));
        Directory.CreateDirectory(dataRoot);
        if (fresh && SafeDataRoot(dataRoot, runtime))
            await File.WriteAllTextAsync(Path.Combine(dataRoot, ".casesnap-data"), "casesnap-mcp/v1", ct);
        Directory.CreateDirectory(Path.Combine(dataRoot, "backups"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "models"));
        Directory.CreateDirectory(Path.Combine(dataRoot, "exports"));

        // Verify data directory is writable via atomic temp file probe (no mutation to runs/state).
        var probePath = Path.Combine(dataRoot, $".write-probe-{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(probePath, "ok", ct);
        File.Delete(probePath);

        // 1. Chromium & E5 model (for setup and repair; connect skips heavy installs unless missing check is desired)
        SetupComponentCheck chromium;
        SetupComponentCheck model;
        if (command is "setup" or "repair")
        {
            chromium = await SetupAutostart.EnsureChromiumAsync(runtime, ct);
            model = await EnsureModelAsync(dataRoot, skipModel, runtime, ct);
        }
        else
        {
            chromium = SetupAutostart.InspectChromium(runtime);
            model = runtime.InspectE5Model(dataRoot);
        }

        // 2. Autostart (for setup and repair)
        SetupAutostartResult autostart;
        if (command is "setup" or "repair")
        {
            var priorState = await LoadStateAsync(dataRoot, ct);
            if (enableAutostart)
            {
                autostart = await SetupAutostart.RegisterAsync(runtime, binaryPath, ct);
            }
            else if (priorState?.AutostartEnabled == true)
            {
                autostart = await SetupAutostart.DisableAsync(runtime, ct);
            }
            else
            {
                autostart = new SetupAutostartResult("Disabled", "User Autostart", null, "Skipped by --no-autostart.");
            }
        }
        else
        {
            autostart = await SetupAutostart.InspectAsync(runtime, ct);
        }

        // 3. Start/verify host and obtain one-time pair URL
        string? hostUrl = null;
        string? pairUrl = null;
        string? hostError = null;
        try
        {
            hostUrl = await runtime.EnsureHostAsync(ct);
            try
            {
                pairUrl = await runtime.PairUrlAsync(ct);
            }
            catch
            {
                // Pairing URL is optional when host is running headless or older.
            }
        }
        catch (Exception ex)
        {
            hostError = ex.Message;
        }

        // 4. Verify the complete stdio handshake without mutating data.
        var smoke = await runtime.RunStdioSmokeAsync(binaryPath, dataRoot, ct);

        // 5. Selective client registration (no rollback on partial failure)
        var detections = SetupClients.DetectAll(runtime, serverName);
        var selectedSet = new HashSet<string>(selectedClientIds, StringComparer.OrdinalIgnoreCase);
        var clientResults = new List<ClientRegistrationResult>();

        foreach (var detection in detections)
        {
            if (!selectedSet.Contains(detection.Id))
            {
                clientResults.Add(new ClientRegistrationResult(
                    detection.Id,
                    detection.DisplayName,
                    detection.IsInstalled ? ClientStatus.Skipped : ClientStatus.NotInstalled,
                    detection.ConfigPath,
                    null,
                    detection.IsInstalled ? "Not selected." : "Client not installed."));
                continue;
            }

            var reg = await SetupClients.RegisterClientAsync(detection, serverName, binaryPath, dataRoot, smoke, runtime, ct);
            clientResults.Add(reg);
        }

        // Persist setup state atomically
        var registeredIds = clientResults
            .Where(c => c.Status is ClientStatus.Registered or ClientStatus.Connected or ClientStatus.Pending)
            .Select(c => c.Id)
            .ToList();

        var state = new SetupState(
            Version: CaseSnapOptions.BuildVersion,
            BinaryPath: binaryPath,
            DataDirectory: dataRoot,
            ServerName: serverName,
            AutostartEnabled: enableAutostart,
            AutostartStatus: autostart.Status,
            RegisteredClients: registeredIds,
            UpdatedAt: DateTimeOffset.UtcNow);
        await SaveStateAsync(dataRoot, state, ct);

        if (!noOpen && runtime.IsDesktopSession && !string.IsNullOrWhiteSpace(pairUrl))
        {
            runtime.OpenBrowser(pairUrl);
        }

        // Compute honest exit code: never mask failed autostart, failed chromium/model, failed smoke, or failed/conflicted selected clients.
        var hasCriticalFailure =
            (command is "setup" or "repair" && !chromium.Installed) ||
            (command is "setup" or "repair" && !skipModel && !model.Installed) ||
            (command is "setup" or "repair" && autostart.Status == "Failed") ||
            !string.IsNullOrWhiteSpace(hostError) ||
            !smoke.Succeeded ||
            clientResults.Any(c => selectedSet.Contains(c.Id) && c.Status is ClientStatus.Failed or ClientStatus.Conflict);

        return new SetupExecutionResult(
            ExitCode: hasCriticalFailure ? 1 : 0,
            Command: command,
            DataDirectory: dataRoot,
            BinaryPath: binaryPath,
            Chromium: chromium,
            Model: model,
            Autostart: autostart,
            HostUrl: hostUrl,
            PairUrl: pairUrl,
            HostError: hostError,
            StdioSmoke: smoke,
            Clients: clientResults);
    }

    private static async Task<SetupComponentCheck> EnsureModelAsync(string dataRoot, bool skipModel, SetupRuntime runtime, CancellationToken ct)
    {
        if (skipModel)
        {
            return new SetupComponentCheck(false, false, "Skipped", Path.Combine(dataRoot, "models"), "Skipped by --skip-model.");
        }

        var existing = runtime.InspectE5Model(dataRoot);
        try
        {
            await runtime.InstallE5ModelAsync(dataRoot, ct);
            var after = runtime.InspectE5Model(dataRoot);
            if (!after.Installed)
                return after with { Status = "Failed", Message = after.Message ?? "Model validation failed." };
            return new SetupComponentCheck(
                Installed: true,
                ReusedCache: existing.Installed,
                Status: existing.Installed ? "Cached" : "Installed",
                Path: after.Path ?? Path.Combine(dataRoot, "models"),
                Message: existing.Installed ? "Reused cached E5 model." : "Installed multilingual-e5-small.");
        }
        catch (Exception ex)
        {
            return new SetupComponentCheck(false, false, "Failed", Path.Combine(dataRoot, "models"), ex.Message);
        }
    }

    public static SetupComponentCheck InspectModelReal(string dataRoot)
    {
        var modelsDir = Path.Combine(dataRoot, "models");
        using var model = new E5Model(dataRoot);
        if (model.Available)
        {
            return new SetupComponentCheck(true, true, "Installed", modelsDir, $"Verified {E5Model.PinnedVersion}.");
        }

        return new SetupComponentCheck(false, false, "Missing", modelsDir, "Semantic model not installed or incomplete.");
    }

    private static async Task<int> RunDoctorAsync(SetupCliOptions opts, SetupRuntime runtime, string dataRoot, CancellationToken ct)
    {
        var binaryPath = Path.GetFullPath(runtime.BinaryPath);
        var dataWritable = CheckDataWritable(dataRoot, out var dataError, out var freeBytes);
        var chromium = SetupAutostart.InspectChromium(runtime);
        var model = runtime.InspectE5Model(dataRoot);
        var autostart = await SetupAutostart.InspectAsync(runtime, ct);
        var clients = SetupClients.DetectAll(runtime, opts.ServerName);

        string? hostUrl = null;
        string? hostError = null;
        try
        {
            hostUrl = await runtime.EnsureHostAsync(ct);
        }
        catch (Exception ex)
        {
            hostError = ex.Message;
        }

        var smoke = await runtime.RunStdioSmokeAsync(binaryPath, dataRoot, ct);
        var ok = dataWritable && chromium.Installed && string.IsNullOrWhiteSpace(hostError) && smoke.Succeeded;

        var report = new
        {
            ok,
            platform = runtime.Platform.ToString(),
            architecture = runtime.Architecture.ToString(),
            binaryPath,
            binaryExists = File.Exists(binaryPath),
            dataDirectory = dataRoot,
            dataWritable,
            dataError,
            freeDiskBytes = freeBytes,
            chromium,
            model,
            autostart,
            host = new { reachable = string.IsNullOrWhiteSpace(hostError), url = hostUrl, error = hostError },
            stdioSmoke = smoke,
            clients
        };

        if (opts.JsonOutput)
        {
            runtime.Output.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
        }
        else
        {
            runtime.Output.WriteLine("CaseSnap MCP Doctor");
            runtime.Output.WriteLine($"  OS / Arch    : {runtime.Platform} / {runtime.Architecture}");
            runtime.Output.WriteLine($"  Binary       : {binaryPath} ({(File.Exists(binaryPath) ? "OK" : "Missing")})");
            runtime.Output.WriteLine($"  Data root    : {dataRoot} ({(dataWritable ? "Writable" : $"Error: {dataError}")})");
            runtime.Output.WriteLine($"  Chromium     : {chromium.Status} {(chromium.Path is not null ? $"({chromium.Path})" : "")}");
            if (!string.IsNullOrWhiteSpace(chromium.Message)) runtime.Output.WriteLine($"                 {chromium.Message}");
            runtime.Output.WriteLine($"  E5 Model     : {model.Status} {(model.Path is not null ? $"({model.Path})" : "")}");
            runtime.Output.WriteLine($"  Autostart    : {autostart.Status} ({autostart.Mechanism})");
            runtime.Output.WriteLine($"  Host         : {(string.IsNullOrWhiteSpace(hostError) ? hostUrl : $"Error: {hostError}")}");
            runtime.Output.WriteLine($"  Stdio Smoke  : {(smoke.Succeeded ? $"OK ({smoke.Tools.Count} tools)" : $"Failed: {smoke.Error}")}");
            runtime.Output.WriteLine("  Clients:");
            foreach (var c in clients)
            {
                runtime.Output.WriteLine($"    - {c.DisplayName,-18} [{c.Status}] {c.Detail}");
            }
        }

        return ok ? 0 : 1;
    }

    private static bool SafeDataRoot(string root, SetupRuntime runtime)
    {
        var dir = new DirectoryInfo(root);
        if (dir.Parent is null || Path.TrimEndingDirectorySeparator(dir.FullName).Equals(
            Path.TrimEndingDirectorySeparator(runtime.HomeDirectory), StringComparison.OrdinalIgnoreCase)) return false;
        for (var part = dir; part is not null; part = part.Parent)
            if (part.LinkTarget is not null || part.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    private static async Task<int> RunUninstallAsync(SetupCliOptions opts, SetupRuntime runtime, string dataRoot, CancellationToken ct)
    {
        var marker = new FileInfo(Path.Combine(dataRoot, ".casesnap-data"));
        if (opts.DeleteData && (!SafeDataRoot(dataRoot, runtime) || !marker.Exists || marker.LinkTarget is not null ||
            (await File.ReadAllTextAsync(marker.FullName, ct)).Trim() != "casesnap-mcp/v1"))
            return WriteUsageError(runtime, "Cannot verify CaseSnap data ownership. No files were removed.");
        var binaryPath = Path.GetFullPath(runtime.BinaryPath);
        var state = await LoadStateAsync(dataRoot, ct);
        var serverName = opts.ServerName != DefaultServerName ? opts.ServerName : (state?.ServerName ?? DefaultServerName);

        if (!opts.Unattended && runtime.IsInteractive)
        {
            var dataSizeBytes = CalculateDirectorySize(dataRoot);
            runtime.Output.WriteLine($"Uninstalling CaseSnap MCP (data dir: {dataRoot}, size: {FormatBytes(dataSizeBytes)}).");
            runtime.Output.Write(opts.DeleteData
                ? "Confirm uninstall AND permanent deletion of all run history/evidence? [y/N]: "
                : "Confirm uninstall (history and evidence will be preserved)? [y/N]: ");
            var answer = runtime.Input.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                runtime.Output.WriteLine("Uninstall cancelled.");
                return 0;
            }
        }

        // 1. Remove autostart
        var autostart = await SetupAutostart.DisableAsync(runtime, ct);

        // 2. Stop running host
        string? stopError = null;
        try
        {
            await runtime.StopHostAsync(ct);
        }
        catch (Exception ex)
        {
            stopError = ex.Message;
        }

        // 3. Remove ONLY CaseSnap-managed client entries (with backups, preserving user-modified entries)
        var detections = SetupClients.DetectAll(runtime, serverName);
        var results = new List<ClientRegistrationResult>();
        foreach (var detection in detections.Where(d => d.IsInstalled || d.ConfigPath is not null))
        {
            results.Add(await SetupClients.UninstallClientAsync(detection, serverName, binaryPath, dataRoot, runtime, ct));
        }

        // 4. Preserve data by default; delete only when explicitly requested
        var dataBytes = CalculateDirectorySize(dataRoot);
        var deletedData = false;
        var failed = autostart.Status == "Failed" || stopError is not null || results.Any(r => r.Status == ClientStatus.Failed);
        if (!failed && opts.DeleteData && Directory.Exists(dataRoot))
        {
            // Windows keeps its launcher in a dedicated app subdirectory under the data root.
            if (Path.GetDirectoryName(binaryPath) == Path.Combine(dataRoot, "app"))
            {
                foreach (var entry in new DirectoryInfo(dataRoot).EnumerateFileSystemInfos())
                {
                    if (entry.Name.Equals("app", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry is DirectoryInfo child) child.Delete(recursive: true);
                    else entry.Delete();
                }
            }
            else Directory.Delete(dataRoot, recursive: true);
            deletedData = true;
        }

        runtime.Output.WriteLine("CaseSnap MCP Uninstall Complete");
        runtime.Output.WriteLine($"  Autostart : {autostart.Status} ({autostart.Message})");
        runtime.Output.WriteLine($"  Host stop : {(stopError is null ? "Stopped" : $"Warning: {stopError}")}");
        foreach (var r in results)
        {
            runtime.Output.WriteLine($"  Client    : {r.DisplayName,-18} [{r.Status}] {r.Message}");
        }
        runtime.Output.WriteLine(deletedData
            ? $"  Data      : Deleted ({FormatBytes(dataBytes)} freed)"
            : $"  Data      : Preserved at {dataRoot} ({FormatBytes(dataBytes)})");

        return failed ? 1 : 0;
    }

    internal static void PrintSummary(TextWriter output, SetupExecutionResult r)
    {
        output.WriteLine($"CaseSnap MCP ({r.Command}) — {(r.ExitCode == 0 ? "Ready" : "Completed with issues")}");
        output.WriteLine($"  Data root   : {r.DataDirectory}");
        output.WriteLine($"  Chromium    : {r.Chromium.Status} ({r.Chromium.Message})");
        output.WriteLine($"  E5 Model    : {r.Model.Status} ({r.Model.Message})");
        output.WriteLine($"  Autostart   : {r.Autostart.Status} ({r.Autostart.Message})");
        output.WriteLine($"  Host        : {(r.HostError is null ? r.HostUrl : $"Failed: {r.HostError}")}");
        if (!string.IsNullOrWhiteSpace(r.PairUrl))
        {
            output.WriteLine($"  Dashboard   : {r.PairUrl}");
        }
        output.WriteLine($"  MCP Smoke   : {(r.StdioSmoke.Succeeded ? $"OK ({r.StdioSmoke.Tools.Count} tools)" : $"Failed: {r.StdioSmoke.Error}")}");
        output.WriteLine("  Clients:");
        foreach (var c in r.Clients)
        {
            output.WriteLine($"    - {c.DisplayName,-18} [{c.Status}] {c.Message}");
        }
        output.WriteLine();
        output.WriteLine("Try this prompt in your AI client:");
        output.WriteLine($"  {SamplePrompt}");
    }

    internal static async Task<SetupState?> LoadStateAsync(string dataRoot, CancellationToken ct)
    {
        var path = Path.Combine(dataRoot, "setup-state.json");
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path, ct);
            return JsonSerializer.Deserialize<SetupState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    internal static async Task SaveStateAsync(string dataRoot, SetupState state, CancellationToken ct)
    {
        Directory.CreateDirectory(dataRoot);
        var path = Path.Combine(dataRoot, "setup-state.json");
        var json = JsonSerializer.Serialize(state, JsonOptions);
        await WriteTextAtomicAsync(path, json, ct);
    }

    internal static async Task WriteTextAtomicAsync(string path, string content, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, content, ct);
        try
        {
            File.Move(tempPath, path, overwrite: true);
        }
        catch (UnauthorizedAccessException)
        {
            // Some Windows sandboxes/AV hooks block MoveFileExW replace; copy+delete keeps writes reliable.
            File.Copy(tempPath, path, overwrite: true);
            File.Delete(tempPath);
        }
    }

    private static bool CheckDataWritable(string dataRoot, out string? error, out long? freeBytes)
    {
        error = null;
        freeBytes = null;
        try
        {
            Directory.CreateDirectory(dataRoot);
            var probe = Path.Combine(dataRoot, $".doctor-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);

            var root = Path.GetPathRoot(Path.GetFullPath(dataRoot));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    freeBytes = drive.AvailableFreeSpace;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static long CalculateDirectorySize(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            try { total += new FileInfo(file).Length; } catch { }
        }
        return total;
    }

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return $"{value:0.##} {units[idx]}";
    }
}
