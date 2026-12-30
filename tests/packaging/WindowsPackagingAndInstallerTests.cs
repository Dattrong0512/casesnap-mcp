using System.IO.Compression;
using Xunit;
using static CaseSnap.Packaging.Tests.PackagingTestHelpers;

namespace CaseSnap.Packaging.Tests;

public class WindowsPackagingAndInstallerTests
{
    [Fact]
    public void PackageWindowsFailsWhenWwwrootOrReferencedNativeLibsAreMissing()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempDir = CreateIsolatedTempDir("win-invalid-stage");
        try
        {
            var badStage = Path.Combine(tempDir, "stage");
            var outDir = Path.Combine(tempDir, "dist");
            Directory.CreateDirectory(badStage);
            // Create exe but omit wwwroot/index.html
            File.WriteAllText(Path.Combine(badStage, "CaseSnap.Server.exe"), "stub");

            var script = RepoPath("scripts", "package-windows.ps1");
            var res = RunPowerShellScript(script, [
                "-Version", "1.0.0",
                "-PublishDir", badStage,
                "-OutputDir", outDir,
                "-InstallerEngine", "bootstrapper"
            ]);

            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains("wwwroot", res.StdOut + res.StdErr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            SafeDeleteDir(tempDir);
        }
    }

    [Fact]
    public void WindowsBootstrapperInstallsRepairsAndUninstallsInIsolatedTempDir()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempDir = CreateIsolatedTempDir("win-bootstrapper-e2e");
        try
        {
            // Build a tiny real probe executable named CaseSnap.Server.exe in tempDir so this test
            // does not depend on concurrent edits in src/CaseSnap.Server!
            var probeProjDir = Path.Combine(tempDir, "probe-src");
            Directory.CreateDirectory(probeProjDir);
            File.WriteAllText(Path.Combine(probeProjDir, "CaseSnap.Server.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <AssemblyName>CaseSnap.Server</AssemblyName>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(probeProjDir, "Program.cs"), """
                var dataDir = Environment.GetEnvironmentVariable("CaseSnap__DataDirectory") ?? ".";
                Directory.CreateDirectory(dataDir);
                var logPath = Path.Combine(dataDir, "invocations.log");
                File.AppendAllText(logPath, string.Join(" ", args) + Environment.NewLine);
                Console.WriteLine("PROBE_OK:" + string.Join(" ", args));
                return 0;
                """);

            var stageDir = Path.Combine(tempDir, "stage");
            var pubRes = RunProcess("dotnet", [
                "publish", Path.Combine(probeProjDir, "CaseSnap.Server.csproj"),
                "-c", "Release", "-r", "win-x64", "--self-contained", "false",
                "-o", stageDir
            ]);
            Assert.True(pubRes.ExitCode == 0, $"Probe build failed:\n{pubRes.StdOut}\n{pubRes.StdErr}");

            // Include required wwwroot + Playwright driver + native runtime files in staged payload
            Directory.CreateDirectory(Path.Combine(stageDir, "wwwroot"));
            File.WriteAllText(Path.Combine(stageDir, "wwwroot", "index.html"), "<!doctype html><title>CaseSnap</title>");
            Directory.CreateDirectory(Path.Combine(stageDir, ".playwright", "node", "win32_x64"));
            File.WriteAllText(Path.Combine(stageDir, ".playwright", "node", "win32_x64", "node.exe"), "driver-placeholder");
            File.WriteAllText(Path.Combine(stageDir, "onnxruntime.dll"), "native-placeholder");

            var distDir = Path.Combine(tempDir, "dist");
            var pkgScript = RepoPath("scripts", "package-windows.ps1");
            var pkgRes = RunPowerShellScript(pkgScript, [
                "-Version", "1.0.0",
                "-PublishDir", stageDir,
                "-OutputDir", distDir,
                "-InstallerEngine", "bootstrapper"
            ]);
            Assert.True(pkgRes.ExitCode == 0, $"package-windows.ps1 failed:\n{pkgRes.StdOut}\n{pkgRes.StdErr}");

            var zipPath = Path.Combine(distDir, "casesnap-mcp-win-x64.zip");
            var setupExe = Path.Combine(distDir, "casesnap-mcp-setup.exe");
            Assert.True(File.Exists(zipPath), "Missing portable zip");
            Assert.True(File.Exists(setupExe), "Missing setup exe");

            // Verify portable zip contains required files
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Contains("CaseSnap.Server.exe", names);
                Assert.Contains("wwwroot/index.html", names);
                Assert.Contains(".playwright/node/win32_x64/node.exe", names);
                Assert.Contains("onnxruntime.dll", names);
            }

            // Execute setup.exe in completely isolated temp directories (no real config/registry/autostart touched)
            var installDir = Path.Combine(tempDir, "isolated-install", "app");
            var dataDir = Path.Combine(tempDir, "isolated-data");
            Directory.CreateDirectory(dataDir);
            var existingEvidence = Path.Combine(dataDir, "preserved-evidence.txt");
            File.WriteAllText(existingEvidence, "do-not-delete");

            var installRes = RunProcess(setupExe, [
                "--install-dir", installDir,
                "--data-dir", dataDir,
                "--silent",
                "--setup-args", "setup --no-open --clients none --no-autostart --skip-model"
            ]);
            Assert.True(installRes.ExitCode == 0, $"setup.exe install failed:\n{installRes.StdOut}\n{installRes.StdErr}");

            Assert.True(File.Exists(Path.Combine(installDir, "CaseSnap.Server.exe")));
            Assert.True(File.Exists(Path.Combine(installDir, "wwwroot", "index.html")));
            Assert.True(File.Exists(Path.Combine(installDir, "repair.cmd")));
            Assert.True(File.Exists(Path.Combine(installDir, "uninstall.cmd")));
            Assert.True(File.Exists(existingEvidence));

            var logPath = Path.Combine(dataDir, "invocations.log");
            Assert.True(File.Exists(logPath), "Expected installer to invoke CaseSnap.Server.exe setup");
            var logAfterInstall = File.ReadAllText(logPath);
            Assert.Contains("setup --no-open --clients none --no-autostart --skip-model", logAfterInstall);

            // Repair preserves data and stops + re-installs + re-runs setup
            var repairRes = RunProcess(setupExe, [
                "--install-dir", installDir,
                "--data-dir", dataDir,
                "--repair",
                "--silent",
                "--setup-args", "setup --no-open --clients none --no-autostart --skip-model"
            ]);
            Assert.True(repairRes.ExitCode == 0, $"setup.exe repair failed:\n{repairRes.StdOut}\n{repairRes.StdErr}");
            Assert.True(File.Exists(existingEvidence));
            Assert.Contains("stop", File.ReadAllText(logPath));

            // Uninstall invokes uninstall command, removes app dir, preserves user data
            var uninstallRes = RunProcess(setupExe, [
                "--install-dir", installDir,
                "--data-dir", dataDir,
                "--uninstall",
                "--silent"
            ]);
            Assert.True(uninstallRes.ExitCode == 0, $"setup.exe uninstall failed:\n{uninstallRes.StdOut}\n{uninstallRes.StdErr}");
            Assert.Contains("uninstall", File.ReadAllText(logPath));
            Assert.False(File.Exists(Path.Combine(installDir, "CaseSnap.Server.exe")));
            Assert.True(File.Exists(existingEvidence), "Uninstall must preserve user data by default");
        }
        finally
        {
            SafeDeleteDir(tempDir);
        }
    }
}
