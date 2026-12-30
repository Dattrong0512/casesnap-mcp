using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using CaseSnap.Server.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CaseSnap.Server.Services;

public static class EvidenceActiveWriteGuard
{
    private static readonly ConcurrentDictionary<string, int> ActiveWrites = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<Dictionary<string, int>?> AmbientWrites = new();

    // Legacy overload is kept for callers that operate directly on a store in tests.
    // It is ambient to the current operation so an unrelated data directory using the
    // same R001 identifier cannot block deletion.
    public static IDisposable AcquireWriteLease(string runId)
    {
        var key = NormalizeRunId(runId);
        var ambient = AmbientWrites.Value ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ambient[key] = ambient.GetValueOrDefault(key) + 1;
        return new WriteLease(null, key);
    }

    public static bool HasActiveWrites(string runId)
    {
        var key = NormalizeRunId(runId);
        return AmbientWrites.Value?.GetValueOrDefault(key) > 0 ||
               (ActiveWrites.TryGetValue(key, out var count) && count > 0);
    }

    public static IDisposable AcquireWriteLease(string dataRoot, string runId)
    {
        var key = ScopedKey(dataRoot, runId);
        ActiveWrites.AddOrUpdate(key, 1, (_, current) => current + 1);
        return new WriteLease(key, null);
    }

    public static bool HasActiveWrites(string dataRoot, string runId) =>
        ActiveWrites.TryGetValue(ScopedKey(dataRoot, runId), out var count) && count > 0;

    private static string NormalizeRunId(string runId) =>
        string.IsNullOrWhiteSpace(runId) ? "_global" : runId.Trim();

    private static string ScopedKey(string dataRoot, string runId) =>
        $"{Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}\n{NormalizeRunId(runId)}";

    private sealed class WriteLease(string? scopedKey, string? ambientKey) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (scopedKey is not null)
            {
                ActiveWrites.AddOrUpdate(scopedKey, 0, (_, current) => Math.Max(0, current - 1));
                if (ActiveWrites.TryGetValue(scopedKey, out var remaining) && remaining <= 0)
                    ActiveWrites.TryRemove(new KeyValuePair<string, int>(scopedKey, 0));
            }
            if (ambientKey is not null && AmbientWrites.Value is { } ambient)
            {
                var remaining = ambient.GetValueOrDefault(ambientKey) - 1;
                if (remaining <= 0) ambient.Remove(ambientKey);
                else ambient[ambientKey] = remaining;
            }
        }
    }
}

public sealed record RetentionSweepResult(
    int SweptRuns,
    int DeletedArtifacts,
    int DeletedExports,
    long FreedBytes,
    int SkippedActiveRuns,
    List<string> Warnings);

public static class EvidenceRetention
{
    private static readonly ConditionalWeakTable<IHostApplicationLifetime, object> RegisteredHosts = new();

    public static bool IsRunClosed(string? status) =>
        status is RunStatuses.Completed or RunStatuses.Cancelled or RunStatuses.Interrupted;

    public static async Task<RetentionSweepResult> RunRetentionSweepAsync(
        JsonDataStore store,
        TimeSpan retentionPeriod,
        DateTimeOffset? utcNow = null,
        long minFreeDiskBytes = 100L * 1024 * 1024,
        CancellationToken ct = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var cutoff = now - retentionPeriod;
        var warnings = new List<string>();

        CheckDiskSpaceWarning(store.DataRoot, minFreeDiskBytes, warnings);

        return await store.WriteAsync(state =>
        {
            var sweptRuns = 0;
            var deletedArtifacts = 0;
            var deletedExports = 0;
            long freedBytes = 0;
            var skippedActiveRuns = 0;

            foreach (var run in state.Runs.Values)
            {
                var liveArtifacts = run.Cases
                    .SelectMany(c => c.Attempts.Concat(c.DiagnosticReplays))
                    .SelectMany(a => a.Artifacts)
                    .Where(a => !a.IsDeleted)
                    .ToList();

                if (liveArtifacts.Count == 0)
                {
                    continue;
                }

                if (!IsRunClosed(run.Status) || EvidenceActiveWriteGuard.HasActiveWrites(run.RunId) ||
                    EvidenceActiveWriteGuard.HasActiveWrites(store.DataRoot, run.RunId))
                {
                    skippedActiveRuns++;
                    continue;
                }

                var runRefTime = run.CompletedAt ?? run.UpdatedAt;
                var deletedInRun = 0;
                foreach (var art in liveArtifacts)
                {
                    var artAge = art.AttemptId.StartsWith("replay-", StringComparison.Ordinal) || art.CreatedAt <= runRefTime
                        ? art.CreatedAt : runRefTime;
                    if (artAge > cutoff)
                    {
                        continue;
                    }

                    store.TryDeleteDataFile(art.RelativePath);
                    art.IsDeleted = true;
                    art.DeletedAt = now;
                    art.Preview = string.Empty;
                    deletedArtifacts++;
                    deletedInRun++;
                    freedBytes += art.SizeBytes;
                }

                if (deletedInRun > 0)
                {
                    sweptRuns++;
                    run.EvidenceIncomplete = true;
                    run.Seq++;
                    run.UpdatedAt = now;
                    run.Events.Add(new RunEvent
                    {
                        Seq = run.Seq,
                        Type = "evidence.retention_deleted",
                        Message = $"Retention policy removed {deletedInRun} expired evidence file(s); historical verdict preserved.",
                        Timestamp = now
                    });
                }
            }

            foreach (var exp in state.Exports.Values.ToList())
            {
                if (EvidenceActiveWriteGuard.HasActiveWrites(exp.RunId))
                {
                    continue;
                }

                if (exp.CreatedAt > cutoff)
                {
                    continue;
                }

                try
                {
                    var fullPath = store.ResolveExportFile(exp.RelativePath);
                    if (File.Exists(fullPath))
                    {
                        File.Delete(fullPath);
                    }
                }
                catch
                {
                    // Ignore already-removed export files.
                }

                state.Exports.Remove(exp.ExportId);
                deletedExports++;
                freedBytes += exp.SizeBytes;
            }

            return new RetentionSweepResult(
                sweptRuns,
                deletedArtifacts,
                deletedExports,
                freedBytes,
                skippedActiveRuns,
                warnings);
        }, ct);
    }

