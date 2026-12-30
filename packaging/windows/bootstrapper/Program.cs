using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

const string PayloadResourceName = "CaseSnap.Payload.zip";

var options = ParseArgs(args);
if (options.ShowHelp)
{
    PrintHelp();
    return 0;
}

var localData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
if (string.IsNullOrWhiteSpace(localData))
    localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
var defaultRoot = Path.GetFullPath(Path.Combine(localData, "casesnap-mcp"));
var isInteractive = !options.Silent && args.Length == 0;

try
{
    options.DataDir ??= Environment.GetEnvironmentVariable("CaseSnap__DataDirectory");
    if (string.IsNullOrWhiteSpace(options.DataDir)) options.DataDir = defaultRoot;
    var installDir = InstallPaths.ValidateInstall(options.InstallDir ?? Path.Combine(defaultRoot, "app"),
        options.DataDir, defaultRoot, options.Uninstall);
    var exitCode = options.Uninstall
        ? RunUninstall(installDir, options)
        : RunInstallOrRepair(installDir, options);

    if (isInteractive)
    {
        Console.WriteLine();
        Console.Write("Press Enter to close...");
        Console.ReadLine();
    }
    return exitCode;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"CaseSnap MCP installer failed: {ex.Message}");
    if (isInteractive)
    {
        Console.WriteLine();
        Console.Write("Press Enter to close...");
        Console.ReadLine();
    }
    return 1;
}

static int RunInstallOrRepair(string installDir, BootstrapOptions options)
{
    var assembly = Assembly.GetExecutingAssembly();
    using var payloadStream = assembly.GetManifestResourceStream(PayloadResourceName);
    if (payloadStream is null)
    {
        Console.Error.WriteLine("Embedded payload archive is missing from this installer build.");
        return 2;
    }

    var mode = options.Repair ? "Repairing" : "Installing";
    Console.WriteLine($"{mode} CaseSnap MCP into: {installDir}");

    var serverExe = Path.Combine(installDir, "CaseSnap.Server.exe");

    var parentDir = Path.GetDirectoryName(installDir)
        ?? throw new InvalidOperationException($"Invalid install directory: {installDir}");
    Directory.CreateDirectory(parentDir);

    var stageDir = Path.Combine(parentDir, $".casesnap-stage-{Guid.NewGuid():N}");
    var backupDir = Path.Combine(parentDir, $".casesnap-backup-{Guid.NewGuid():N}");
    var swapped = false;

    try
    {
        Directory.CreateDirectory(stageDir);
        using (var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read, leaveOpen: false))
        {
            ExtractArchiveSafely(archive, stageDir);
        }

        if (!File.Exists(Path.Combine(stageDir, "CaseSnap.Server.exe")) ||
            !File.Exists(Path.Combine(stageDir, "wwwroot", "index.html")))
        {
            throw new InvalidOperationException("Payload is incomplete: missing CaseSnap.Server.exe or wwwroot/index.html.");
        }

        WriteHelperScripts(stageDir);
        InstallPaths.Mark(stageDir);

        if (Directory.Exists(installDir))
        {
            if (File.Exists(serverExe))
                RunServerCommand(serverExe, "stop", options.DataDir, ignoreFailure: true);
            Directory.Move(installDir, backupDir);
        }

        Directory.Move(stageDir, installDir);
        swapped = true;

        if (!options.NoSetup)
        {
            var setupArgs = string.IsNullOrWhiteSpace(options.SetupArgs) ? "setup" : options.SetupArgs;
            var exit = RunServerCommand(serverExe, setupArgs, options.DataDir, ignoreFailure: false);
            if (exit != 0)
                throw new InvalidOperationException($"Setup exited with code {exit}. Rolling back the installation.");
        }
    }
    catch
    {
        if (swapped)
        {
            try { RunServerCommand(serverExe, "stop", options.DataDir, ignoreFailure: true); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            Directory.Move(installDir, stageDir);
        }
        if (Directory.Exists(backupDir)) Directory.Move(backupDir, installDir);
        TryDeleteDirectory(stageDir);
        throw;
    }

    TryDeleteDirectory(backupDir);
    Console.WriteLine($"Installed launcher: {serverExe}");
    return 0;
}

static int RunUninstall(string installDir, BootstrapOptions options)
{
    Console.WriteLine($"Uninstalling CaseSnap MCP from: {installDir}");
    var serverExe = Path.Combine(installDir, "CaseSnap.Server.exe");
    if (File.Exists(serverExe))
    {
        var exit = RunServerCommand(serverExe, "uninstall", options.DataDir, ignoreFailure: true);
        if (exit != 0)
        {
            throw new InvalidOperationException($"Uninstall exited with code {exit}. Files preserved.");
        }
    }

    if (Directory.Exists(installDir))
    {
        TryDeleteDirectory(installDir);
    }

    Console.WriteLine("Uninstall completed. User history and evidence were preserved.");
    return 0;
}

