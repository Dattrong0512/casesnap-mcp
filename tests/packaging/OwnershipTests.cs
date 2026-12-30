using Xunit;
using static CaseSnap.Packaging.Tests.PackagingTestHelpers;

namespace CaseSnap.Packaging.Tests;

/// <summary>Builds the bootstrapper once; CaseSnap.Server.exe in the payload is a copy of cmd.exe (setup args "/c exit N" control its exit code).</summary>
public sealed class BootstrapperFixture : IDisposable
{
    public string Root { get; } = "";
    public string SetupExe { get; } = "";

    public BootstrapperFixture()
    {
        if (!OperatingSystem.IsWindows()) return;
        Root = CreateIsolatedTempDir("ownership-boot");
        var stage = Path.Combine(Root, "stage");
        Directory.CreateDirectory(Path.Combine(stage, "wwwroot"));
        File.WriteAllText(Path.Combine(stage, "wwwroot", "index.html"), "<html></html>");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(stage, "CaseSnap.Server.exe"));

        var dist = Path.Combine(Root, "dist");
        var res = RunPowerShellScript(RepoPath("scripts", "package-windows.ps1"), [
            "-Version", "1.0.0", "-PublishDir", stage, "-OutputDir", dist, "-InstallerEngine", "bootstrapper"
        ]);
        if (res.ExitCode != 0)
        {
            throw new InvalidOperationException($"package-windows.ps1 failed:\n{res.StdOut}\n{res.StdErr}");
        }
        SetupExe = Path.Combine(dist, "casesnap-mcp-setup.exe");
    }

    public void Dispose() => SafeDeleteDir(Root);
}

public class WindowsInstallerOwnershipTests(BootstrapperFixture fx) : IClassFixture<BootstrapperFixture>
{
    private const string Marker = ".casesnap-install";

    private (int ExitCode, string Output) Run(string installDir, string? dataDir, params string[] extra)
    {
        List<string> args = ["--install-dir", installDir, "--silent"];
        if (dataDir is not null) args.AddRange(["--data-dir", dataDir]);
        args.AddRange(extra);
        var r = RunProcess(fx.SetupExe, args);
        return (r.ExitCode, r.StdOut + r.StdErr);
    }