    public static void RegisterWithLifetime(IServiceProvider services)
    {
        var lifetime = services.GetService<IHostApplicationLifetime>();
        var store = services.GetService<JsonDataStore>();
        if (lifetime is null || store is null)
        {
            return;
        }

        lock (RegisteredHosts)
        {
            if (RegisteredHosts.TryGetValue(lifetime, out _))
            {
                return;
            }

            RegisteredHosts.Add(lifetime, new object());
        }

        var config = services.GetService<IConfiguration>();
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("CaseSnap.EvidenceRetention");

        var enabled = !bool.TryParse(config?["CaseSnap:RetentionEnabled"], out var parsedEnabled) || parsedEnabled;
        if (!enabled)
        {
            return;
        }

        var retentionDays = double.TryParse(config?["CaseSnap:RetentionDays"], out var parsedDays) ? parsedDays : 30.0;
        if (retentionDays <= 0)
        {
            return;
        }

        var intervalSeconds = int.TryParse(config?["CaseSnap:RetentionSweepIntervalSeconds"], out var parsedInterval)
            ? Math.Max(1, parsedInterval)
            : 3600;

        var minFreeDiskBytes = long.TryParse(config?["CaseSnap:MinFreeDiskBytes"], out var parsedMinDisk)
            ? Math.Max(0, parsedMinDisk)
            : 100L * 1024 * 1024;

        var retentionPeriod = TimeSpan.FromDays(retentionDays);
        var interval = TimeSpan.FromSeconds(intervalSeconds);

        lifetime.ApplicationStarted.Register(() =>
        {
            var stopping = lifetime.ApplicationStopping;
            _ = Task.Run(async () =>
            {
                try
                {
                    await SweepSafeAsync(store, retentionPeriod, minFreeDiskBytes, logger, stopping);
                    using var timer = new PeriodicTimer(interval);
                    while (await timer.WaitForNextTickAsync(stopping))
                    {
                        await SweepSafeAsync(store, retentionPeriod, minFreeDiskBytes, logger, stopping);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal host shutdown.
                }
            }, stopping);
        });
    }

    private static async Task SweepSafeAsync(
        JsonDataStore store,
        TimeSpan retentionPeriod,
        long minFreeDiskBytes,
        ILogger? logger,
        CancellationToken ct)
    {
        try
        {
            var result = await RunRetentionSweepAsync(store, retentionPeriod, minFreeDiskBytes: minFreeDiskBytes, ct: ct);
            foreach (var warning in result.Warnings)
            {
                logger?.LogWarning("{Warning}", warning);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Evidence retention sweep failed.");
        }
    }

    private static void CheckDiskSpaceWarning(string dataRoot, long minFreeDiskBytes, List<string> warnings)
    {
        if (minFreeDiskBytes <= 0)
        {
            return;
        }

        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dataRoot));
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < minFreeDiskBytes)
            {
                warnings.Add(
                    $"Low disk space on {drive.Name}: {drive.AvailableFreeSpace / (1024 * 1024)} MB remaining.");
            }
        }
        catch
        {
            // Ignore drive inspection failures on restricted environments.
        }
    }
}
