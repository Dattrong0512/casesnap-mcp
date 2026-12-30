using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace CaseSnap.Server.Services;

public static partial class UpdateTrust
{
    public const string RepositoryMetadataKey = "CaseSnap.Update.Repository";
    public const string PublicKeyMetadataKey = "CaseSnap.Update.PublicKeyPem";
    public const int MinimumRsaKeySizeBits = 2048;

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled)]
    private static partial Regex RepoRegex();

    public static string DefaultRepository => GetAssemblyMetadata(RepositoryMetadataKey)?.Trim() ?? "";
    public static string DefaultPublicKeyPem => GetAssemblyMetadata(PublicKeyMetadataKey)?.Trim() ?? "";

    public static bool IsConfigured(string repository, string publicKeyPem)
    {
        if (!RepoRegex().IsMatch(repository) || string.IsNullOrWhiteSpace(publicKeyPem)) return false;
        try
        {
            using var key = CreateTrustedPublicRsa(publicKeyPem);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    public static RSA CreateTrustedPublicRsa(string? publicKeyPem = null)
    {
        var pem = string.IsNullOrWhiteSpace(publicKeyPem) ? DefaultPublicKeyPem : publicKeyPem.Trim();
        if (pem.Length == 0)
            throw new CryptographicException("The update verification public key is not configured.");
        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new CryptographicException("Update trust root must be an RSA public key, never a private key.");
        }

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < MinimumRsaKeySizeBits)
            {
                throw new CryptographicException(
                    $"Update RSA public key size {rsa.KeySize} is below minimum {MinimumRsaKeySizeBits} bits.");
            }

            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    public static string CurrentOs()
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        return "linux";
    }

    public static string CurrentArch() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X64 => "x64",
        _ => RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()
    };

    private static string? GetAssemblyMetadata(string key) =>
        typeof(UpdateTrust).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .LastOrDefault(a => string.Equals(a.Key, key, StringComparison.Ordinal))
            ?.Value;
}

public sealed record UpdateStatusResponse(
    string CurrentVersion,
    string? Version,
    bool Available,
    bool Busy,
    bool Scheduled,
    string Message,
    string? Notes,
    string? Url,
    bool ShowPopup);

public sealed record UpdateDeferRequest(
    string? Version = null,
    int? Hours = null);

public sealed record UpdateApplyRequest(
    bool Confirm = false,
    string? Version = null);

public sealed record UpdateClaimRequest(
    string? TabId = null);

public sealed record UpdateManifest(
    string Version,
    List<UpdateManifestAsset> Assets);

public sealed record UpdateManifestAsset(
    string Os,
    string Arch,
    string Name,
    string Sha256);

public sealed record VerifiedUpdateAsset(
    string Version,
    string Os,
    string Arch,
    string Name,
    string Sha256);

public sealed record ManifestVerificationResult(
    bool IsValid,
    string? Version,
    VerifiedUpdateAsset? Asset,
    string? Error);

public sealed record UpdateReleaseCandidate(
    string Version,
    string? Notes,
    string HtmlUrl,
    string ManifestUrl,
    string SignatureUrl,
    Dictionary<string, string> AssetUrls);

public sealed record UpdateHealthCheckResult(
    bool Healthy,
    string Message);

public sealed record UpdateUpgradeResult(
    bool Succeeded,
    bool RolledBack,
    string? InstalledVersion,
    string Message);

public sealed class UpdatePersistedState
{
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string? LatestVersion { get; set; }
    public string? LatestNotes { get; set; }
    public string? LatestUrl { get; set; }
    public string? ManifestUrl { get; set; }
    public string? SignatureUrl { get; set; }
    public string? AssetUrl { get; set; }
    public string? AssetName { get; set; }
    public string? AssetSha256 { get; set; }
    public string? SnoozedVersion { get; set; }
    public DateTimeOffset? SnoozedUntil { get; set; }
    public string? PopupClaimedVersion { get; set; }
    public string? PopupClaimedTabId { get; set; }
    public string? NotificationSentVersion { get; set; }
    public bool FallbackPopupPending { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class UpdateOptions
{
    public string Repository { get; set; } = UpdateTrust.DefaultRepository;
    public string PublicKeyPem { get; set; } = UpdateTrust.DefaultPublicKeyPem;
    public string? CurrentVersion { get; set; }
    public string Os { get; set; } = UpdateTrust.CurrentOs();
    public string Arch { get; set; } = UpdateTrust.CurrentArch();
    public string InstallRoot { get; set; } = AppContext.BaseDirectory;
    public string GitHubApiBaseUrl { get; set; } = "https://api.github.com";
    public bool AllowInsecureLocalFeedForTesting { get; set; }
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan SnoozeDuration { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan ActivityPollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
    public string? SessionToken { get; set; }
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;
    public Func<string, CancellationToken, Task<UpdateHealthCheckResult>>? PostUpgradeHealthCheck { get; set; }
}

public interface IUpdateReleaseClient
{
    Task<IReadOnlyList<UpdateReleaseCandidate>> FetchReleaseCandidatesAsync(CancellationToken ct);
    Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct);
    Task DownloadToFileAsync(string url, string destinationPath, CancellationToken ct);
}

public interface IUpdateNotifier
{
    Task<bool> NotifyUpdateAvailableAsync(string version, string notes, string localUrl, CancellationToken ct);
}

public interface IUpdateUpgradeExecutor
{
    Task<UpdateUpgradeResult> ApplyVerifiedUpdateAsync(
        VerifiedUpdateAsset asset,
        string assetUrl,
        string dataRoot,
        string installRoot,
        CancellationToken ct);
}

public interface IUpdateActivityProbe
{
    Task<bool> IsBusyAsync(CancellationToken ct);
}

public enum LocalAuthOutcome
{
    Allowed,
    Unauthorized,
    Forbidden
}

public sealed record LocalAuthResult(LocalAuthOutcome Outcome, string? Reason = null);

public interface IUpdateLocalAuthValidator
{
    Task<LocalAuthResult> ValidateAsync(HttpContext context, bool requireAuthenticatedSession, CancellationToken ct);
}