static void ExtractArchiveSafely(ZipArchive archive, string destinationDir)
{
    var destFull = Path.GetFullPath(destinationDir) + Path.DirectorySeparatorChar;
    foreach (var entry in archive.Entries)
    {
        var targetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
        if (!targetPath.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing unsafe archive entry path: {entry.FullName}");
        }

        if (string.IsNullOrEmpty(entry.Name))
        {
            Directory.CreateDirectory(targetPath);
        }
        else
        {
            var entryDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(entryDir))
            {
                Directory.CreateDirectory(entryDir);
            }
            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }
}

static void WriteHelperScripts(string targetDir)
{
    var repairCmd = """
        @echo off
        setlocal
        "%~dp0CaseSnap.Server.exe" setup %*
        """;
    var uninstallCmd = """
        @echo off
        setlocal
        if exist "%~dp0CaseSnap.Server.exe" "%~dp0CaseSnap.Server.exe" uninstall %*
        echo CaseSnap MCP unregistered. To delete application binaries, remove "%~dp0".
        """;
    File.WriteAllText(Path.Combine(targetDir, "repair.cmd"), repairCmd);
    File.WriteAllText(Path.Combine(targetDir, "uninstall.cmd"), uninstallCmd);
}

static int RunServerCommand(string serverExe, string arguments, string? dataDir, bool ignoreFailure)
{
    var psi = new ProcessStartInfo
    {
        FileName = serverExe,
        Arguments = arguments,
        WorkingDirectory = Path.GetDirectoryName(serverExe) ?? Environment.CurrentDirectory,
        UseShellExecute = false,
    };
    if (!string.IsNullOrWhiteSpace(dataDir))
    {
        psi.Environment["CaseSnap__DataDirectory"] = Path.GetFullPath(dataDir);
    }

    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {serverExe}");
    proc.WaitForExit();
    if (!ignoreFailure && proc.ExitCode != 0)
    {
        Console.Error.WriteLine($"Command failed with exit code {proc.ExitCode}: {serverExe}");
    }
    return proc.ExitCode;
}

static void TryDeleteDirectory(string path)
{
    if (!Directory.Exists(path)) return;
    for (var attempt = 0; attempt < 4; attempt++)
    {
        try
        {
            Directory.Delete(path, recursive: true);
            return;
        }
        catch when (attempt < 3)
        {
            Thread.Sleep(200);
        }
    }
}

static BootstrapOptions ParseArgs(string[] argv)
{
    var opts = new BootstrapOptions();
    for (var i = 0; i < argv.Length; i++)
    {
        var arg = argv[i];
        switch (arg.ToLowerInvariant())
        {
            case "--help":
            case "-h":
            case "/?":
                opts.ShowHelp = true;
                break;
            case "--install-dir":
                opts.InstallDir = RequireNext(argv, ref i, arg);
                break;
            case "--data-dir":
                opts.DataDir = RequireNext(argv, ref i, arg);
                break;
            case "--setup-args":
                opts.SetupArgs = RequireNext(argv, ref i, arg);
                break;
            case "--repair":
                opts.Repair = true;
                break;
            case "--uninstall":
                opts.Uninstall = true;
                break;
            case "--silent":
            case "/silent":
            case "/verysilent":
                opts.Silent = true;
                break;
            case "--no-setup":
            case "/nosetup":
                opts.NoSetup = true;
                break;
            default:
                if (arg.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.InstallDir = arg[5..].Trim('"');
                }
                else if (arg.StartsWith("/SETUPARGS=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.SetupArgs = arg[11..].Trim('"');
                }
                else
                {
                    throw new ArgumentException($"Unknown installer argument: {arg}");
                }
                break;
        }
    }
    return opts;
}

static string RequireNext(string[] argv, ref int index, string flag)
{
    if (index + 1 >= argv.Length)
    {
        throw new ArgumentException($"Missing value for {flag}");
    }
    return argv[++index];
}

static void PrintHelp()
{
    Console.WriteLine("""
        CaseSnap MCP Windows Per-User Installer
        Usage: casesnap-mcp-setup.exe [options]
          --install-dir <path>   Override install path (default: %LOCALAPPDATA%\casesnap-mcp\app)
          --data-dir <path>      Override CaseSnap__DataDirectory for setup/uninstall invocation
          --repair               Stop existing host, refresh binaries, and re-run setup
          --uninstall            Invoke CaseSnap.Server.exe uninstall and remove binaries (keeps data)
          --silent               Run non-interactively without pausing
          --no-setup             Extract files without launching post-install setup
          --setup-args "<args>"  Arguments passed to CaseSnap.Server.exe after install (default: setup)
        """);
}

sealed class BootstrapOptions
{
    public bool ShowHelp { get; set; }
    public string? InstallDir { get; set; }
    public string? DataDir { get; set; }
    public string? SetupArgs { get; set; }
    public bool Repair { get; set; }
    public bool Uninstall { get; set; }
    public bool Silent { get; set; }
    public bool NoSetup { get; set; }
}
