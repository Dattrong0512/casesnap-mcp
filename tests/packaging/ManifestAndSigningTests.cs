using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using static CaseSnap.Packaging.Tests.PackagingTestHelpers;

namespace CaseSnap.Packaging.Tests;

public class ManifestAndSigningTests
{
    [Fact]
    public void GeneratesVerifiableSha256SumsUpdateManifestAndRsaPkcs1Signature()
    {
        var tempDir = CreateIsolatedTempDir("manifest");
        try
        {
            var distDir = Path.Combine(tempDir, "dist");
            Directory.CreateDirectory(distDir);

            // Create realistic dummy release assets for all 5 expected outputs
            var files = new Dictionary<string, byte[]>
            {
                ["casesnap-mcp-setup.exe"] = Encoding.UTF8.GetBytes("win-setup-binary-v1.2.3"),
                ["casesnap-mcp-win-x64.zip"] = Encoding.UTF8.GetBytes("win-portable-zip-v1.2.3"),
                ["casesnap-mcp-arm64.dmg"] = Encoding.UTF8.GetBytes("macos-arm64-dmg-v1.2.3"),
                ["casesnap-mcp-x64.dmg"] = Encoding.UTF8.GetBytes("macos-x64-dmg-v1.2.3"),
                ["casesnap-mcp-linux-x64.tar.gz"] = Encoding.UTF8.GetBytes("linux-x64-targz-v1.2.3"),
            };
            foreach (var (name, bytes) in files)
            {
                File.WriteAllBytes(Path.Combine(distDir, name), bytes);
            }

            // Generate ephemeral RSA-2048 key pair in isolated temp dir
            using var rsa = RSA.Create(2048);
            var privatePemPath = Path.Combine(tempDir, "signing-private.pem");
            var publicPemPath = Path.Combine(tempDir, "signing-public.pem");
            File.WriteAllText(privatePemPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(publicPemPath, rsa.ExportSubjectPublicKeyInfoPem());

            var script = RepoPath("scripts", "package-release-manifest.ps1");
            Assert.True(File.Exists(script), $"Missing script: {script}");

            var res = RunPowerShellScript(script, [
                "-DistDir", distDir,
                "-Version", "1.2.3",
                "-CommitSha", "0123456789abcdef0123456789abcdef01234567",
                "-PrivateKeyPath", privatePemPath,
                "-PublicKeyPath", publicPemPath,
                "-RequireAllTargets"
            ]);

            Assert.True(res.ExitCode == 0, $"Manifest generation failed ({res.ExitCode}):\nSTDOUT:\n{res.StdOut}\nSTDERR:\n{res.StdErr}");

            var manifestPath = Path.Combine(distDir, "update-manifest.json");
            var sigPath = Path.Combine(distDir, "update-manifest.sig");
            var sumsPath = Path.Combine(distDir, "SHA256SUMS");
            var buildManifestPath = Path.Combine(distDir, "build-manifest.json");

            Assert.True(File.Exists(manifestPath));
            Assert.True(File.Exists(sigPath));
            Assert.True(File.Exists(sumsPath));
            Assert.True(File.Exists(buildManifestPath));

            // 1. Validate exact update-manifest.json contract expected by Update agent:
            // {version, assets: [{os, arch, name, sha256}]}
            var manifestBytes = File.ReadAllBytes(manifestPath);
            using var doc = JsonDocument.Parse(manifestBytes);
            var root = doc.RootElement;
            Assert.Equal("1.2.3", root.GetProperty("version").GetString());

            var assets = root.GetProperty("assets").EnumerateArray().ToList();
            Assert.Equal(4, assets.Count);

            var expectedTargets = new[]
            {
                ("windows", "x64", "casesnap-mcp-setup.exe"),
                ("macos", "arm64", "casesnap-mcp-arm64.dmg"),
                ("macos", "x64", "casesnap-mcp-x64.dmg"),
                ("linux", "x64", "casesnap-mcp-linux-x64.tar.gz"),
            };

            foreach (var (os, arch, name) in expectedTargets)
            {
                var entry = assets.Single(a =>
                    a.GetProperty("os").GetString() == os &&
                    a.GetProperty("arch").GetString() == arch);
                Assert.Equal(name, entry.GetProperty("name").GetString());
                var expectedSha = Convert.ToHexString(SHA256.HashData(files[name])).ToLowerInvariant();
                Assert.Equal(expectedSha, entry.GetProperty("sha256").GetString());
            }

            // 2. Validate update-manifest.sig is Base64 RSA SHA256 PKCS#1 v1.5 over exact manifest bytes
            var sigBase64 = File.ReadAllText(sigPath).Trim();
            var sigBytes = Convert.FromBase64String(sigBase64);
            Assert.True(
                rsa.VerifyData(manifestBytes, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                "RSA SHA256 PKCS1 signature verification failed against update-manifest.json bytes.");

            // 3. Validate SHA256SUMS covers all 5 assets
            var sumsLines = File.ReadAllLines(sumsPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            Assert.Equal(5, sumsLines.Count);
            foreach (var (name, bytes) in files)
            {
                var expectedSha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                Assert.Contains($"{expectedSha}  {name}", sumsLines);
            }

            // 4. Verify mode succeeds on untampered artifacts
            var verifyOk = RunPowerShellScript(script, [
                "-DistDir", distDir,
                "-PublicKeyPath", publicPemPath,
                "-Verify",
                "-RequireAllTargets"
            ]);
            Assert.True(verifyOk.ExitCode == 0, $"Verify mode failed:\n{verifyOk.StdOut}\n{verifyOk.StdErr}");

            // 5. Tampering with manifest breaks signature verification
            File.WriteAllText(manifestPath, Encoding.UTF8.GetString(manifestBytes).Replace("1.2.3", "9.9.9"));
            var verifyTampered = RunPowerShellScript(script, [
                "-DistDir", distDir,
                "-PublicKeyPath", publicPemPath,
                "-Verify",
                "-RequireAllTargets"
            ]);
            Assert.NotEqual(0, verifyTampered.ExitCode);
        }
        finally
        {
            SafeDeleteDir(tempDir);
        }
    }

    [Fact]
    public void RequireAllTargetsGateFailsWhenAnyPlatformAssetIsMissing()
    {
        var tempDir = CreateIsolatedTempDir("missing-asset");
        try
        {
            var distDir = Path.Combine(tempDir, "dist");
            Directory.CreateDirectory(distDir);
            // Missing casesnap-mcp-x64.dmg (Intel macOS)
            File.WriteAllText(Path.Combine(distDir, "casesnap-mcp-setup.exe"), "x");
            File.WriteAllText(Path.Combine(distDir, "casesnap-mcp-win-x64.zip"), "x");
            File.WriteAllText(Path.Combine(distDir, "casesnap-mcp-arm64.dmg"), "x");
            File.WriteAllText(Path.Combine(distDir, "casesnap-mcp-linux-x64.tar.gz"), "x");

            var script = RepoPath("scripts", "package-release-manifest.ps1");
            var res = RunPowerShellScript(script, [
                "-DistDir", distDir,
                "-Version", "1.0.0",
                "-RequireAllTargets"
            ]);

            Assert.NotEqual(0, res.ExitCode);
            Assert.Contains("casesnap-mcp-x64.dmg", res.StdOut + res.StdErr);
        }
        finally
        {
            SafeDeleteDir(tempDir);
        }
    }
}