    private static string NewDir(string root, string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void AssertNoLeftovers(string parent)
    {
        Assert.Empty(Directory.GetFileSystemEntries(parent, ".casesnap-*"));
    }

    [Fact]
    public void InstallWritesOwnershipMarker()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-marker");
        try
        {
            var install = Path.Combine(tmp, "inst", "app");
            var res = Run(install, Path.Combine(tmp, "data"), "--setup-args", "/c exit 0");
            Assert.True(res.ExitCode == 0, res.Output);
            Assert.True(File.Exists(Path.Combine(install, Marker)));
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void InstallRefusesNonEmptyDirectoryWithoutMarker()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-foreign-install");
        try
        {
            var install = NewDir(tmp, "app");
            var precious = Path.Combine(install, "precious.txt");
            File.WriteAllText(precious, "mine");

            var res = Run(install, null, "--no-setup");

            Assert.NotEqual(0, res.ExitCode);
            Assert.Equal("mine", File.ReadAllText(precious));
            Assert.False(File.Exists(Path.Combine(install, "CaseSnap.Server.exe")));
            AssertNoLeftovers(tmp);
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void UninstallRefusesNonEmptyDirectoryWithoutMarker()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-foreign-uninstall");
        try
        {
            var install = NewDir(tmp, "app");
            var precious = Path.Combine(install, "precious.txt");
            File.WriteAllText(precious, "mine");
            // Even a lookalike server exe must not make the directory "ours".
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(install, "CaseSnap.Server.exe"));

            var res = Run(install, null, "--uninstall");

            Assert.NotEqual(0, res.ExitCode);
            Assert.True(File.Exists(precious));
            Assert.True(File.Exists(Path.Combine(install, "CaseSnap.Server.exe")));
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void InstallRejectsFilesystemRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        // Only the pure path check may see a volume root, never a real installer.
        Assert.Throws<InvalidOperationException>(() => InstallPaths.ValidateTarget(Path.GetPathRoot(fx.Root)!));
    }

    [Fact]
    public void DefaultAppUnderDataRootIsAllowedButHistoryIsPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-default");
        try
        {
            var data = NewDir(tmp, "casesnap-mcp");
            var history = Path.Combine(data, "history");
            File.WriteAllText(history, "saved");
            var env = new Dictionary<string, string?> { ["LOCALAPPDATA"] = tmp, ["CaseSnap__DataDirectory"] = null };
            var result = RunProcess(fx.SetupExe, ["--silent", "--no-setup"], environment: env);
            Assert.True(result.ExitCode == 0, result.StdErr);
            Assert.True(File.Exists(Path.Combine(data, "app", Marker)));
            Assert.Equal("saved", File.ReadAllText(history));
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void InstallRejectsOverlappingDataAndInstallDirectories()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-overlap");
        try
        {
            var install = Path.Combine(tmp, "outer", "app");

            Assert.NotEqual(0, Run(install, install, "--no-setup").ExitCode);
            Assert.NotEqual(0, Run(install, Path.Combine(install, "data"), "--no-setup").ExitCode);
            Assert.NotEqual(0, Run(install, Path.Combine(tmp, "outer"), "--no-setup").ExitCode);
            Assert.False(Directory.Exists(install));
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void InstallAndUninstallRejectLinkedInstallDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-link");
        var link = Path.Combine(tmp, "link");
        try
        {
            var target = NewDir(tmp, "target");
            var precious = Path.Combine(target, "precious.txt");
            File.WriteAllText(precious, "mine");
            var mk = RunProcess("cmd.exe", ["/c", "mklink", "/J", link, target]);
            if (mk.ExitCode != 0) return; // junction creation unavailable

            Assert.NotEqual(0, Run(link, null, "--no-setup").ExitCode);
            Assert.NotEqual(0, Run(link, null, "--uninstall").ExitCode);
            Assert.True(File.Exists(precious));
            Assert.Single(Directory.GetFileSystemEntries(target));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link); // removes the junction only
            SafeDeleteDir(tmp);
        }
    }

    [Fact]
    public void FailedSetupRestoresPreviousInstallAndRemovesFailedFreshInstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-rollback");
        try
        {
            var data = Path.Combine(tmp, "data");

            // Fresh install whose setup fails leaves nothing behind.
            var fresh = Path.Combine(tmp, "fresh", "app");
            var failedFresh = Run(fresh, data, "--setup-args", "/c exit 3");
            Assert.NotEqual(0, failedFresh.ExitCode);
            Assert.False(Directory.Exists(fresh));
            AssertNoLeftovers(Path.Combine(tmp, "fresh"));

            // Upgrade whose setup fails restores the previous tree.
            var install = Path.Combine(tmp, "inst", "app");
            Assert.Equal(0, Run(install, data, "--setup-args", "/c exit 0").ExitCode);
            var sentinel = Path.Combine(install, "sentinel.txt");
            File.WriteAllText(sentinel, "old-version");

            var failed = Run(install, data, "--repair", "--setup-args", "/c exit 3");

            Assert.NotEqual(0, failed.ExitCode);
            Assert.Equal("old-version", File.ReadAllText(sentinel));
            Assert.True(File.Exists(Path.Combine(install, Marker)));
            AssertNoLeftovers(Path.Combine(tmp, "inst"));
        }
        finally { SafeDeleteDir(tmp); }
    }

    [Fact]
    public void UninstallRemovesOnlyMarkedAppDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-uninstall-scope");
        try
        {
            var parent = NewDir(tmp, "inst");
            var neighbour = Path.Combine(parent, "keep.txt");
            File.WriteAllText(neighbour, "keep");
            var install = Path.Combine(parent, "app");
            var data = Path.Combine(tmp, "data");
            Assert.Equal(0, Run(install, data, "--setup-args", "/c exit 0").ExitCode);

            var res = Run(install, data, "--uninstall");

            Assert.True(res.ExitCode == 0, res.Output);
            Assert.False(Directory.Exists(install));
            Assert.True(File.Exists(neighbour));
        }
        finally { SafeDeleteDir(tmp); }
    }
}

