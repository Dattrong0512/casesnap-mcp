using System.Collections;
using System.Text.Json;
using System.Threading.Channels;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public sealed class ContextService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly JsonDataStore _store;
    private readonly IContextEmbedder _embedder;
    private readonly ContextIndexStore _index;
    private readonly ContextDomScanner _scanner;
    private readonly Channel<SyncWorkItem> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;
    private bool _disposed;

    public ContextService(JsonDataStore store)
        : this(store, new E5ModelEmbedder(store.DataRoot))
    {
    }

    internal ContextService(JsonDataStore store, IContextEmbedder embedder)
    {
        _store = store;
        _embedder = embedder;
        _index = new ContextIndexStore(store);
        _scanner = new ContextDomScanner(store.DataRoot);
        _queue = Channel.CreateUnbounded<SyncWorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _workerTask = Task.Run(() => RunSerialWorkerAsync(_cts.Token));
    }

    public Task<RegisterPagesResponse> RegisterAsync(RegisterPagesRequest request) =>
        RegisterAsync(request, request.RequestId);

    internal async Task<RegisterPagesResponse> RegisterAsync(RegisterPagesRequest request, string? requestId)
    {
        var projectId = PathSafety.ValidateSafeId(request.ProjectId, "projectId");
        if (!Uri.TryCreate(request.Environment, UriKind.Absolute, out var envUri) ||
            (envUri.Scheme != Uri.UriSchemeHttp && envUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new DomainValidationException("environment must be an absolute http/https URL.");
        }

        var normalizedEnv = request.Environment.Trim().TrimEnd('/');
        var envOrigin = envUri.GetLeftPart(UriPartial.Authority);
        var payloadHash = PathSafety.ComputeSha256Hex(JsonSerializer.Serialize(request, JsonOptions));
        var pagesToIndex = new List<PageDefinition>();

        var response = await _store.WriteAsync(state =>
        {
            if (!string.IsNullOrWhiteSpace(requestId) &&
                state.IdempotencyRecords.TryGetValue(requestId, out var existingRec))
            {
                if (existingRec.PayloadHash != payloadHash)
                {
                    throw new DomainValidationException("requestId was already used with a different payload.", 409);
                }

                return JsonSerializer.Deserialize<RegisterPagesResponse>(existingRec.ResponseJson, JsonOptions)!;
            }

            if (!state.Projects.TryGetValue(projectId, out var profile))
            {
                profile = new ProjectProfile
                {
                    ProjectId = projectId,
                    Environment = normalizedEnv,
                    AllowedOrigins = [envOrigin]
                };
                state.Projects[projectId] = profile;
            }
            else
            {
                profile.Environment = normalizedEnv;
                if (!profile.AllowedOrigins.Contains(envOrigin, StringComparer.OrdinalIgnoreCase))
                {
                    profile.AllowedOrigins.Add(envOrigin);
                }
                profile.UpdatedAt = DateTimeOffset.UtcNow;
            }

            var allowedOrigins = new HashSet<string>(profile.AllowedOrigins, StringComparer.OrdinalIgnoreCase);
            var saved = new List<PageDefinition>();
            var errors = new List<string>();
            var changed = false;

            foreach (var input in request.Pages ?? [])
            {
                var pageId = PathSafety.ValidateSafeId(input.PageId, "pageId");
                var role = string.IsNullOrWhiteSpace(input.Role)
                    ? "default"
                    : PathSafety.ValidateSafeId(input.Role, "role");
                var profileName = string.IsNullOrWhiteSpace(input.ProfileName)
                    ? null
                    : PathSafety.ValidateSafeId(input.ProfileName, "profileName");

                if (!Uri.TryCreate(input.Url, UriKind.Absolute, out var pageUri) ||
                    (pageUri.Scheme != Uri.UriSchemeHttp && pageUri.Scheme != Uri.UriSchemeHttps))
                {
                    errors.Add($"Page '{pageId}': URL '{input.Url}' is not a valid absolute http/https URL.");
                    continue;
                }

                var pageOrigin = pageUri.GetLeftPart(UriPartial.Authority);
                if (!allowedOrigins.Contains(pageOrigin))
                {
                    errors.Add($"Page '{pageId}': origin '{pageOrigin}' is outside allowed origins for project '{projectId}'.");
                    continue;
                }

                var (safeDesc, _) = PathSafety.RedactSensitiveText(input.Description?.Trim() ?? string.Empty);
                var (safeNote, _) = PathSafety.RedactSensitiveText(input.Note?.Trim() ?? string.Empty);
                var readyCondition = string.IsNullOrWhiteSpace(input.ReadyCondition) ? null : input.ReadyCondition.Trim();
                var key = BuildPageKey(projectId, normalizedEnv, pageId, role);

                if (state.Pages.TryGetValue(key, out var prev))
                {
                    var modified =
                        !string.Equals(prev.Url, input.Url.Trim(), StringComparison.Ordinal) ||
                        !string.Equals(prev.Description, safeDesc, StringComparison.Ordinal) ||
                        !string.Equals(prev.Note, safeNote, StringComparison.Ordinal) ||
                        !string.Equals(prev.ProfileName, profileName, StringComparison.Ordinal) ||
                        !string.Equals(prev.ReadyCondition, readyCondition, StringComparison.Ordinal);

                    if (modified)
                    {
                        prev.Url = input.Url.Trim();
                        prev.Description = safeDesc;
                        prev.Note = safeNote;
                        prev.ProfileName = profileName;
                        prev.ReadyCondition = readyCondition;
                        prev.UpdatedAt = DateTimeOffset.UtcNow;
                        changed = true;
                    }

                    saved.Add(prev);
                    pagesToIndex.Add(prev);
                }
                else
                {
                    var def = new PageDefinition
                    {
                        Key = key,
                        ProjectId = projectId,
                        Environment = normalizedEnv,
                        PageId = pageId,
                        Url = input.Url.Trim(),
                        Description = safeDesc,
                        Note = safeNote,
                        Role = role,
                        ProfileName = profileName,
                        ReadyCondition = readyCondition,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    state.Pages[key] = def;
                    saved.Add(def);
                    pagesToIndex.Add(def);
                    changed = true;
                }
            }

            if (changed)
            {
                state.ContextVersion++;
            }

            var res = new RegisterPagesResponse(projectId, normalizedEnv, saved.Count, state.ContextVersion, saved, errors);
            if (!string.IsNullOrWhiteSpace(requestId))
            {
                state.IdempotencyRecords[requestId] = new IdempotencyRecord
                {
                    RequestId = requestId,
                    Operation = "register_pages",
                    PayloadHash = payloadHash,
                    ResponseJson = JsonSerializer.Serialize(res, JsonOptions)
                };
            }

            return res;
        });

        foreach (var page in pagesToIndex)
        {
            await IndexPageAsync(page);
        }

        return response;
    }

    public Task<SyncPagesResponse> SyncAsync(SyncPagesRequest request) =>
        SyncAsync(request, TryGetStringProp(request, "RequestId"), TryGetStringProp(request, "Environment"));

    internal async Task<SyncPagesResponse> SyncAsync(SyncPagesRequest request, string? requestId, string? environment)
    {
        var projectId = PathSafety.ValidateSafeId(request.ProjectId, "projectId");
        var normEnv = string.IsNullOrWhiteSpace(environment) ? null : environment.Trim().TrimEnd('/');
        var pageFilter = request.PageIds?.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var payloadHash = PathSafety.ComputeSha256Hex(JsonSerializer.Serialize(new { request, environment = normEnv }, JsonOptions));

        SyncWorkItem? workItem = null;
        var response = await _store.WriteAsync(state =>
        {
            if (!string.IsNullOrWhiteSpace(requestId) &&
                state.IdempotencyRecords.TryGetValue(requestId, out var existingRec))
            {
                if (existingRec.PayloadHash != payloadHash)
                {
                    throw new DomainValidationException("requestId was already used with a different payload.", 409);
                }

                return JsonSerializer.Deserialize<SyncPagesResponse>(existingRec.ResponseJson, JsonOptions)!;
            }

            var targetPages = state.Pages.Values
                .Where(p => p.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase))
                .Where(p => normEnv is null || p.Environment.Equals(normEnv, StringComparison.OrdinalIgnoreCase))
                .Where(p => pageFilter is null || pageFilter.Count == 0 || pageFilter.Contains(p.PageId))
                .ToList();

            var jobId = $"J{state.NextJobNumber++:000}";
            var job = new SyncJob
            {
                JobId = jobId,
                ProjectId = projectId,
                Status = targetPages.Count == 0 ? "Completed" : "Queued",
                PageIds = targetPages.Select(p => p.PageId).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                ContextVersion = state.ContextVersion,
                CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = targetPages.Count == 0 ? DateTimeOffset.UtcNow : null
            };
            state.SyncJobs[jobId] = job;

            if (targetPages.Count > 0)
            {
                workItem = new SyncWorkItem(jobId, projectId, targetPages.Select(p => p.Key).ToList());
            }

            var res = new SyncPagesResponse(
                jobId,
                projectId,
                job.Status,
                0,
                0,
                0,
                0,
                state.ContextVersion,
                []);

            if (!string.IsNullOrWhiteSpace(requestId))
            {
                state.IdempotencyRecords[requestId] = new IdempotencyRecord
                {
                    RequestId = requestId,
                    Operation = "sync_pages",
                    PayloadHash = payloadHash,
                    ResponseJson = JsonSerializer.Serialize(res, JsonOptions)
                };
            }

            return res;
        });

        if (workItem is not null)
        {
            await _queue.Writer.WriteAsync(workItem);
        }

        return response;
    }

    public async Task<SyncJob> GetJobAsync(string jobId)
    {
        var safeJobId = PathSafety.ValidateSafeId(jobId, "jobId");
        var job = await _store.ReadAsync(s => s.SyncJobs.GetValueOrDefault(safeJobId));
        return job ?? throw new DomainValidationException($"Sync job '{safeJobId}' not found.", 404);
    }

    public Task<SearchContextResponse> SearchAsync(SearchContextRequest request) =>
        SearchAsync(request, TryGetStringProp(request, "Environment"));

    internal async Task<SearchContextResponse> SearchAsync(SearchContextRequest request, string? environment)
    {
        var projectId = PathSafety.ValidateSafeId(request.ProjectId, "projectId");
        var query = request.Query?.Trim() ?? string.Empty;
        var normEnv = string.IsNullOrWhiteSpace(environment) ? null : environment.Trim().TrimEnd('/');
        var normRole = string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim();
        var topK = request.TopK <= 0 ? 5 : Math.Min(request.TopK, 50);

        // Snapshot scoped state and sync any unindexed pages, components, and historical test cases into SQLite.
        var snapshot = await _store.ReadAsync(s => new
        {
            s.ContextVersion,
            Pages = s.Pages.Values
                .Where(p => p.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase))
                .Where(p => normEnv is null || p.Environment.Equals(normEnv, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Components = s.Components.Values
                .Where(c => c.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase))
                .Where(c => normEnv is null || c.Environment.Equals(normEnv, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Runs = s.Runs.Values
                .Where(r => r.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase))
                .Where(r => normEnv is null || r.Environment.Trim().TrimEnd('/').Equals(normEnv, StringComparison.OrdinalIgnoreCase))
                .ToList()
        });

        var pageLookup = snapshot.Pages.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
        var compLookup = snapshot.Components.ToDictionary(c => c.ComponentId, StringComparer.OrdinalIgnoreCase);

        foreach (var page in snapshot.Pages)
        {
            await IndexPageAsync(page);
        }

        foreach (var comp in snapshot.Components)
        {
            await IndexComponentAsync(comp, null);
        }

        var caseLookup = new Dictionary<string, (TestRun Run, RunCase Case)>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in snapshot.Runs)
        {
            var runEnv = run.Environment.Trim().TrimEnd('/');
            foreach (var runCase in run.Cases)
            {
                var refId = $"{run.RunId}|{runCase.CaseId}";
                caseLookup[refId] = (run, runCase);
                await IndexHistoricalCaseAsync(run, runEnv, runCase);
            }
        }

        var componentLimit = Math.Min(topK, 5);
        var testCaseLimit = Math.Min(topK, 3);
        var (hitsByKind, searchMode) = await _index.SearchAsync(
            projectId,
            normEnv,
            normRole,
            query,
            topK,
            componentLimit,
            testCaseLimit,
            _embedder);

        var pageMatches = new List<ContextPageMatch>();
        foreach (var hit in hitsByKind["url"])
        {
            if (!pageLookup.TryGetValue(hit.ItemKey, out var page)) continue;
            var syncNote = page.LastSyncedAt is null
                ? "Not yet synced"
                : $"Last synced {page.LastSyncedAt.Value:O}";
            var reason = FormatReason(searchMode, hit, $"{page.Url} · {syncNote}");
            pageMatches.Add(new ContextPageMatch(
                page.PageId,
                page.Url,
                page.Role,
                page.Description,
                hit.Score,
                reason,
                page.LastSyncedAt));
        }

        var componentMatches = new List<ContextComponentMatch>();
        foreach (var hit in hitsByKind["component"])
        {
            if (!compLookup.TryGetValue(hit.RefId, out var comp)) continue;
            var staleNote = comp.IsStale ? " · Stale snapshot" : "";
            var reason = FormatReason(searchMode, hit, $"Page {comp.PageId} ({comp.Role}){staleNote}");
            componentMatches.Add(new ContextComponentMatch(
                comp.ComponentId,
                comp.PageId,
                comp.Role,
                comp.Name,
                comp.UiRole,
                comp.Locator,
                hit.Score,
                reason,
                comp.Version));
        }

        var caseMatches = new List<ContextHistoricalCaseMatch>();
        foreach (var hit in hitsByKind["test_case"])
        {
            if (!caseLookup.TryGetValue(hit.RefId, out var pair)) continue;
            var (run, rc) = pair;
            var reason = FormatReason(searchMode, hit, $"From run {run.RunId} ({rc.Type}, {rc.Source}) · verify preconditions/expected before reuse");
            caseMatches.Add(new ContextHistoricalCaseMatch(
                run.RunId,
                rc.CaseId,
                rc.Type,
                rc.Title,
                rc.Expected,
                rc.Status,
                hit.Score,
                reason));
        }

        return new SearchContextResponse(
            projectId,
            query,
            searchMode,
            snapshot.ContextVersion,
            pageMatches,
            componentMatches,
            caseMatches);
    }

    public Task<string> SaveProtectedProfileAsync(
        string projectId,
        string role,
        string? profileName,
        string storageStateJson,
        CancellationToken ct = default) =>
        _scanner.SaveProtectedProfileAsync(projectId, role, profileName, storageStateJson, ct);

    private async Task RunSerialWorkerAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(ct))
            {
                await ExecuteSyncJobAsync(item, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ExecuteSyncJobAsync(SyncWorkItem item, CancellationToken ct)
    {
        var (pages, allowedOrigins) = await _store.WriteAsync(state =>
        {
            if (state.SyncJobs.TryGetValue(item.JobId, out var job))
            {
                job.Status = "Running";
            }

            var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (state.Projects.TryGetValue(item.ProjectId, out var proj))
            {
                foreach (var o in proj.AllowedOrigins) origins.Add(o);
            }

            var list = new List<PageDefinition>();
            foreach (var key in item.PageKeys)
            {
                if (state.Pages.TryGetValue(key, out var p))
                {
                    if (Uri.TryCreate(p.Environment, UriKind.Absolute, out var eu))
                    {
                        origins.Add(eu.GetLeftPart(UriPartial.Authority));
                    }
                    list.Add(p);
                }
            }

            return (list, origins);
        }, ct);

        int added = 0, updated = 0, deleted = 0, reused = 0, succeededPages = 0;
        var errors = new List<string>();
        var toIndex = new List<(DomComponent Component, string NormalizedText)>();
        var toDeleteFromIndex = new List<string>();

        foreach (var pageDef in pages)
        {
            var scan = await _scanner.ScanPageAsync(pageDef, allowedOrigins, ct);
            if (!scan.Succeeded)
            {
                errors.Add(scan.Error ?? $"Scan failed for page '{pageDef.PageId}'.");
                // Stale safety: preserve existing snapshot and mark components stale; never delete on error/redirect.
                await _store.WriteAsync(state =>
                {
                    foreach (var comp in state.Components.Values.Where(c => BelongsToPage(c, pageDef)))
                    {
                        comp.IsStale = true;
                    }
                    return true;
                }, ct);
                continue;
            }

            succeededPages++;
            await _store.WriteAsync(state =>
            {
                var existingForPage = state.Components
                    .Where(kv => BelongsToPage(kv.Value, pageDef))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

                var matchedExistingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unmatchedScanned = new List<ScannedDomComponent>();

                // Pass 1: exact stable component key match
                foreach (var scanned in scan.Components)
                {
                    var compId = BuildComponentKey(pageDef, scanned.StableId);
                    if (existingForPage.TryGetValue(compId, out var prev))
                    {
                        matchedExistingKeys.Add(compId);
                        ApplyDiff(prev, scanned, ref updated, ref reused, toIndex);
                    }
                    else
                    {
                        unmatchedScanned.Add(scanned);
                    }
                }

                // Pass 2: match locator-only changes by exact ContentHash against remaining disappeared components
                var remainingPrev = existingForPage
                    .Where(kv => !matchedExistingKeys.Contains(kv.Key))
                    .ToList();

                var trulyNew = new List<ScannedDomComponent>();
                foreach (var scanned in unmatchedScanned)
                {
                    var hashMatchIdx = remainingPrev.FindIndex(kv => kv.Value.ContentHash == scanned.ContentHash);
                    if (hashMatchIdx >= 0)
                    {
                        var (prevKey, prevComp) = remainingPrev[hashMatchIdx];
                        remainingPrev.RemoveAt(hashMatchIdx);
                        matchedExistingKeys.Add(prevKey);
                        ApplyDiff(prevComp, scanned, ref updated, ref reused, toIndex);
                    }
                    else
                    {
                        trulyNew.Add(scanned);
                    }
                }

                // Pass 3: add genuinely new components
                foreach (var scanned in trulyNew)
                {
                    var compId = BuildComponentKey(pageDef, scanned.StableId);
                    var comp = new DomComponent
                    {
                        ComponentId = compId,
                        ProjectId = pageDef.ProjectId,
                        Environment = pageDef.Environment,
                        PageId = pageDef.PageId,
                        Role = pageDef.Role,
                        Name = scanned.Name,
                        UiRole = scanned.UiRole,
                        Locator = scanned.Locator,
                        ContentHash = scanned.ContentHash,
                        Version = 1,
                        IsStale = false,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    state.Components[compId] = comp;
                    added++;
                    toIndex.Add((comp, scanned.NormalizedText));
                }

                // Pass 4: delete disappeared components ONLY after confirmed clean scan
                foreach (var (oldKey, _) in remainingPrev)
                {
                    state.Components.Remove(oldKey);
                    toDeleteFromIndex.Add(oldKey);
                    deleted++;
                }

                if (state.Pages.TryGetValue(pageDef.Key, out var livePage))
                {
                    livePage.LastSyncedAt = DateTimeOffset.UtcNow;
                }

                return true;
            }, ct);
        }

        // Update SQLite FTS5 + vector index outside the JSON store lock
        foreach (var (comp, normText) in toIndex)
        {
            await IndexComponentAsync(comp, normText, ct);
        }
        foreach (var delKey in toDeleteFromIndex)
        {
            await _index.DeleteItemAsync(delKey, ct);
        }

        await _store.WriteAsync(state =>
        {
            if (added > 0 || updated > 0 || deleted > 0)
            {
                state.ContextVersion++;
            }

            if (state.SyncJobs.TryGetValue(item.JobId, out var job))
            {
                job.Added = added;
                job.Updated = updated;
                job.Deleted = deleted;
                job.Reused = reused;
                job.Errors = errors;
                job.ContextVersion = state.ContextVersion;
                job.CompletedAt = DateTimeOffset.UtcNow;
                job.Status = errors.Count > 0 && succeededPages == 0 ? "Failed" : "Completed";
            }

            return true;
        }, ct);
    }

    private static void ApplyDiff(
        DomComponent prev,
        ScannedDomComponent scanned,
        ref int updated,
        ref int reused,
        List<(DomComponent Component, string NormalizedText)> toIndex)
    {
        if (string.Equals(prev.ContentHash, scanned.ContentHash, StringComparison.Ordinal))
        {
            // Semantic content unchanged (including locator-only or timestamp-only edits) -> reuse vector, refresh metadata.
            prev.Locator = scanned.Locator;
            prev.Name = scanned.Name;
            prev.UiRole = scanned.UiRole;
            prev.IsStale = false;
            prev.UpdatedAt = DateTimeOffset.UtcNow;
            reused++;
        }
        else
        {
            prev.Name = scanned.Name;
            prev.UiRole = scanned.UiRole;
            prev.Locator = scanned.Locator;
            prev.ContentHash = scanned.ContentHash;
            prev.Version++;
            prev.IsStale = false;
            prev.UpdatedAt = DateTimeOffset.UtcNow;
            updated++;
        }

        toIndex.Add((prev, scanned.NormalizedText));
    }

    private Task IndexPageAsync(PageDefinition page, CancellationToken ct = default)
    {
        var path = Uri.TryCreate(page.Url, UriKind.Absolute, out var u) ? u.AbsolutePath : page.Url;
        var text = string.Join(" | ", new[]
        {
            page.PageId,
            path,
            page.Description,
            page.Note,
            $"role:{page.Role}"
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var contentHash = PathSafety.ComputeSha256Hex(text);
        var meta = JsonSerializer.Serialize(new { page.PageId, page.Url, page.Role, page.Description }, JsonOptions);

        return _index.UpsertItemAsync(
            page.Key,
            "url",
            page.ProjectId,
            page.Environment,
            page.PageId,
            page.Role,
            page.PageId,
            contentHash,
            text,
            meta,
            _embedder,
            ct);
    }

    private Task IndexComponentAsync(DomComponent comp, string? normalizedText, CancellationToken ct = default)
    {
        var text = normalizedText ?? $"label:{comp.Name} | role:{comp.UiRole} | page:{comp.PageId}";
        var contentHash = string.IsNullOrWhiteSpace(comp.ContentHash)
            ? PathSafety.ComputeSha256Hex(text)
            : comp.ContentHash;
        var meta = JsonSerializer.Serialize(new { comp.ComponentId, comp.PageId, comp.Role, comp.Name, comp.UiRole, comp.Locator, comp.Version }, JsonOptions);

        return _index.UpsertItemAsync(
            comp.ComponentId,
            "component",
            comp.ProjectId,
            comp.Environment,
            comp.PageId,
            comp.Role,
            comp.ComponentId,
            contentHash,
            text,
            meta,
            _embedder,
            ct);
    }

    private Task IndexHistoricalCaseAsync(TestRun run, string runEnv, RunCase runCase, CancellationToken ct = default)
    {
        var stepsText = FormatStepList(runCase.Steps);
        var assertionsText = FormatStepList(runCase.Assertions);
        var text = string.Join(" | ", new[]
        {
            runCase.Title,
            runCase.Preconditions ?? "",
            runCase.Input ?? "",
            stepsText,
            assertionsText,
            runCase.Expected,
            $"type:{runCase.Type}",
            $"role:{runCase.Role}"
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        var contentHash = PathSafety.ComputeSha256Hex(text);
        var refId = $"{run.RunId}|{runCase.CaseId}";
        var itemKey = $"case|{run.ProjectId}|{runEnv}|{run.RunId}|{runCase.CaseId}";
        var meta = JsonSerializer.Serialize(new { run.RunId, runCase.CaseId, runCase.Type, runCase.Title, runCase.Expected, runCase.Status }, JsonOptions);

        return _index.UpsertItemAsync(
            itemKey,
            "test_case",
            run.ProjectId,
            runEnv,
            runCase.PageId ?? string.Empty,
            string.IsNullOrWhiteSpace(runCase.Role) ? "default" : runCase.Role,
            refId,
            contentHash,
            text,
            meta,
            _embedder,
            ct);
    }

    // Handles both legacy List<string> and v1 List<BrowserStep> transparently across parallel edits.
    private static string FormatStepList(object? stepList)
    {
        if (stepList is not IEnumerable enumerable) return string.Empty;
        var parts = new List<string>();
        foreach (var item in enumerable)
        {
            if (item is null) continue;
            if (item is string s)
            {
                if (!string.IsNullOrWhiteSpace(s)) parts.Add(s.Trim());
                continue;
            }

            var t = item.GetType();
            var action = t.GetProperty("Action")?.GetValue(item)?.ToString();
            var locator = t.GetProperty("Locator")?.GetValue(item)?.ToString();
            var value = t.GetProperty("Value")?.GetValue(item)?.ToString();
            var pageId = t.GetProperty("PageId")?.GetValue(item)?.ToString();
            var summary = string.Join(" ", new[] { action, pageId, locator, value }.Where(x => !string.IsNullOrWhiteSpace(x)));
            parts.Add(string.IsNullOrWhiteSpace(summary) ? item.ToString() ?? string.Empty : summary);
        }
        return string.Join("; ", parts);
    }

    private static string FormatReason(string searchMode, ContextIndexHit hit, string detail)
    {
        var modeLabel = searchMode == "keyword"
            ? "Keyword-only match (embedding model unavailable)"
            : (hit.MatchedFts, hit.MatchedCosine) switch
            {
                (true, true) => "Hybrid match (FTS5 + E5 cosine)",
                (false, true) => "Semantic match (E5 cosine)",
                _ => "Keyword match (FTS5)"
            };
        return $"{modeLabel} · {detail}";
    }

    private static bool BelongsToPage(DomComponent c, PageDefinition p) =>
        c.ProjectId.Equals(p.ProjectId, StringComparison.OrdinalIgnoreCase) &&
        c.Environment.Equals(p.Environment, StringComparison.OrdinalIgnoreCase) &&
        c.PageId.Equals(p.PageId, StringComparison.OrdinalIgnoreCase) &&
        c.Role.Equals(p.Role, StringComparison.OrdinalIgnoreCase);

    private static string BuildPageKey(string projectId, string environment, string pageId, string role) =>
        $"{projectId}|{environment}|{pageId}|{role}";

    private static string BuildComponentKey(PageDefinition page, string stableId) =>
        $"{page.ProjectId}|{page.Environment}|{page.PageId}|{page.Role}|default|{stableId}";

    private static string? TryGetStringProp(object obj, string propName) =>
        obj.GetType().GetProperty(propName)?.GetValue(obj) as string;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.Writer.TryComplete();
        _cts.Cancel();
        try { _workerTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _scanner.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        _index.Dispose();
        _embedder.Dispose();
        _cts.Dispose();
    }

    private sealed record SyncWorkItem(string JobId, string ProjectId, List<string> PageKeys);
}
