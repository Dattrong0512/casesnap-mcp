using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CaseSnap.Server.Services;

public sealed class GitHubUpdateReleaseClient : IUpdateReleaseClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly UpdateOptions _options;

    public GitHubUpdateReleaseClient(UpdateOptions options, HttpClient? httpClient = null)
    {
        _options = options;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _ownsHttp = true;
        }
    }

    public async Task<IReadOnlyList<UpdateReleaseCandidate>> FetchReleaseCandidatesAsync(CancellationToken ct)
    {
        var baseUrl = _options.GitHubApiBaseUrl.TrimEnd('/');
        var url = $"{baseUrl}/repos/{_options.Repository}/releases?per_page=15";
        EnsureAllowedUrl(url);

        using var req = CreateRequest(url);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<(StableSemVer SemVer, UpdateReleaseCandidate Candidate)>();
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (rel.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var tag = rel.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            if (!UpdateVerification.TryParseStableSemVer(tag, out var semVer))
            {
                continue;
            }

            var htmlUrl = rel.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? "" : "";
            var notes = rel.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;

            string? manifestUrl = null;
            string? sigUrl = null;
            var assetUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (rel.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                    var downloadUrl = asset.TryGetProperty("browser_download_url", out var dlProp) ? dlProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
                    {
                        continue;
                    }

                    if (!UpdateVerification.IsAllowedFeedUrl(downloadUrl, _options.Repository, _options.AllowInsecureLocalFeedForTesting))
                    {
                        continue;
                    }

                    if (name.Equals("update-manifest.json", StringComparison.OrdinalIgnoreCase))
                    {
                        manifestUrl = downloadUrl;
                    }
                    else if (name.Equals("update-manifest.sig", StringComparison.OrdinalIgnoreCase))
                    {
                        sigUrl = downloadUrl;
                    }
                    else
                    {
                        assetUrls[name] = downloadUrl;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(manifestUrl) || string.IsNullOrWhiteSpace(sigUrl))
            {
                continue;
            }

            list.Add((semVer, new UpdateReleaseCandidate(
                semVer.ToString(),
                notes,
                htmlUrl,
                manifestUrl,
                sigUrl,
                assetUrls)));
        }

        return list
            .OrderByDescending(x => x.SemVer)
            .Select(x => x.Candidate)
            .ToList();
    }

    public async Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct)
    {
        EnsureAllowedUrl(url);
        using var req = CreateRequest(url);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task DownloadToFileAsync(string url, string destinationPath, CancellationToken ct)
    {
        EnsureAllowedUrl(url);
        using var req = CreateRequest(url);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var dir = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(dir);
        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
            await using (var local = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await remote.CopyToAsync(local, ct);
                await local.FlushAsync(ct);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private void EnsureAllowedUrl(string url)
    {
        if (!UpdateVerification.IsAllowedFeedUrl(url, _options.Repository, _options.AllowInsecureLocalFeedForTesting))
        {
            throw new DomainValidationException("Update URL is outside the official trusted release feed.", 400);
        }
    }

    private static HttpRequestMessage CreateRequest(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("casesnap-mcp-updater", "1.0"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return req;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}

public sealed class PlatformUpdateNotifier : IUpdateNotifier
{
    public Task<bool> NotifyUpdateAvailableAsync(string version, string notes, string localUrl, CancellationToken ct)
    {
        // Never auto-launch a browser or invoke arbitrary shell commands.
        // Without a native desktop notification channel available, return false so UI shows the fallback popup on first open.
        return Task.FromResult(false);
    }
}

public sealed class SafeUpdateUpgradeExecutor : IUpdateUpgradeExecutor
{
    private static readonly string[] DatabaseFileNames =
    [
        "casesnap-mcp.db",
        "casesnap-mcp.db-wal",
        "casesnap-mcp.db-shm",
        "state.json"
    ];

    private readonly IUpdateReleaseClient _releaseClient;
    private readonly UpdateOptions _options;
    private readonly JsonDataStore _store;

    public SafeUpdateUpgradeExecutor(
        IUpdateReleaseClient releaseClient,
        UpdateOptions options,
        JsonDataStore store)
    {
        _releaseClient = releaseClient;
        _options = options;
        _store = store;
    }

    public async Task<UpdateUpgradeResult> ApplyVerifiedUpdateAsync(
        VerifiedUpdateAsset asset,
        string assetUrl,
        string dataRoot,
        string installRoot,
        CancellationToken ct)
    {
        var updatesRoot = Path.Combine(dataRoot, "updates");
        var stagingDir = Path.Combine(updatesRoot, "staging", $"{asset.Version}-{Guid.NewGuid():N}");
        var backupId = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}";
        var backupRoot = Path.Combine(updatesRoot, "backups", backupId);
        var dataBackupDir = Path.Combine(backupRoot, "data");
        var installBackupDir = Path.Combine(backupRoot, "install");
        var lockPath = Path.Combine(updatesRoot, "update.lock");

        Directory.CreateDirectory(updatesRoot);

        FileStream? fileLock = null;
        try
        {
            try
            {
                fileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                throw new DomainValidationException("Another update operation is already in progress.", 409);
            }

            Directory.CreateDirectory(stagingDir);
            var safeFileName = PathSafety.ValidateSafeFileName(asset.Name);
            var downloadedPath = PathSafety.EnsurePathInsideRoot(stagingDir, Path.Combine(stagingDir, safeFileName));

            // 1. Download asset into isolated temp staging directory (never touches live install dir)
            await _releaseClient.DownloadToFileAsync(assetUrl, downloadedPath, ct);

            // 2. Fail closed on SHA-256 mismatch before modifying anything
            var shaValid = await UpdateVerification.VerifyAssetSha256Async(downloadedPath, asset.Sha256, ct);
            if (!shaValid)
            {
                throw new DomainValidationException(
                    $"Downloaded update asset '{safeFileName}' failed SHA-256 verification. Existing version kept unchanged.",
                    400);
            }

            // 3. Stage payload extraction into temp directory before touching installRoot
            var extractedDir = Path.Combine(stagingDir, "payload");
            Directory.CreateDirectory(extractedDir);
            await StagePayloadAsync(downloadedPath, safeFileName, extractedDir, ct);

            // 4. Backup SQLite database & state (never touches projects/ evidence or exports/)
            BackupDatabaseFiles(dataRoot, dataBackupDir);

            // 5. Backup current installation files for rollback
            Directory.CreateDirectory(installRoot);
            CopyDirectory(installRoot, installBackupDir);

            // 6. Apply staged files into installRoot; rollback on any failure or failed post-upgrade health check
            try
            {
                ApplyStagedDirectory(extractedDir, installRoot);

                var health = await RunPostUpgradeHealthCheckAsync(installRoot, ct);
                if (!health.Healthy)
                {
                    Rollback(installBackupDir, installRoot, dataBackupDir, dataRoot);
                    return new UpdateUpgradeResult(
                        false,
                        true,
                        null,
                        $"Update health check failed ({health.Message}). Rolled back cleanly to previous version; evidence preserved.");
                }

                return new UpdateUpgradeResult(
                    true,
                    false,
                    asset.Version,
                    $"Updated to v{asset.Version} successfully ({health.Message}).");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Rollback(installBackupDir, installRoot, dataBackupDir, dataRoot);
                return new UpdateUpgradeResult(
                    false,
                    true,
                    null,
                    $"Update failed ({ex.Message}). Rolled back cleanly to previous version; evidence preserved.");
            }
        }
        finally
        {
            fileLock?.Dispose();
            TryDeleteDirectory(stagingDir);
        }
    }

    private async Task<UpdateHealthCheckResult> RunPostUpgradeHealthCheckAsync(string installRoot, CancellationToken ct)
    {
        if (_options.PostUpgradeHealthCheck is not null)
        {
            return await _options.PostUpgradeHealthCheck(installRoot, ct);
        }

        if (!Directory.Exists(installRoot) || !Directory.EnumerateFileSystemEntries(installRoot).Any())
        {
            return new UpdateHealthCheckResult(false, "Install directory is empty after upgrade.");
        }

        // Verify store readability (SQLite schema + state integrity)
        await _store.ReadAsync(s => s.ContextVersion, ct);
        return new UpdateHealthCheckResult(true, "Install files and store verified.");
    }

    private static async Task StagePayloadAsync(string downloadedPath, string safeFileName, string extractedDir, CancellationToken ct)
    {
        var header = new byte[4];
        int read;
        await using (var fs = File.OpenRead(downloadedPath))
        {
            read = await fs.ReadAsync(header.AsMemory(0, 4), ct);
        }

        // ZIP archive (PK\x03\x04)
        if (read >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
        {
            using var zip = ZipFile.OpenRead(downloadedPath);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var dest = PathSafety.EnsurePathInsideRoot(extractedDir, Path.Combine(extractedDir, entry.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
            return;
        }

        // GZip / tar.gz archive (\x1f\x8b)
        if (read >= 2 && header[0] == 0x1F && header[1] == 0x8B &&
            safeFileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            await using var fs = File.OpenRead(downloadedPath);
            await using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            await using var tar = new TarReader(gzip);
            while (await tar.GetNextEntryAsync(copyData: false, ct) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                {
                    continue;
                }

                var dest = PathSafety.EnsurePathInsideRoot(extractedDir, Path.Combine(extractedDir, entry.Name));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                await entry.ExtractToFileAsync(dest, overwrite: true, ct);
            }
            return;
        }

        // Direct verified installer/binary artifact staged safely without executing arbitrary shell
        var target = PathSafety.EnsurePathInsideRoot(extractedDir, Path.Combine(extractedDir, safeFileName));
        File.Copy(downloadedPath, target, overwrite: true);
    }

    private static void BackupDatabaseFiles(string dataRoot, string dataBackupDir)
    {
        Directory.CreateDirectory(dataBackupDir);
        foreach (var fileName in DatabaseFileNames)
        {
            var src = Path.Combine(dataRoot, fileName);
            if (File.Exists(src))
            {
                File.Copy(src, Path.Combine(dataBackupDir, fileName), overwrite: true);
            }
        }
    }

    private static void ApplyStagedDirectory(string sourceDir, string installRoot)
    {
        Directory.CreateDirectory(installRoot);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = PathSafety.EnsurePathInsideRoot(installRoot, Path.Combine(installRoot, rel));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var temp = $"{dest}.{Guid.NewGuid():N}.tmp";
            File.Copy(file, temp, overwrite: true);
            File.Move(temp, dest, overwrite: true);
        }
    }

    private static void Rollback(string installBackupDir, string installRoot, string dataBackupDir, string dataRoot)
    {
        if (Directory.Exists(installBackupDir))
        {
            // Restore backed up install files and remove extra files introduced by failed upgrade
            if (Directory.Exists(installRoot))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(installRoot))
                {
                    if (Directory.Exists(entry))
                    {
                        TryDeleteDirectory(entry);
                    }
                    else
                    {
                        TryDeleteFile(entry);
                    }
                }
            }

            CopyDirectory(installBackupDir, installRoot);
        }

        if (Directory.Exists(dataBackupDir))
        {
            foreach (var fileName in DatabaseFileNames)
            {
                var backupFile = Path.Combine(dataBackupDir, fileName);
                var liveFile = Path.Combine(dataRoot, fileName);
                if (File.Exists(backupFile))
                {
                    File.Copy(backupFile, liveFile, overwrite: true);
                }
                else if (fileName.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
                         fileName.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(liveFile);
                }
            }
        }
    }

    private static void CopyDirectory(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = PathSafety.EnsurePathInsideRoot(destinationDir, Path.Combine(destinationDir, rel));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