public class WindowsPackageScriptSecurityTests
{
    [Fact]
    public void SigningFailureDoesNotLeakPasswordAndSingleNativeFilesPassStrictMode()
    {
        if (!OperatingSystem.IsWindows()) return;
        var tmp = CreateIsolatedTempDir("win-sign-redact");
        try
        {
            const string secret = "Sup3r-Secret-Pw-9172";
            var stage = Path.Combine(tmp, "stage");
            Directory.CreateDirectory(Path.Combine(stage, "wwwroot"));
            File.WriteAllText(Path.Combine(stage, "wwwroot", "index.html"), "<html></html>");
            File.WriteAllText(Path.Combine(stage, "CaseSnap.Server.exe"), "stub");
            File.WriteAllText(Path.Combine(stage, "CaseSnap.Server.deps.json"),
                "{\"libraries\":{\"Microsoft.ML.OnnxRuntime/1.0\":{},\"Microsoft.Data.Sqlite/1.0\":{}}}");
            // Exactly one matching native file per dependency: used to trip strict-mode .Count.
            File.WriteAllText(Path.Combine(stage, "onnxruntime.dll"), "native");
            File.WriteAllText(Path.Combine(stage, "e_sqlite3.dll"), "native");

            // Fake signtool that always fails, so the script dies inside Invoke-Checked.
            var fakeBin = Path.Combine(tmp, "bin");
            Directory.CreateDirectory(fakeBin);
            File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(fakeBin, "signtool.exe"));
            var cert = Path.Combine(tmp, "cert.pfx");
            File.WriteAllText(cert, "not-a-cert");

            var res = RunPowerShellScript(RepoPath("scripts", "package-windows.ps1"), [
                "-PublishDir", stage,
                "-OutputDir", Path.Combine(tmp, "dist"),
                "-InstallerEngine", "bootstrapper",
                "-SignCertPath", cert,
                "-SignCertPassword", secret
            ], environment: new Dictionary<string, string?>
            {
                ["PATH"] = fakeBin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH")
            });

            var output = res.StdOut + res.StdErr;
            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains("Command failed", output); // reached signing => stage validation passed
            Assert.DoesNotContain("'Count'", output);
            Assert.DoesNotContain(secret, output);
        }
        finally { SafeDeleteDir(tmp); }
    }
}

public class LinuxInstallerOwnershipTests : IDisposable
{
    private readonly string _root;
    private readonly string _pkg = "";
    private readonly string _home = "";
    private readonly string _bin = "";
    private readonly bool _enabled;

    public LinuxInstallerOwnershipTests()
    {
        _root = CreateIsolatedTempDir("ownership-linux");
        if (!OperatingSystem.IsLinux() || !HasBashWithRealpath()) return;
        _enabled = true;

        _pkg = Directory.CreateDirectory(Path.Combine(_root, "pkg")).FullName;
        _home = Directory.CreateDirectory(Path.Combine(_root, "home")).FullName;
        _bin = Path.Combine(_root, "bin");
        foreach (var name in new[] { "install.sh", "uninstall.sh", "check-deps.sh", "paths.sh" })
        {
            File.Copy(RepoPath("packaging", "linux", name), Path.Combine(_pkg, name));
        }
        var app = Directory.CreateDirectory(Path.Combine(_pkg, "app")).FullName;
        var stub = Path.Combine(app, "CaseSnap.Server");
        File.WriteAllText(stub, """
            #!/usr/bin/env bash
            if [[ "${1:-}" == "setup" && -n "${CaseSnap__DataDirectory:-}" ]]; then mkdir -p "$CaseSnap__DataDirectory"; fi
            exit "${CASESNAP_STUB_EXIT:-0}"
            """.Replace("\r\n", "\n") + "\n");
        File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static bool HasBashWithRealpath()
    {
        try { return RunProcess("bash", ["-c", "command -v realpath"]).ExitCode == 0; }
        catch { return false; }
    }

    public void Dispose() => SafeDeleteDir(_root);

    private (int ExitCode, string Output) Run(string script, IEnumerable<string> args, string? stubExit = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["HOME"] = _home,
            ["XDG_DATA_HOME"] = null,
            ["CASESNAP_INSTALL_DIR"] = null,
            ["CASESNAP_BIN_DIR"] = null,
            ["CASESNAP_DATA_DIR"] = null,
            ["CASESNAP_STUB_EXIT"] = stubExit,
        };
        var r = RunProcess("bash", [Path.Combine(_pkg, script), .. args], environment: env);
        return (r.ExitCode, r.StdOut + r.StdErr);
    }

