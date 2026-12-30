using Xunit;
using static CaseSnap.Packaging.Tests.PackagingTestHelpers;

namespace CaseSnap.Packaging.Tests;

public class PackagingContractTests
{
    [Theory]
    [InlineData("packaging", "README.md")]
    [InlineData("packaging", "windows", "casesnap-mcp.iss")]
    [InlineData("packaging", "windows", "bootstrapper", "CaseSnap.Bootstrapper.csproj")]
    [InlineData("packaging", "windows", "bootstrapper", "Program.cs")]
    [InlineData("packaging", "linux", "install.sh")]
    [InlineData("packaging", "linux", "uninstall.sh")]
    [InlineData("packaging", "linux", "check-deps.sh")]
    [InlineData("packaging", "macos", "Info.plist.template")]
    [InlineData("packaging", "macos", "launcher.sh")]
    [InlineData("packaging", "macos", "uninstall.sh")]
    [InlineData("scripts", "package-windows.ps1")]
    [InlineData("scripts", "package-linux.sh")]
    [InlineData("scripts", "package-macos.sh")]
    [InlineData("scripts", "package-release-manifest.ps1")]
    [InlineData("scripts", "smoke-package.ps1")]
    [InlineData("scripts", "smoke-package.sh")]
    [InlineData(".github", "workflows", "ci.yml")]
    [InlineData(".github", "workflows", "release.yml")]
    public void RequiredPackagingAssetsExist(params string[] pathParts)
    {
        var fullPath = RepoPath(pathParts);
        Assert.True(File.Exists(fullPath), $"Missing required packaging asset: {fullPath}");
    }

    [Fact]
    public void InnoSetupScriptEnforcesPerUserStablePathSetupAndUninstall()
    {
        var iss = File.ReadAllText(RepoPath("packaging", "windows", "casesnap-mcp.iss"));

        Assert.Contains("PrivilegesRequired=lowest", iss);
        Assert.Contains(@"{localappdata}\casesnap-mcp\app", iss);
        Assert.Contains("CaseSnap.Server.exe", iss);
        Assert.Contains("setup", iss);
        Assert.Contains("uninstall", iss);
        Assert.Contains("stop", iss);
        // Must not delete user data directory on uninstall
        Assert.DoesNotContain(@"Type: filesandordirs; Name: ""{localappdata}\casesnap-mcp""", iss);
    }

    [Theory]
    [InlineData("packaging", "linux", "install.sh")]
    [InlineData("packaging", "linux", "uninstall.sh")]
    [InlineData("packaging", "linux", "check-deps.sh")]
    [InlineData("packaging", "macos", "launcher.sh")]
    [InlineData("packaging", "macos", "uninstall.sh")]
    [InlineData("scripts", "package-linux.sh")]
    [InlineData("scripts", "package-macos.sh")]
    [InlineData("scripts", "smoke-package.sh")]
    public void UnixShellScriptsUseLfLineEndingsAndStrictMode(params string[] pathParts)
    {
        var fullPath = RepoPath(pathParts);
        Assert.True(File.Exists(fullPath), $"Missing shell script: {fullPath}");
        var content = File.ReadAllText(fullPath);

        Assert.DoesNotContain("\r\n", content);
        Assert.StartsWith("#!/usr/bin/env bash\n", content);
        Assert.Contains("set -euo pipefail", content);
    }

    [Fact]
    public void LinuxScriptsInvokeSetupUninstallAndNeverSilentlySudo()
    {
        var install = File.ReadAllText(RepoPath("packaging", "linux", "install.sh"));
        var uninstall = File.ReadAllText(RepoPath("packaging", "linux", "uninstall.sh"));
        var checkDeps = File.ReadAllText(RepoPath("packaging", "linux", "check-deps.sh"));

        Assert.Contains("CaseSnap.Server", install);
        Assert.Contains("setup", install);
        Assert.Contains("check-deps.sh", install);
        Assert.Contains("uninstall", uninstall);
        Assert.Contains("ldd", checkDeps);
        var executableLines = (checkDeps + "\n" + install)
            .Split('\n')
            .Select(l => l.TrimStart())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("echo ", StringComparison.Ordinal));
        Assert.DoesNotContain(executableLines, l => l.StartsWith("sudo ", StringComparison.Ordinal));
    }

    [Fact]
    public void MacOsPackagingEnforcesNativeIntelRuntimeVerificationAndDmgEjectCheck()
    {
        var pkg = File.ReadAllText(RepoPath("scripts", "package-macos.sh"));
        var plist = File.ReadAllText(RepoPath("packaging", "macos", "Info.plist.template"));
        var launcher = File.ReadAllText(RepoPath("packaging", "macos", "launcher.sh"));

        Assert.Contains("osx-x64", pkg);
        Assert.Contains("osx-arm64", pkg);
        Assert.Contains("libonnxruntime.dylib", pkg);
        Assert.Contains("x86_64", pkg);
        Assert.Contains("lipo", pkg);
        Assert.Contains("codesign", pkg);
        Assert.Contains("notarytool", pkg);
        Assert.Contains("stapler", pkg);
        Assert.Contains("hdiutil", pkg);
        Assert.Contains("CaseSnap.Server", launcher);
        Assert.Contains("setup", launcher);
        Assert.Contains("CFBundleExecutable", plist);
        Assert.Contains("CFBundleShortVersionString", plist);
    }

    [Fact]
    public void ReleaseWorkflowHasAllTargetsGatesSigningManifestAndDraftBeforePublish()
    {
        var workflow = File.ReadAllText(RepoPath(".github", "workflows", "release.yml"));

        // Exact release assets
        Assert.Contains("casesnap-mcp-setup.exe", workflow);
        Assert.Contains("casesnap-mcp-win-x64.zip", workflow);
        Assert.Contains("casesnap-mcp-arm64.dmg", workflow);
        Assert.Contains("casesnap-mcp-x64.dmg", workflow);
        Assert.Contains("casesnap-mcp-linux-x64.tar.gz", workflow);

        // Checksums, manifest & signature
        Assert.Contains("SHA256SUMS", workflow);
        Assert.Contains("update-manifest.json", workflow);
        Assert.Contains("update-manifest.sig", workflow);
        Assert.Contains("build-manifest.json", workflow);

        // Gates: test -> builds -> draft -> publish
        var testIdx = workflow.IndexOf("test:", StringComparison.Ordinal);
        var draftIdx = workflow.IndexOf("draft-release:", StringComparison.Ordinal);
        var publishIdx = workflow.IndexOf("publish-release:", StringComparison.Ordinal);
        Assert.True(testIdx >= 0, "Missing test gate job");
        Assert.True(draftIdx > testIdx, "draft-release must follow test job");
        Assert.True(publishIdx > draftIdx, "publish-release must follow draft-release job");

        Assert.Contains("draft", workflow);
        Assert.Contains("UPDATE_MANIFEST_SIGNING_KEY_PEM", workflow);
        Assert.Contains("contents: write", workflow);
    }

    [Fact]
    public void PackagingReadmeDocumentsBuildRunSmokeAndSigningSteps()
    {
        var readme = File.ReadAllText(RepoPath("packaging", "README.md"));

        Assert.Contains("package-windows.ps1", readme);
        Assert.Contains("package-linux.sh", readme);
        Assert.Contains("package-macos.sh", readme);
        Assert.Contains("package-release-manifest.ps1", readme);
        Assert.Contains("smoke-package.ps1", readme);
        Assert.Contains("update-manifest.json", readme);
        Assert.Contains("update-manifest.sig", readme);
        Assert.Contains("libonnxruntime.dylib", readme);
    }
}
