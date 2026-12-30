using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaseSnap.Server.Services;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class UpdateVerificationTests : IDisposable
{
    private readonly string _tempDir;

    public UpdateVerificationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "casesnap-update-verify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void EmbeddedTrust_IsEitherAbsentOrConfiguredWithValidRepositoryAndPublicKey()
    {
        var repo = UpdateTrust.DefaultRepository;
        if (repo.Length == 0)
        {
            Assert.Empty(UpdateTrust.DefaultPublicKeyPem);
            Assert.Throws<CryptographicException>(() => UpdateTrust.CreateTrustedPublicRsa());
            return;
        }
        Assert.True(UpdateTrust.IsConfigured(repo, UpdateTrust.DefaultPublicKeyPem));
        Assert.Matches(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", repo);
        Assert.DoesNotContain("dummy", repo, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example", repo, StringComparison.OrdinalIgnoreCase);

        using var rsa = UpdateTrust.CreateTrustedPublicRsa();
        Assert.True(rsa.KeySize >= 2048, $"Expected RSA key size >= 2048, got {rsa.KeySize}");
        Assert.Contains("BEGIN PUBLIC KEY", UpdateTrust.DefaultPublicKeyPem, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", UpdateTrust.DefaultPublicKeyPem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.1.0", "1.0.0", true)]
    [InlineData("v1.1.0", "1.0.0", true)]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    [InlineData("1.1.0-rc.1", "1.0.0", false)]
    [InlineData("1.1.0-beta.2", "1.0.0", false)]
    [InlineData("v1.2.0-alpha", "1.0.0", false)]
    [InlineData("not-a-semver", "1.0.0", false)]
    [InlineData("", "1.0.0", false)]
    public void SemVer_IsNewerStable_FiltersPrereleasesDowngradesAndInvalidVersions(
        string candidate,
        string current,
        bool expected)
    {
        Assert.Equal(expected, UpdateVerification.IsNewerStable(candidate, current));
    }

    [Fact]
    public void VerifySignedManifest_Succeeds_ForValidRsaPkcs1Sha256SignatureAndMatchingPlatform()
    {
        using var rsa = RSA.Create(2048);
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var sha = new string('a', 64);

        var manifestJson = JsonSerializer.Serialize(new
        {
            version = "1.1.0",
            assets = new[]
            {
                new { os = "windows", arch = "x64", name = "casesnap-mcp-setup.exe", sha256 = sha },
                new { os = "macos", arch = "arm64", name = "casesnap-mcp-arm64.dmg", sha256 = new string('b', 64) },
                new { os = "macos", arch = "x64", name = "casesnap-mcp-x64.dmg", sha256 = new string('c', 64) },
                new { os = "linux", arch = "x64", name = "casesnap-mcp-linux-x64.tar.gz", sha256 = new string('d', 64) }
            }
        });
        var manifestBytes = Encoding.UTF8.GetBytes(manifestJson);
        var sigBase64 = Convert.ToBase64String(
            rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var result = UpdateVerification.VerifySignedManifest(
            manifestBytes,
            sigBase64,
            publicPem,
            expectedVersion: "v1.1.0",
            currentVersion: "1.0.0",
            targetOs: "windows",
            targetArch: "x64");

        Assert.True(result.IsValid, result.Error);
        Assert.NotNull(result.Asset);
        Assert.Equal("1.1.0", result.Version);
        Assert.Equal("casesnap-mcp-setup.exe", result.Asset!.Name);
        Assert.Equal(sha, result.Asset.Sha256);
    }

    [Fact]
    public void VerifySignedManifest_FailsClosed_OnTamperedManifestWrongKeyBadSignatureOrMissingPlatform()
    {
        using var signingRsa = RSA.Create(2048);
        using var otherRsa = RSA.Create(2048);
        var publicPem = signingRsa.ExportSubjectPublicKeyInfoPem();
        var otherPublicPem = otherRsa.ExportSubjectPublicKeyInfoPem();

        var manifestJson = JsonSerializer.Serialize(new
        {
            version = "1.1.0",
            assets = new[]
            {
                new { os = "windows", arch = "x64", name = "casesnap-mcp-setup.exe", sha256 = new string('a', 64) }
            }
        });
        var manifestBytes = Encoding.UTF8.GetBytes(manifestJson);
        var sigBase64 = Convert.ToBase64String(
            signingRsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        // 1. Tampered manifest
        var tamperedBytes = Encoding.UTF8.GetBytes(manifestJson.Replace("1.1.0", "1.1.1"));
        var tampered = UpdateVerification.VerifySignedManifest(
            tamperedBytes, sigBase64, publicPem, "1.1.1", "1.0.0", "windows", "x64");
        Assert.False(tampered.IsValid);

        // 2. Wrong public key
        var wrongKey = UpdateVerification.VerifySignedManifest(
            manifestBytes, sigBase64, otherPublicPem, "1.1.0", "1.0.0", "windows", "x64");
        Assert.False(wrongKey.IsValid);

        // 3. Empty / invalid signature
        var emptySig = UpdateVerification.VerifySignedManifest(
            manifestBytes, "", publicPem, "1.1.0", "1.0.0", "windows", "x64");
        Assert.False(emptySig.IsValid);

        var badBase64 = UpdateVerification.VerifySignedManifest(
            manifestBytes, "not-valid-base64!!!", publicPem, "1.1.0", "1.0.0", "windows", "x64");
        Assert.False(badBase64.IsValid);

        // 4. Empty / invalid public key (no dummy trust)
        var emptyKey = UpdateVerification.VerifySignedManifest(
            manifestBytes, sigBase64, "", "1.1.0", "1.0.0", "windows", "x64");
        Assert.False(emptyKey.IsValid);

        // 5. Missing platform/arch asset
        var wrongPlatform = UpdateVerification.VerifySignedManifest(
            manifestBytes, sigBase64, publicPem, "1.1.0", "1.0.0", "linux", "arm64");
        Assert.False(wrongPlatform.IsValid);

        // 6. Version mismatch against expected release
        var versionMismatch = UpdateVerification.VerifySignedManifest(
            manifestBytes, sigBase64, publicPem, "1.2.0", "1.0.0", "windows", "x64");
        Assert.False(versionMismatch.IsValid);
    }

    [Fact]
    public void VerifySignedManifest_FailsClosed_OnTraversalAssetNamePrereleaseOrBadSha256()
    {
        using var rsa = RSA.Create(2048);
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();

        string Sign(object payload)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            return Convert.ToBase64String(rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        // Path traversal in asset name
        var traversalObj = new
        {
            version = "1.1.0",
            assets = new[] { new { os = "windows", arch = "x64", name = "../evil.exe", sha256 = new string('a', 64) } }
        };
        var traversalRes = UpdateVerification.VerifySignedManifest(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(traversalObj)),
            Sign(traversalObj),
            publicPem,
            "1.1.0",
            "1.0.0",
            "windows",
            "x64");
        Assert.False(traversalRes.IsValid);

        // Prerelease version in manifest
        var preObj = new
        {
            version = "1.1.0-rc.1",
            assets = new[] { new { os = "windows", arch = "x64", name = "casesnap-mcp-setup.exe", sha256 = new string('a', 64) } }
        };
        var preRes = UpdateVerification.VerifySignedManifest(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(preObj)),
            Sign(preObj),
            publicPem,
            "1.1.0-rc.1",
            "1.0.0",
            "windows",
            "x64");
        Assert.False(preRes.IsValid);

        // Malformed SHA-256
        var badShaObj = new
        {
            version = "1.1.0",
            assets = new[] { new { os = "windows", arch = "x64", name = "casesnap-mcp-setup.exe", sha256 = "short" } }
        };
        var badShaRes = UpdateVerification.VerifySignedManifest(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(badShaObj)),
            Sign(badShaObj),
            publicPem,
            "1.1.0",
            "1.0.0",
            "windows",
            "x64");
        Assert.False(badShaRes.IsValid);
    }

    [Fact]
    public async Task VerifyAssetSha256Async_FailsClosed_OnMismatchAndPassesOnExactMatch()
    {
        var filePath = Path.Combine(_tempDir, "casesnap-mcp-setup.exe");
        var payload = Encoding.UTF8.GetBytes("real-release-binary-payload-v1.1.0");
        await File.WriteAllBytesAsync(filePath, payload);

        var expectedHash = PathSafety.ComputeSha256Hex(payload);
        Assert.True(await UpdateVerification.VerifyAssetSha256Async(filePath, expectedHash));
        Assert.False(await UpdateVerification.VerifyAssetSha256Async(filePath, new string('0', 64)));

        // Truncated/corrupted download fails closed
        await File.WriteAllBytesAsync(filePath, payload[..^2]);
        Assert.False(await UpdateVerification.VerifyAssetSha256Async(filePath, expectedHash));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup locks.
        }
    }
}
