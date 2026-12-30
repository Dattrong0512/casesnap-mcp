using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CaseSnap.Server.Services;

public readonly record struct StableSemVer(int Major, int Minor, int Patch) : IComparable<StableSemVer>
{
    public int CompareTo(StableSemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        return Patch.CompareTo(other.Patch);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

public static partial class UpdateVerification
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> AllowedGitHubHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    [GeneratedRegex(@"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:\+[0-9A-Za-z.-]+)?$", RegexOptions.Compiled)]
    private static partial Regex StableSemVerRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled)]
    private static partial Regex Sha256HexRegex();

    public static bool TryParseStableSemVer(string? raw, out StableSemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var match = StableSemVerRegex().Match(raw.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor) ||
            !int.TryParse(match.Groups[3].Value, out var patch))
        {
            return false;
        }

        version = new StableSemVer(major, minor, patch);
        return true;
    }

    public static bool IsNewerStable(string? candidate, string? current)
    {
        if (!TryParseStableSemVer(candidate, out var candVer) ||
            !TryParseStableSemVer(current, out var currVer))
        {
            return false;
        }

        return candVer.CompareTo(currVer) > 0;
    }

    public static string NormalizeOs(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "windows" or "win" or "win32" or "win64" => "windows",
        "macos" or "osx" or "darwin" => "macos",
        "linux" => "linux",
        var other => other
    };

    public static string NormalizeArch(string? raw) => (raw ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "x64" or "amd64" or "x86_64" => "x64",
        "arm64" or "aarch64" => "arm64",
        var other => other
    };

    public static ManifestVerificationResult VerifySignedManifest(
        byte[]? manifestBytes,
        string? signatureBase64,
        string? publicKeyPem,
        string expectedVersion,
        string currentVersion,
        string targetOs,
        string targetArch)
    {
        if (manifestBytes is null || manifestBytes.Length == 0)
        {
            return Fail("Update manifest payload is empty.");
        }

        if (string.IsNullOrWhiteSpace(signatureBase64))
        {
            return Fail("Update manifest signature is missing.");
        }

        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return Fail("Trusted update public key is missing.");
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            return Fail("Update manifest signature is not valid base64.");
        }

        if (signatureBytes.Length == 0)
        {
            return Fail("Update manifest signature is empty.");
        }

        try
        {
            using var rsa = UpdateTrust.CreateTrustedPublicRsa(publicKeyPem);
            var validSig = rsa.VerifyData(
                manifestBytes,
                signatureBytes,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            if (!validSig)
            {
                return Fail("Update manifest RSA SHA-256 signature verification failed.");
            }
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return Fail($"Trusted public key or signature verification failed: {ex.Message}");
        }

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, ManifestJsonOptions);
        }
        catch (JsonException)
        {
            return Fail("Signed update manifest is not valid JSON.");
        }

        if (manifest is null || manifest.Assets is null || manifest.Assets.Count == 0)
        {
            return Fail("Signed update manifest does not declare any assets.");
        }

        if (!TryParseStableSemVer(manifest.Version, out var manifestVer))
        {
            return Fail("Signed update manifest version is not a valid stable semantic version.");
        }

        if (!TryParseStableSemVer(expectedVersion, out var expectedVer) || manifestVer != expectedVer)
        {
            return Fail("Signed update manifest version does not match the release tag version.");
        }

        if (!TryParseStableSemVer(currentVersion, out var currVer) || manifestVer.CompareTo(currVer) <= 0)
        {
            return Fail("Signed update manifest version is not newer than the current version.");
        }

        var normalizedOs = NormalizeOs(targetOs);
        var normalizedArch = NormalizeArch(targetArch);
        var matchingAssets = manifest.Assets
            .Where(a => a is not null &&
                        NormalizeOs(a.Os) == normalizedOs &&
                        NormalizeArch(a.Arch) == normalizedArch)
            .ToList();

        if (matchingAssets.Count != 1)
        {
            return Fail($"No unique compatible asset found in signed manifest for {normalizedOs}/{normalizedArch}.");
        }

        var matched = matchingAssets[0];
        string safeName;
        try
        {
            safeName = PathSafety.ValidateSafeFileName(matched.Name);
        }
        catch (DomainValidationException ex)
        {
            return Fail($"Signed manifest asset name is unsafe: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(matched.Sha256) || !Sha256HexRegex().IsMatch(matched.Sha256.Trim()))
        {
            return Fail("Signed manifest asset SHA-256 checksum is invalid.");
        }

        var verified = new VerifiedUpdateAsset(
            manifestVer.ToString(),
            normalizedOs,
            normalizedArch,
            safeName,
            matched.Sha256.Trim().ToLowerInvariant());

        return new ManifestVerificationResult(true, verified.Version, verified, null);
    }

    public static async Task<bool> VerifyAssetSha256Async(
        string filePath,
        string expectedSha256Hex,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !File.Exists(filePath) ||
            string.IsNullOrWhiteSpace(expectedSha256Hex) ||
            !Sha256HexRegex().IsMatch(expectedSha256Hex.Trim()))
        {
            return false;
        }

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedSha256Hex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        await using var stream = File.OpenRead(filePath);
        var actualBytes = await SHA256.HashDataAsync(stream, ct);
        return actualBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    public static bool IsAllowedFeedUrl(string? url, string repository, bool allowInsecureLocalFeed)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (allowInsecureLocalFeed && uri.IsLoopback && uri.Scheme is "http" or "https")
        {
            return true;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!AllowedGitHubHosts.Contains(uri.Host))
        {
            return false;
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var expectedPrefix = $"/{repository.Trim('/')}/";
            return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }

        if (uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            var expectedPrefix = $"/repos/{repository.Trim('/')}/";
            return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static ManifestVerificationResult Fail(string error) =>
        new(false, null, null, error);
}
