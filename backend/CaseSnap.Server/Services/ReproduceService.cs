using System.Diagnostics;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public static class ReproduceEndpoints
{
    public sealed record Command(string Action);

    public static void MapReproduce(this WebApplication app)
    {
        const string path = "/api/runs/{id}/cases/{caseId}/reproduce";
        app.MapGet(path, (string id, string caseId, ReproduceService service) =>
            PipelineService.Safe(() => service.HandleAsync(id, caseId, null)));
        app.MapPost(path, (string id, string caseId, Command body, ReproduceService service) =>
            PipelineService.Safe(() => service.HandleAsync(id, caseId, body.Action ?? "")));
    }
}

// The browser queue serializes diagnostics with ordinary browser tests and DOM sync.
public sealed class ReproduceService(JsonDataStore store, BrowserRunner runner, BrowserQueue queue)
{
    private readonly object _gate = new();
    private Replay? _active;

    internal async Task<IResult> HandleAsync(string id, string caseId, string? action)
    {
        var (run, test, pages) = await store.ReadAsync(state =>
        {
            var run = state.Runs.GetValueOrDefault(id) ?? throw new DomainValidationException("Run not found.", 404);
            var test = run.Cases.FirstOrDefault(c => c.CaseId.Equals(caseId, StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainValidationException("Case not found.", 404);
            if (test.Type != "browser") throw new DomainValidationException("Only browser cases can be replayed.");
            var pages = state.Pages.Values.Where(p =>
                p.ProjectId.Equals(run.ProjectId, StringComparison.OrdinalIgnoreCase)).ToList();
            return (run, test, pages);
        });

        lock (_gate)
        {
            var live = _active is { } current && current.RunId == run.RunId && current.CaseId == test.CaseId
                ? current : null;
            if (action == "start")
            {
                if (_active != null)
                    throw new DomainValidationException("A diagnostic replay is already in progress.", 409);
                if (!run.PlanLocked || !AttemptStatuses.IsTerminal(test.Status) || test.Attempts.Count == 0)
                    throw new DomainValidationException("Run the saved browser case before reproducing it.", 409);
                BrowserRunner.Validate(test, pages);
                var replay = new Replay(run.RunId, test.CaseId);
                _active = live = replay;
                queue.EnqueueReplay(token => ExecuteAsync(replay, run, test, pages, token));
            }
            else if (action != null)
            {
                if (action is not ("pause" or "resume" or "stop"))
                    throw new DomainValidationException("Unknown replay action.");
                if (live == null || live.Stop.IsCancellationRequested)
                    throw new DomainValidationException("No active replay for this case.", 409);
                if (action == "stop") live.Stop.Cancel();
                else live.Paused = action == "pause";
            }

            var latest = test.DiagnosticReplays.LastOrDefault();
            return Results.Ok(new
            {
                run.RunId,
                test.CaseId,
                status = live?.Status ?? latest?.Status ?? "Idle",
                step = live?.Step ?? 0,
                totalSteps = 1 + test.Steps.Count + test.Assertions.Count,
                stepLabel = live?.Label,
                elapsedMs = live?.Clock.ElapsedMilliseconds ?? latest?.DurationMs ?? 0,
                history = test.DiagnosticReplays.AsEnumerable().Reverse().Select(a => new
                {
                    id = a.AttemptId,
                    a.Status,
                    a.Summary,
                    a.DurationMs,
                    a.CompletedAt,
                    artifacts = a.Artifacts.Where(art => !art.IsDeleted).Select(art => new
                    {
                        art.ArtifactId, art.Kind, art.ContentType, art.FileName, art.IsSensitive,
                        url = $"/api/runs/{run.RunId}/evidence/artifacts/{art.ArtifactId}/content"
                    })
                })
            });
        }
    }

    private async Task ExecuteAsync(Replay replay, TestRun run, RunCase test, List<PageDefinition> pages, CancellationToken stopping)
    {
        using var lease = EvidenceActiveWriteGuard.AcquireWriteLease(store.DataRoot, run.RunId);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, replay.Stop.Token);
        var diagnostic = new TestAttempt
        {
            AttemptId = $"replay-{Guid.NewGuid():N}",
            AttemptNumber = test.DiagnosticReplays.Count + 1
        };
        try
        {
            await runner.RunAsync(run, test, diagnostic, pages, linked.Token, replay.NextStepAsync);
            await store.WriteAsync(state =>
            {
                var saved = state.Runs[run.RunId].Cases.Single(c => c.CaseId == test.CaseId);
                saved.DiagnosticReplays.Add(diagnostic);
                return true;
            });
        }
        finally
        {
            lock (_gate)
            {
                _active = null;
                replay.Stop.Dispose();
            }
        }
    }

    private sealed class Replay(string runId, string caseId)
    {
        public string RunId => runId;
        public string CaseId => caseId;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly CancellationTokenSource Stop = new();
        public volatile bool Paused;
        public volatile int Step;
        public volatile string? Label;
        public string Status => Stop.IsCancellationRequested ? "Stopping" :
            Paused ? "Paused" : Step == 0 ? "Queued" : "Running";

        public async Task NextStepAsync(string label, CancellationToken token)
        {
            Label = label;
            Step++;
            // Leave enough time to see each action and pause before it executes.
            for (var ticks = 0; ticks < 10 || Paused;)
            {
                await Task.Delay(60, token);
                if (!Paused) ticks++;
            }
        }
    }
}