    private (int ExitCode, string Output) Install(string install, string data, string? stubExit = null, params string[] extra) =>
        Run("install.sh", ["--install-dir", install, "--bin-dir", _bin, "--data-dir", data, "--skip-dep-check", .. extra], stubExit);

    private (int ExitCode, string Output) Uninstall(string install, string data, params string[] extra) =>
        Run("uninstall.sh", ["--install-dir", install, "--bin-dir", _bin, "--data-dir", data, .. extra]);

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    [Fact]
    public void InstallRefusesNonEmptyDirectoryWithoutMarker()
    {
        if (!_enabled) return;
        var install = Dir("foreign");
        var precious = Path.Combine(install, "precious.txt");
        File.WriteAllText(precious, "mine");

        var res = Install(install, Path.Combine(_root, "data"));

        Assert.NotEqual(0, res.ExitCode);
        Assert.Equal("mine", File.ReadAllText(precious));
        Assert.False(File.Exists(Path.Combine(install, "CaseSnap.Server")));
        Assert.Empty(Directory.GetFileSystemEntries(_root, "foreign.*", new EnumerationOptions { MatchType = MatchType.Simple }));
    }

    [Fact]
    public void UninstallRefusesNonEmptyDirectoryWithoutMarker()
    {
        if (!_enabled) return;
        var install = Dir("foreign");
        var precious = Path.Combine(install, "precious.txt");
        File.WriteAllText(precious, "mine");

        var res = Uninstall(install, Path.Combine(_root, "data"));

        Assert.NotEqual(0, res.ExitCode);
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void InstallRejectsHomeSymlinkAndOverlappingDataDirectories()
    {
        if (!_enabled) return;
        var data = Path.Combine(_root, "data");

        Assert.NotEqual(0, Install(_home, data).ExitCode);
        // Exercise only the path validator for the root, never installer file operations.
        Assert.NotEqual(0, RunProcess("bash", ["-c", "source \"$1\" && safe_dir /", "_", Path.Combine(_pkg, "paths.sh")]).ExitCode);

        var target = Dir("link-target");
        File.WriteAllText(Path.Combine(target, "precious.txt"), "mine");
        var link = Path.Combine(_root, "link");
        Directory.CreateSymbolicLink(link, target);
        Assert.NotEqual(0, Install(link, data).ExitCode);
        Assert.NotEqual(0, Uninstall(link, data).ExitCode);
        Assert.Single(Directory.GetFileSystemEntries(target));

        var install = Path.Combine(_root, "outer", "app");
        Assert.NotEqual(0, Install(install, install).ExitCode);
        Assert.NotEqual(0, Install(install, Path.Combine(install, "data")).ExitCode);
        Assert.NotEqual(0, Install(install, Path.Combine(_root, "outer")).ExitCode);
        Assert.False(Directory.Exists(install));
    }

    [Fact]
    public void ForeignBinLauncherIsNeverReplacedOrRemoved()
    {
        if (!_enabled) return;
        var install = Path.Combine(_root, "inst");
        var data = Path.Combine(_root, "data");
        Directory.CreateDirectory(_bin);
        var foreignTarget = Path.Combine(_root, "other-tool");
        File.WriteAllText(foreignTarget, "x");
        var launcher = Path.Combine(_bin, "casesnap-mcp");
        File.CreateSymbolicLink(launcher, foreignTarget);

        // Install refuses before touching anything.
        Assert.NotEqual(0, Install(install, data).ExitCode);
        Assert.False(Directory.Exists(install));
        Assert.Equal(foreignTarget, new FileInfo(launcher).LinkTarget);

        // Uninstall of a genuine install keeps the foreign link.
        File.Delete(launcher);
        Assert.Equal(0, Install(install, data).ExitCode);
        File.Delete(launcher);
        File.CreateSymbolicLink(launcher, foreignTarget);

        var res = Uninstall(install, data);

        Assert.True(res.ExitCode == 0, res.Output);
        Assert.False(Directory.Exists(install));
        Assert.Equal(foreignTarget, new FileInfo(launcher).LinkTarget);
    }

    [Fact]
    public void UninstallRemovesOwnLauncherAndInstallDirectory()
    {
        if (!_enabled) return;
        var install = Path.Combine(_root, "inst");
        var data = Path.Combine(_root, "data");
        Assert.Equal(0, Install(install, data).ExitCode);
        Assert.True(File.Exists(Path.Combine(install, ".casesnap-install")));
        Assert.NotNull(new FileInfo(Path.Combine(_bin, "casesnap-mcp")).LinkTarget);

        var res = Uninstall(install, data);

        Assert.True(res.ExitCode == 0, res.Output);
        Assert.False(Directory.Exists(install));
        Assert.False(File.Exists(Path.Combine(_bin, "casesnap-mcp")));
        Assert.True(Directory.Exists(data), "data is preserved without --purge-data");
    }

    [Fact]
    public void PurgeOnlyRemovesDataConfirmedAsOwned()
    {
        if (!_enabled) return;
        var install = Path.Combine(_root, "inst");

        // Foreign pre-existing data directory is never marked, so purge is refused.
        var foreignData = Dir("foreign-data");
        var precious = Path.Combine(foreignData, "evidence.txt");
        File.WriteAllText(precious, "mine");
        Assert.Equal(0, Install(install, foreignData).ExitCode);
        var refused = Uninstall(install, foreignData, "--purge-data");
        Assert.NotEqual(0, refused.ExitCode);
        Assert.True(File.Exists(precious));
        Assert.True(Directory.Exists(install), "refused purge must not partially uninstall");

        // Data created by our own setup is confirmed owned and purged.
        Assert.Equal(0, Uninstall(install, foreignData).ExitCode);
        var ownedData = Path.Combine(_root, "owned-data");
        Assert.Equal(0, Install(install, ownedData).ExitCode);
        File.WriteAllText(Path.Combine(ownedData, "evidence.txt"), "x");

        var purged = Uninstall(install, ownedData, "--purge-data");

        Assert.True(purged.ExitCode == 0, purged.Output);
        Assert.False(Directory.Exists(ownedData));
        Assert.False(Directory.Exists(install));
    }

    [Fact]
    public void FailedSetupRestoresPreviousInstallAndRemovesFailedFreshInstall()
    {
        if (!_enabled) return;
        var data = Path.Combine(_root, "data");

        var fresh = Path.Combine(_root, "fresh");
        Assert.NotEqual(0, Install(fresh, data, stubExit: "7").ExitCode);
        Assert.False(Directory.Exists(fresh));
        Assert.False(File.Exists(Path.Combine(_bin, "casesnap-mcp")) || new FileInfo(Path.Combine(_bin, "casesnap-mcp")).LinkTarget is not null);
        Assert.Empty(Directory.GetFileSystemEntries(_root, "fresh.*"));

        var install = Path.Combine(_root, "inst");
        Assert.Equal(0, Install(install, data).ExitCode);
        var sentinel = Path.Combine(install, "sentinel.txt");
        File.WriteAllText(sentinel, "old-version");

        var failed = Install(install, data, stubExit: "7", "--repair");

        Assert.NotEqual(0, failed.ExitCode);
        Assert.Equal("old-version", File.ReadAllText(sentinel));
        Assert.True(File.Exists(Path.Combine(install, ".casesnap-install")));
        Assert.Empty(Directory.GetFileSystemEntries(_root, "inst.*", new EnumerationOptions { MatchType = MatchType.Simple }));
    }
}
