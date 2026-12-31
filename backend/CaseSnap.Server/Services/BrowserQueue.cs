using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public sealed class BrowserQueue : BackgroundService
{
    private static readonly JsonSerializerOptions CloneJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private abstract record QueueWorkItem;
    private sealed record BrowserWorkItem(string RunId, string CaseId, string AttemptId) : QueueWorkItem;
    private sealed record ReplayWorkItem(Func<CancellationToken, Task> Execute) : QueueWorkItem;
    private sealed record SyncWorkItem(SyncPagesRequest Request, TaskCompletionSource<SyncPagesResponse> Completion) : QueueWorkItem;

    private readonly JsonDataStore _store;
    private readonly BrowserRunner _browserRunner;
    private readonly ContextService _contextService;
    private readonly ILogger<BrowserQueue> _logger;

    private readonly Channel<QueueWorkItem> _channel = Channel.CreateUnbounded<QueueWorkItem>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _runTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _idleLock = new();
    private int _pendingCount;
    private TaskCompletionSource _idleTcs = CreateCompletedTcs();

    public BrowserQueue(
        JsonDataStore store,
        BrowserRunner browserRunner,
        ContextService contextService,
        ILogger<BrowserQueue> logger)
    {
        _store = store;
        _browserRunner = browserRunner;
        _contextService = contextService;
        _logger = logger;
    }

    public void Enqueue(string runId, string caseId, string attemptId)
    {
        ResetRunCancellationIfNeeded(runId);
        IncrementPending();
        _channel.Writer.TryWrite(new BrowserWorkItem(runId, caseId, attemptId));
    }

    internal void EnqueueReplay(Func<CancellationToken, Task> execute)
    {
        IncrementPending();
        _channel.Writer.TryWrite(new ReplayWorkItem(execute));
    }

    public Task<SyncPagesResponse> EnqueueSyncAsync(SyncPagesRequest request, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<SyncPagesResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.CanBeCanceled)
        {
            ct.Register(() => tcs.TrySetCanceled(ct));
        }

        IncrementPending();
        _channel.Writer.TryWrite(new SyncWorkItem(request, tcs));
        return tcs.Task;
    }

    public void CancelRun(string runId)
    {
        if (_runTokens.TryRemove(runId, out var cts))
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }
    }

    public Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task waitTask;
        lock (_idleLock)
        {
            waitTask = _idleTcs.Task;
        }
        return waitTask.WaitAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var recovered = await PipelineService.RecoverInterruptedRunsAsync(_store, stoppingToken);
            if (recovered > 0)
            {
                _logger.LogWarning("Recovered {Count} interrupted CaseSnap run(s) on startup.", recovered);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to recover interrupted runs on startup.");
        }

        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    switch (item)
                    {
                        case ReplayWorkItem replay:
                            await replay.Execute(stoppingToken);
                            break;
                        case BrowserWorkItem browserItem:
                            await ProcessBrowserItemAsync(browserItem, stoppingToken);
                            break;
                        case SyncWorkItem syncItem:
                            await ProcessSyncItemAsync(syncItem);
                            break;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled error processing BrowserQueue work item.");
                }
                finally
                {
                    DecrementPending();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task ProcessSyncItemAsync(SyncWorkItem item)
    {
        try
        {
            var result = await _contextService.SyncAsync(item.Request);
            item.Completion.TrySetResult(result);
        }
        catch (Exception ex)
        {
            item.Completion.TrySetException(ex);
        }
    }

    private async Task ProcessBrowserItemAsync(BrowserWorkItem item, CancellationToken stoppingToken)
    {
        var snapshot = await _store.WriteAsync<(TestRun Run, RunCase Test, TestAttempt Attempt, List<PageDefinition> Pages)?>(state =>
        {
            if (!state.Runs.TryGetValue(item.RunId, out var run))
            {
                return null;
            }

            if (run.Status is RunStatuses.Cancelled or RunStatuses.Interrupted)
            {
                return null;
            }

            var testCase = run.Cases.FirstOrDefault(c => c.CaseId.Equals(item.CaseId, StringComparison.OrdinalIgnoreCase));
            var attempt = testCase?.Attempts.FirstOrDefault(a => a.AttemptId.Equals(item.AttemptId, StringComparison.OrdinalIgnoreCase));
            if (testCase is null || attempt is null || attempt.IsClosed || attempt.Status != AttemptStatuses.Queued)
            {
                return null;
            }

            attempt.Status = AttemptStatuses.Running;
            attempt.StartedAt = DateTimeOffset.UtcNow;
            testCase.Status = AttemptStatuses.Running;
            testCase.UpdatedAt = DateTimeOffset.UtcNow;
            PipelineService.Touch(run, "browser.running", $"Running browser case {item.CaseId}", item.CaseId, item.AttemptId);

            var pages = state.Pages.Values
                .Where(p => p.ProjectId.Equals(run.ProjectId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            return (
                DeepClone(run),
                DeepClone(testCase),
                DeepClone(attempt),
                DeepClone(pages));
        }, stoppingToken);

        if (snapshot is null)
        {
            return;
        }

        var (runCopy, caseCopy, attemptCopy, pagesCopy) = snapshot.Value;
        var runCts = GetOrCreateRunToken(item.RunId);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, runCts.Token);

        try
        {
            await _browserRunner.RunAsync(runCopy, caseCopy, attemptCopy, pagesCopy, linkedCts.Token);
        }
        catch (OperationCanceledException) when (runCts.IsCancellationRequested)
        {
            // Cancelled by user; Cancel() already marked the live attempt Cancelled.
            return;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            attemptCopy.Status = AttemptStatuses.Blocked;
            attemptCopy.Summary = "Interrupted by server shutdown.";
            attemptCopy.CompletedAt = DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "BrowserRunner threw unhandled exception for {RunId}/{CaseId}/{AttemptId}", item.RunId, item.CaseId, item.AttemptId);
            attemptCopy.Status = AttemptStatuses.Blocked;
            attemptCopy.Summary = $"Browser execution error: {ex.Message}";
            attemptCopy.Diagnostics.Add(ex.Message);
            attemptCopy.CompletedAt = DateTimeOffset.UtcNow;
        }

        if (!AttemptStatuses.IsTerminal(attemptCopy.Status))
        {
            attemptCopy.Status = AttemptStatuses.Blocked;
            attemptCopy.Summary ??= "Browser runner finished without a terminal status.";
            attemptCopy.Diagnostics.Add("Browser runner exited without setting a terminal status.");
        }

        await _store.WriteAsync(state =>
        {
            if (!state.Runs.TryGetValue(item.RunId, out var liveRun))
            {
                return false;
            }

            if (liveRun.Status is RunStatuses.Cancelled or RunStatuses.Interrupted)
            {
                return false;
            }

            var liveCase = liveRun.Cases.FirstOrDefault(c => c.CaseId.Equals(item.CaseId, StringComparison.OrdinalIgnoreCase));
            var liveAttempt = liveCase?.Attempts.FirstOrDefault(a => a.AttemptId.Equals(item.AttemptId, StringComparison.OrdinalIgnoreCase));
            if (liveCase is null || liveAttempt is null || liveAttempt.IsClosed || liveAttempt.Status != AttemptStatuses.Running)
            {
                return false;
            }

            liveAttempt.Status = attemptCopy.Status;
            liveAttempt.Source = "casesnap-mcp";
            liveAttempt.Summary = attemptCopy.Summary;
            liveAttempt.Expected = attemptCopy.Expected ?? liveCase.Expected;
            liveAttempt.Actual = attemptCopy.Actual;
            liveAttempt.FailedStep = attemptCopy.FailedStep;
            liveAttempt.Reproduction = attemptCopy.Reproduction;
            liveAttempt.Diagnostics = attemptCopy.Diagnostics;
            liveAttempt.DurationMs = Math.Max(0, attemptCopy.DurationMs);
            liveAttempt.CompletedAt = attemptCopy.CompletedAt ?? DateTimeOffset.UtcNow;
            liveAttempt.IsClosed = true;
            liveAttempt.Artifacts = attemptCopy.Artifacts;

            liveCase.Status = liveAttempt.Status;
            liveCase.LoginAccountName = caseCopy.LoginAccountName;
            liveCase.LoginAccountId = caseCopy.LoginAccountId;
            liveCase.LoginUrl = caseCopy.LoginUrl;
            liveCase.UpdatedAt = DateTimeOffset.UtcNow;

            PipelineService.Recalc(liveRun);
            PipelineService.Touch(
                liveRun,
                "browser.completed",
                $"Browser case {liveCase.CaseId} finished: {liveAttempt.Status}",
                liveCase.CaseId,
                liveAttempt.AttemptId);

            return true;
        }, CancellationToken.None);
    }

    private CancellationTokenSource GetOrCreateRunToken(string runId) =>
        _runTokens.GetOrAdd(runId, _ => new CancellationTokenSource());

    private void ResetRunCancellationIfNeeded(string runId)
    {
        if (_runTokens.TryGetValue(runId, out var existing) && existing.IsCancellationRequested)
        {
            _runTokens.TryRemove(runId, out _);
            existing.Dispose();
        }
    }

    private void IncrementPending()
    {
        lock (_idleLock)
        {
            if (_pendingCount == 0)
            {
                _idleTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _pendingCount++;
        }
    }

    private void DecrementPending()
    {
        lock (_idleLock)
        {
            _pendingCount = Math.Max(0, _pendingCount - 1);
            if (_pendingCount == 0)
            {
                _idleTcs.TrySetResult();
            }
        }
    }

    private static TaskCompletionSource CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    private static T DeepClone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, CloneJsonOptions), CloneJsonOptions)!;
}
