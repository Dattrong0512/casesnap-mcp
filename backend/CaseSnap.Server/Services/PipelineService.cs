using System.Text.Json;
using System.Text.Json.Serialization;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public static class PipelineService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly HashSet<string> InteractionActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "fill", "click", "select", "press"
    };

    private static readonly HashSet<string> AssertionActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "text", "visible", "hidden", "count", "enabled", "disabled", "checked"
    };

    private static readonly HashSet<string> LocatorRequiredActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "fill", "click", "select", "text", "visible", "hidden", "count", "enabled", "disabled", "checked"
    };

    private static readonly string[] AllowedLocatorPrefixes =
    [
        "testid:", "label:", "role:", "text:", "css:"
    ];

    public static async Task<IResult> Safe(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (DomainValidationException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
        catch (FormatException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (JsonException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    public static TestRun Need(CaseSnapStoreState s, string id) =>
        s.Runs.GetValueOrDefault(id) ?? throw new DomainValidationException("Run not found.", 404);

    public static TestAttempt Attempt(RunCase c, int attemptNumber) => new()
    {
        AttemptId = $"att-{c.CaseId.ToLowerInvariant()}-{attemptNumber}",
        AttemptNumber = attemptNumber,
        Source = c.Source,
        Expected = c.Expected
    };

    public static void Touch(TestRun r, string type, string message, string? caseId = null, string? attemptId = null)
    {
        r.Seq++;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        r.Events.Add(new RunEvent
        {
            Seq = r.Seq,
            Type = type,
            Message = message,
            CaseId = caseId,
            AttemptId = attemptId
        });
    }

    public static bool TryGetIdempotent<T>(
        CaseSnapStoreState state,
        string? requestId,
        string operation,
        string payloadHash,
        out T? cached)
    {
        cached = default;
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        var key = requestId.Trim();
        if (!state.IdempotencyRecords.TryGetValue(key, out var existing))
        {
            return false;
        }

        if (!string.Equals(existing.Operation, operation, StringComparison.Ordinal) ||
            !string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
        {
            throw new DomainValidationException("requestId was already used with a different payload.", 409);
        }

        cached = JsonSerializer.Deserialize<T>(existing.ResponseJson, JsonOptions);
        return cached is not null;
    }

    public static void SaveIdempotent<T>(
        CaseSnapStoreState state,
        string? requestId,
        string operation,
        string payloadHash,
        T response)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var key = requestId.Trim();
        state.IdempotencyRecords[key] = new IdempotencyRecord
        {
            RequestId = key,
            Operation = operation,
            PayloadHash = payloadHash,
            ResponseJson = JsonSerializer.Serialize(response, JsonOptions)
        };
    }

    public static string ValidateSafeOrigin(string? url, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new DomainValidationException($"{fieldName} is required.");
        }

        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new DomainValidationException($"{fieldName} must be an absolute http/https URL.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException($"{fieldName} must use http or https scheme.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new DomainValidationException($"{fieldName} contains an invalid host or embedded credentials.");
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    public static async Task<CreateRunResponse> Create(CreateRunRequest q, JsonDataStore s, string baseUrl)
    {
        return await s.WriteAsync(x =>
        {
            var projectId = PathSafety.ValidateSafeId(q.ProjectId, "projectId");
            var ticketId = PathSafety.ValidateSafeId(q.TicketId, "ticketId");
            if (string.IsNullOrWhiteSpace(q.Title))
            {
                throw new DomainValidationException("title and environment are required.");
            }

            var envOrigin = ValidateSafeOrigin(q.Environment, "environment");
            var normalizedEnv = q.Environment.Trim().TrimEnd('/');

            var acList = new List<AcceptanceCriterion>();
            var seenAcIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ac in q.AcceptanceCriteria ?? [])
            {
                if (ac is null || string.IsNullOrWhiteSpace(ac.Id) || string.IsNullOrWhiteSpace(ac.Description))
                {
                    throw new DomainValidationException("Each acceptance criterion requires an id and description.");
                }

                var acId = ac.Id.Trim();
                if (!seenAcIds.Add(acId))
                {
                    throw new DomainValidationException($"Duplicate acceptance criterion id '{acId}'.");
                }

                acList.Add(new AcceptanceCriterion { Id = acId, Description = ac.Description.Trim() });
            }

            var hash = ComputePayloadHash("create_run", q);
            if (TryGetIdempotent<CreateRunResponse>(x, q.RequestId, "create_run", hash, out var cached))
            {
                return cached!;
            }

            EnsureProjectOrigin(x, projectId, normalizedEnv, envOrigin);

            var id = $"R{x.NextRunNumber++:000}";
            var run = new TestRun
            {
                RunId = id,
                ProjectId = projectId,
                TicketId = ticketId,
                Title = q.Title.Trim(),
                Environment = normalizedEnv,
                Revision = string.IsNullOrWhiteSpace(q.Revision) ? null : q.Revision.Trim(),
                AcceptanceCriteria = acList
            };
            run.Events.Add(new RunEvent { Seq = 1, Type = "run.created", Message = "Run created" });
            x.Runs[id] = run;

            var trimmedBase = baseUrl.TrimEnd('/');
            var response = new CreateRunResponse(
                id,
                projectId,
                ticketId,
                run.Title,
                run.Environment,
                run.Revision,
                run.Status,
                run.Verdict,
                run.Seq,
                $"{trimmedBase}/runs/{ticketId}/{id}",
                $"{trimmedBase}/runs/{ticketId}",
                $"{trimmedBase}/runs/{ticketId}/{id}/evidence",
                run.CreatedAt);

            SaveIdempotent(x, q.RequestId, "create_run", hash, response);
            return response;
        });
    }

    public static async Task<RegisterPagesResponse> Pages(RegisterPagesRequest q, JsonDataStore s)
    {
        return await s.WriteAsync(x =>
        {
            var projectId = PathSafety.ValidateSafeId(q.ProjectId, "projectId");
            var envOrigin = ValidateSafeOrigin(q.Environment, "environment");
            var normalizedEnv = q.Environment.Trim().TrimEnd('/');

            var hash = ComputePayloadHash("register_pages", q);
            if (TryGetIdempotent<RegisterPagesResponse>(x, q.RequestId, "register_pages", hash, out var cached))
            {
                return cached!;
            }

            var profile = EnsureProjectOrigin(x, projectId, normalizedEnv, envOrigin);
            var allowedOrigins = new HashSet<string>(profile.AllowedOrigins, StringComparer.OrdinalIgnoreCase);

            var saved = new List<PageDefinition>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changed = false;

            foreach (var input in q.Pages ?? [])
            {
                var pageId = PathSafety.ValidateSafeId(input.PageId, "pageId");
                var role = string.IsNullOrWhiteSpace(input.Role)
                    ? "default"
                    : PathSafety.ValidateSafeId(input.Role, "role");
                var profileName = string.IsNullOrWhiteSpace(input.ProfileName)
                    ? null
                    : PathSafety.ValidateSafeId(input.ProfileName, "profileName");

                var pageOrigin = ValidateSafeOrigin(input.Url, $"pages[{pageId}].url");
                if (!allowedOrigins.Contains(pageOrigin))
                {
                    throw new DomainValidationException(
                        $"Page '{pageId}' origin '{pageOrigin}' is outside allowed origins for project '{projectId}'.");
                }

                var key = $"{projectId}|{normalizedEnv}|{pageId}|{role}";
                if (!seenKeys.Add(key))
                {
                    throw new DomainValidationException(
                        $"Duplicate page registration for pageId '{pageId}' and role '{role}'.");
                }

                var (safeDesc, _) = PathSafety.RedactSensitiveText(input.Description?.Trim() ?? string.Empty);
                var (safeNote, _) = PathSafety.RedactSensitiveText(input.Note?.Trim() ?? string.Empty);
                var readyCondition = string.IsNullOrWhiteSpace(input.ReadyCondition) ? null : input.ReadyCondition.Trim();
                var trimmedUrl = input.Url.Trim();

                if (x.Pages.TryGetValue(key, out var existing))
                {
                    if (!string.Equals(existing.Url, trimmedUrl, StringComparison.Ordinal) ||
                        !string.Equals(existing.Description, safeDesc, StringComparison.Ordinal) ||
                        !string.Equals(existing.Note, safeNote, StringComparison.Ordinal) ||
                        !string.Equals(existing.ProfileName, profileName, StringComparison.Ordinal) ||
                        !string.Equals(existing.ReadyCondition, readyCondition, StringComparison.Ordinal))
                    {
                        existing.Url = trimmedUrl;
                        existing.Description = safeDesc;
                        existing.Note = safeNote;
                        existing.ProfileName = profileName;
                        existing.ReadyCondition = readyCondition;
                        existing.UpdatedAt = DateTimeOffset.UtcNow;
                        changed = true;
                    }

                    saved.Add(existing);
                }
                else
                {
                    var def = new PageDefinition
                    {
                        Key = key,
                        ProjectId = projectId,
                        Environment = normalizedEnv,
                        PageId = pageId,
                        Url = trimmedUrl,
                        Description = safeDesc,
                        Note = safeNote,
                        Role = role,
                        ProfileName = profileName,
                        ReadyCondition = readyCondition,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    x.Pages[key] = def;
                    saved.Add(def);
                    changed = true;
                }
            }

            if (changed)
            {
                x.ContextVersion++;
            }

            var response = new RegisterPagesResponse(projectId, normalizedEnv, saved.Count, x.ContextVersion, saved, []);
            SaveIdempotent(x, q.RequestId, "register_pages", hash, response);
            return response;
        });
    }

    public static async Task<RegisterTestsResponse> Tests(string id, RegisterTestsRequest q, JsonDataStore s)
    {
        return await s.WriteAsync(x =>
        {
            var hash = ComputePayloadHash("register_tests", new { runId = id, q });
            if (TryGetIdempotent<RegisterTestsResponse>(x, q.RequestId, "register_tests", hash, out var cached))
            {
                return cached!;
            }

            var r = Need(x, id);
            if (r.PlanLocked)
            {
                throw new DomainValidationException("The test plan is already locked.", 409);
            }

            if (r.Status is RunStatuses.Cancelled or RunStatuses.Completed)
            {
                throw new DomainValidationException($"Cannot register tests on a {r.Status} run.", 409);
            }

            if (q.Cases is null || q.Cases.Count == 0)
            {
                throw new DomainValidationException("At least one test case is required.");
            }

            var runOrigin = ValidateSafeOrigin(r.Environment, "environment");
            var allowedOrigins = GetAllowedOrigins(x, r.ProjectId, runOrigin);
            var projectPages = GetProjectPages(x, r.ProjectId, runOrigin);
            var knownAcIds = r.AcceptanceCriteria.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var seenCaseIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var newCases = new List<RunCase>();
            var warnings = new List<string>();

            foreach (var input in q.Cases)
            {
                if (input is null)
                {
                    throw new DomainValidationException("Test case entry cannot be null.");
                }

                var caseId = PathSafety.ValidateSafeId(input.CaseId, "caseId");
                if (!seenCaseIds.Add(caseId))
                {
                    throw new DomainValidationException($"Duplicate caseId '{caseId}' in test plan.");
                }

                var type = input.Type?.Trim().ToLowerInvariant();
                if (type is not ("unit" or "browser"))
                {
                    throw new DomainValidationException("Each case requires a caseId and type unit or browser.");
                }

                if (string.IsNullOrWhiteSpace(input.Title))
                {
                    throw new DomainValidationException($"Case '{caseId}' requires a title.");
                }

                if (string.IsNullOrWhiteSpace(input.Expected))
                {
                    throw new DomainValidationException($"Case '{caseId}' requires an expected outcome.");
                }

                var acIds = (input.AcIds ?? [])
                    .Where(a => !string.IsNullOrWhiteSpace(a))
                    .Select(a => a.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (knownAcIds.Count > 0)
                {
                    foreach (var acId in acIds)
                    {
                        if (!knownAcIds.Contains(acId))
                        {
                            warnings.Add($"Case '{caseId}' references unknown AC '{acId}'.");
                        }
                    }
                }

                var role = string.IsNullOrWhiteSpace(input.Role)
                    ? "default"
                    : PathSafety.ValidateSafeId(input.Role, "role");
                string? pageId = null;
                List<BrowserStep> steps = [];
                List<BrowserStep> assertions = [];

                if (type == "browser")
                {
                    pageId = PathSafety.ValidateSafeId(input.PageId, "pageId");
                    if (!HasRegisteredPage(projectPages, pageId, role))
                    {
                        throw new DomainValidationException(
                            $"Page '{pageId}' for role '{role}' is not registered for project '{r.ProjectId}'.");
                    }

                    steps = input.Steps ?? [];
                    assertions = input.Assertions ?? [];

                    if (assertions.Count == 0)
                    {
                        throw new DomainValidationException(
                            $"Browser case '{caseId}' must define at least one structured assertion.");
                    }

                    var currentRole = role;
                    for (var i = 0; i < steps.Count; i++)
                    {
                        ValidateBrowserStep(
                            steps[i],
                            allowInteractions: true,
                            projectPages,
                            allowedOrigins,
                            ref currentRole,
                            $"case '{caseId}' step #{i + 1}");
                    }

                    for (var i = 0; i < assertions.Count; i++)
                    {
                        ValidateBrowserStep(
                            assertions[i],
                            allowInteractions: false,
                            projectPages,
                            allowedOrigins,
                            ref currentRole,
                            $"case '{caseId}' assertion #{i + 1}");
                    }
                }

                var source = type == "browser" ? "casesnap-mcp" : "Agent reported";
                var runCase = new RunCase
                {
                    CaseId = caseId,
                    Type = type,
                    AcIds = acIds,
                    Title = input.Title.Trim(),
                    Preconditions = input.Preconditions,
                    Input = input.Input,
                    Expected = input.Expected.Trim(),
                    ExpectedSource = string.IsNullOrWhiteSpace(input.ExpectedSource) ? "Ticket AC" : input.ExpectedSource.Trim(),
                    PageId = pageId,
                    Role = role,
                    Steps = steps,
                    Assertions = assertions,
                    ExternalTestId = string.IsNullOrWhiteSpace(input.ExternalTestId) ? null : input.ExternalTestId.Trim(),
                    Source = source,
                    Status = AttemptStatuses.Pending,
                    Required = input.Required
                };
                runCase.Attempts.Add(Attempt(runCase, 1));
                newCases.Add(runCase);
            }

            r.Cases.Clear();
            r.Cases.AddRange(newCases);
            r.PlanLocked = true;
            r.ContextVersion = string.IsNullOrWhiteSpace(q.ContextVersion)
                ? x.ContextVersion.ToString()
                : q.ContextVersion.Trim();

            Recalc(r);
            Touch(r, "tests.registered", $"Test plan locked with {r.Cases.Count} case(s)");

            var uncovered = ComputeUncoveredAcIds(r);
            if (uncovered.Count > 0)
            {
                warnings.Add($"Uncovered acceptance criteria: {string.Join(", ", uncovered)}.");
            }

            var response = new RegisterTestsResponse(
                id,
                r.Status,
                true,
                r.Cases.Count(c => c.Type == "browser"),
                r.Cases.Count(c => c.Type == "unit"),
                uncovered,
                warnings,
                r.Cases);

            SaveIdempotent(x, q.RequestId, "register_tests", hash, response);
            return response;
        });
    }

    public static async Task<RunBrowserTestResponse> Browser(
        string id,
        RunBrowserTestRequest q,
        JsonDataStore s,
        BrowserQueue queue)
    {
        var toEnqueue = new List<(string CaseId, string AttemptId)>();

        var response = await s.WriteAsync(x =>
        {
            var hash = ComputePayloadHash("run_browser_test", new { runId = id, q });
            if (TryGetIdempotent<RunBrowserTestResponse>(x, q.RequestId, "run_browser_test", hash, out var cached))
            {
                return cached!;
            }

            var r = Need(x, id);
            if (!r.PlanLocked)
            {
                throw new DomainValidationException("Test plan must be registered before running browser cases.");
            }

            if (r.Status is RunStatuses.Cancelled)
            {
                throw new DomainValidationException("Cancelled run cannot execute browser cases; use retry instead.", 409);
            }

            var ids = q.CaseIds is { Count: > 0 }
                ? q.CaseIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : !string.IsNullOrWhiteSpace(q.CaseId)
                    ? [q.CaseId.Trim()]
                    : r.Cases.Where(c => c.Type == "browser").Select(c => c.CaseId).ToList();

            if (ids.Count == 0)
            {
                throw new DomainValidationException("No browser cases found to queue.");
            }

            var queuedList = new List<QueuedBrowserAttempt>();
            foreach (var cid in ids)
            {
                var c = r.Cases.FirstOrDefault(z => z.CaseId.Equals(cid, StringComparison.OrdinalIgnoreCase))
                    ?? throw new DomainValidationException($"Case '{cid}' not found.");
                if (c.Type != "browser")
                {
                    throw new DomainValidationException("Only browser cases can be run by casesnap-mcp.");
                }

                var latest = c.Attempts.LastOrDefault();
                if (latest is not null && latest.Status is AttemptStatuses.Queued or AttemptStatuses.Running)
                {
                    throw new DomainValidationException($"Browser case '{c.CaseId}' is already {latest.Status}.", 409);
                }

                TestAttempt target;
                if (latest is not null && latest.Status == AttemptStatuses.Pending && !latest.IsClosed)
                {
                    target = latest;
                }
                else
                {
                    target = Attempt(c, c.Attempts.Count + 1);
                    c.Attempts.Add(target);
                }

                target.Status = AttemptStatuses.Queued;
                target.Source = "casesnap-mcp";
                target.Summary = "Queued for browser execution";
                target.IsClosed = false;
                target.CompletedAt = null;
                c.Status = AttemptStatuses.Queued;
                c.UpdatedAt = DateTimeOffset.UtcNow;

                queuedList.Add(new QueuedBrowserAttempt(c.CaseId, target.AttemptId, target.AttemptNumber, target.Status, target.Summary));
                toEnqueue.Add((c.CaseId, target.AttemptId));
            }

            r.CompletedAt = null;
            r.Status = RunStatuses.Running;
            Recalc(r);
            Touch(r, "browser.queued", $"Queued {queuedList.Count} browser case(s)");

            var res = new RunBrowserTestResponse(id, r.Status, r.Verdict, queuedList.Count, queuedList);
            SaveIdempotent(x, q.RequestId, "run_browser_test", hash, res);
            return res;
        });

        foreach (var item in toEnqueue)
        {
            queue.Enqueue(id, item.CaseId, item.AttemptId);
        }

        return response;
    }

    public static UpdateUnitResultResponse Unit(string id, UpdateUnitResultRequest q, CaseSnapStoreState x)
    {
        var hash = ComputePayloadHash("update_result", new { runId = id, q });
        if (TryGetIdempotent<UpdateUnitResultResponse>(x, q.RequestId, "update_result", hash, out var cached))
        {
            return cached!;
        }

        var r = Need(x, id);
        if (!r.PlanLocked)
        {
            throw new DomainValidationException("Test plan must be registered before updating unit results.");
        }

        if (r.Status == RunStatuses.Cancelled)
        {
            throw new DomainValidationException("Run is cancelled; late unit results are rejected.", 409);
        }

        var normalizedStatus = NormalizeUnitStatus(q.Status);
        var c = r.Cases.FirstOrDefault(z => z.CaseId.Equals(q.CaseId, StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainValidationException("Case not found.");
        if (c.Type != "unit")
        {
            throw new DomainValidationException("Browser results must come from the browser runner.");
        }

        TestAttempt attempt;
        if (q.CreateNewAttempt)
        {
            var prev = c.Attempts.LastOrDefault();
            if (prev is not null && !prev.IsClosed)
            {
                prev.IsClosed = true;
                prev.CompletedAt ??= DateTimeOffset.UtcNow;
            }

            attempt = Attempt(c, c.Attempts.Count + 1);
            attempt.Source = "Agent reported";
            c.Attempts.Add(attempt);
            r.CompletedAt = null;
            if (r.Status == RunStatuses.Interrupted)
            {
                r.Status = RunStatuses.WaitingForAgent;
            }
        }
        else
        {
            var latest = c.Attempts.LastOrDefault()
                ?? throw new DomainValidationException("Attempt not found.", 404);

            if (!string.IsNullOrWhiteSpace(q.AttemptId))
            {
                var matched = c.Attempts.FirstOrDefault(z => z.AttemptId.Equals(q.AttemptId.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new DomainValidationException("Attempt not found.", 404);

                if (!string.Equals(matched.AttemptId, latest.AttemptId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new DomainValidationException("Stale attemptId; a newer attempt exists.", 409);
                }

                attempt = matched;
            }
            else
            {
                attempt = latest;
            }

            if (attempt.IsClosed)
            {
                throw new DomainValidationException("Attempt is already closed.", 409);
            }
        }

        attempt.Status = normalizedStatus;
        attempt.Source = "Agent reported";
        attempt.Summary = q.Summary;
        attempt.Actual = q.Actual;
        attempt.FailedStep = q.FailedStep;
        attempt.Diagnostics = q.Diagnostics ?? [];
        attempt.DurationMs = Math.Max(0, q.DurationMs);
        attempt.StartedAt ??= DateTimeOffset.UtcNow;

        if (AttemptStatuses.IsTerminal(attempt.Status))
        {
            attempt.CompletedAt = DateTimeOffset.UtcNow;
            attempt.IsClosed = true;
        }
        else
        {
            attempt.CompletedAt = null;
            attempt.IsClosed = false;
        }

        c.Status = attempt.Status;
        c.UpdatedAt = DateTimeOffset.UtcNow;

        Recalc(r);
        Touch(r, "unit.result", $"Unit case {c.CaseId}: {attempt.Status}", c.CaseId, attempt.AttemptId);

        var response = new UpdateUnitResultResponse(id, c.CaseId, r.Status, r.Verdict, attempt);
        SaveIdempotent(x, q.RequestId, "update_result", hash, response);
        return response;
    }

    public static async Task<CancelRunResponse> Cancel(string id, JsonDataStore s, BrowserQueue queue)
    {
        queue.CancelRun(id);

        return await s.WriteAsync(x =>
        {
            var r = Need(x, id);
            if (r.Status == RunStatuses.Completed)
            {
                throw new DomainValidationException("Run is already completed.", 409);
            }

            if (r.Status == RunStatuses.Cancelled)
            {
                var unitPending = r.Cases.Where(c => c.Type == "unit" && c.Status == AttemptStatuses.Cancelled).Select(c => c.CaseId).ToList();
                return new CancelRunResponse(id, r.Status, r.Verdict, 0, unitPending, "Run is already cancelled.");
            }

            var cancelledBrowser = 0;
            var unitStopList = new List<string>();
            var now = DateTimeOffset.UtcNow;

            foreach (var c in r.Cases)
            {
                var latest = c.Attempts.LastOrDefault();
                if (latest is null || AttemptStatuses.IsTerminal(c.Status))
                {
                    continue;
                }

                latest.Status = AttemptStatuses.Cancelled;
                latest.IsClosed = true;
                latest.CompletedAt = now;
                c.Status = AttemptStatuses.Cancelled;
                c.UpdatedAt = now;

                if (c.Type == "browser")
                {
                    latest.Summary = "Cancelled by user.";
                    cancelledBrowser++;
                }
                else
                {
                    latest.Summary = "Cancelled; request agent to stop external unit test process.";
                    unitStopList.Add(c.CaseId);
                }
            }

            r.Status = RunStatuses.Cancelled;
            r.CompletedAt = now;
            r.Verdict = r.Cases.Any(c => c.Status == AttemptStatuses.Failed)
                ? RunVerdicts.Failed
                : RunVerdicts.Blocked;

            Touch(r, "run.cancelled", $"Run cancelled ({cancelledBrowser} browser case(s) stopped)");

            var msg = unitStopList.Count > 0
                ? $"Cancelled {cancelledBrowser} browser case(s). Request agent to stop unit case(s): {string.Join(", ", unitStopList)}."
                : $"Cancelled {cancelledBrowser} browser case(s).";

            return new CancelRunResponse(id, r.Status, r.Verdict, cancelledBrowser, unitStopList, msg);
        });
    }

    public static async Task<RetryRunResponse> Retry(string id, RetryRunRequest q, JsonDataStore s, BrowserQueue queue)
    {
        var toEnqueue = new List<(string CaseId, string AttemptId)>();

        var response = await s.WriteAsync(x =>
        {
            var hash = ComputePayloadHash("retry_run", new { runId = id, q });
            if (TryGetIdempotent<RetryRunResponse>(x, q.RequestId, "retry_run", hash, out var cached))
            {
                return cached!;
            }

            var r = Need(x, id);
            if (!r.PlanLocked)
            {
                throw new DomainValidationException("Cannot retry a run before its test plan is locked.");
            }

            List<RunCase> targets;
            if (q.CaseIds is { Count: > 0 })
            {
                targets = [];
                foreach (var cid in q.CaseIds.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var found = r.Cases.FirstOrDefault(z => z.CaseId.Equals(cid, StringComparison.OrdinalIgnoreCase))
                        ?? throw new DomainValidationException($"Case '{cid}' not found.");
                    targets.Add(found);
                }
            }
            else
            {
                targets = r.Cases.Where(c => c.Status is AttemptStatuses.Failed or AttemptStatuses.Blocked or AttemptStatuses.Cancelled).ToList();
                if (targets.Count == 0)
                {
                    targets = r.Cases.Where(c => c.Type == "browser").ToList();
                }
            }

            if (targets.Count == 0)
            {
                throw new DomainValidationException("No cases available to retry.");
            }

            var retriedBrowser = new List<QueuedBrowserAttempt>();
            var unitRetry = new List<string>();
            var now = DateTimeOffset.UtcNow;

            foreach (var c in targets)
            {
                if (c.Type == "unit")
                {
                    unitRetry.Add(c.CaseId);
                    continue;
                }

                var latest = c.Attempts.LastOrDefault();
                if (latest is not null && latest.Status is AttemptStatuses.Queued or AttemptStatuses.Running)
                {
                    throw new DomainValidationException($"Browser case '{c.CaseId}' is already {latest.Status}.", 409);
                }

                if (latest is not null && !latest.IsClosed)
                {
                    latest.IsClosed = true;
                    latest.CompletedAt ??= now;
                }

                var nextAttempt = Attempt(c, c.Attempts.Count + 1);
                nextAttempt.Status = AttemptStatuses.Queued;
                nextAttempt.Source = "casesnap-mcp";
                nextAttempt.Summary = "Queued for retry on clean fixture";
                c.Attempts.Add(nextAttempt);
                c.Status = AttemptStatuses.Queued;
                c.UpdatedAt = now;

                retriedBrowser.Add(new QueuedBrowserAttempt(c.CaseId, nextAttempt.AttemptId, nextAttempt.AttemptNumber, nextAttempt.Status, nextAttempt.Summary));
                toEnqueue.Add((c.CaseId, nextAttempt.AttemptId));
            }

            if (retriedBrowser.Count > 0)
            {
                r.CompletedAt = null;
                r.Status = RunStatuses.Running;
                Recalc(r);
                Touch(r, "run.retried", $"Queued retry for {retriedBrowser.Count} browser case(s)");
            }

            var msg = unitRetry.Count > 0
                ? $"Queued {retriedBrowser.Count} browser retry attempt(s). Ask the agent to re-run unit case(s): {string.Join(", ", unitRetry)}."
                : $"Queued {retriedBrowser.Count} browser retry attempt(s).";

            var res = new RetryRunResponse(id, r.Status, retriedBrowser, unitRetry, msg);
            SaveIdempotent(x, q.RequestId, "retry_run", hash, res);
            return res;
        });

        foreach (var item in toEnqueue)
        {
            queue.Enqueue(id, item.CaseId, item.AttemptId);
        }

        return response;
    }

    public static async Task<FinishRunResponse> Finish(string id, FinishRunRequest? q, JsonDataStore s, BrowserQueue queue)
    {
        queue.CancelRun(id);

        return await s.WriteAsync(x =>
        {
            var req = q ?? new FinishRunRequest();
            var hash = ComputePayloadHash("finish_run", new { runId = id, req });
            if (TryGetIdempotent<FinishRunResponse>(x, req.RequestId, "finish_run", hash, out var cached))
            {
                return cached!;
            }

            var r = Need(x, id);
            if (r.Status == RunStatuses.Cancelled)
            {
                throw new DomainValidationException("Cancelled run cannot be finished; retry first.", 409);
            }

            var blockedIds = new List<string>();
            var now = DateTimeOffset.UtcNow;
            var reason = string.IsNullOrWhiteSpace(req.Reason)
                ? "Marked blocked when run was finished with missing results."
                : req.Reason.Trim();

            foreach (var c in r.Cases)
            {
                if (AttemptStatuses.IsTerminal(c.Status))
                {
                    continue;
                }

                var latest = c.Attempts.LastOrDefault();
                if (latest is null)
                {
                    latest = Attempt(c, 1);
                    c.Attempts.Add(latest);
                }

                latest.Status = AttemptStatuses.Blocked;
                latest.Summary = reason;
                latest.IsClosed = true;
                latest.CompletedAt = now;
                c.Status = AttemptStatuses.Blocked;
                c.UpdatedAt = now;
                blockedIds.Add(c.CaseId);
            }

            r.PlanLocked = true;
            r.Status = RunStatuses.Completed;
            r.CompletedAt ??= now;
            Recalc(r);
            Touch(r, "run.finished", blockedIds.Count > 0
                ? $"Run finished with {blockedIds.Count} missing case(s) marked Blocked"
                : "Run finished");

            var msg = blockedIds.Count > 0
                ? $"Run finished with {blockedIds.Count} missing case(s) marked Blocked."
                : "Run finished.";

            var res = new FinishRunResponse(id, r.Status, r.Verdict, blockedIds, msg);
            SaveIdempotent(x, req.RequestId, "finish_run", hash, res);
            return res;
        });
    }

    public static async Task<int> RecoverInterruptedRunsAsync(JsonDataStore s, CancellationToken ct = default)
    {
        return await s.WriteAsync(x =>
        {
            var recovered = 0;
            var now = DateTimeOffset.UtcNow;

            foreach (var r in x.Runs.Values)
            {
                var activeBrowserCases = r.Cases
                    .Where(c => c.Type == "browser" && c.Status is AttemptStatuses.Queued or AttemptStatuses.Running)
                    .ToList();

                if (r.Status != RunStatuses.Running && activeBrowserCases.Count == 0)
                {
                    continue;
                }

                foreach (var c in activeBrowserCases)
                {
                    var latest = c.Attempts.LastOrDefault();
                    if (latest is not null && !latest.IsClosed)
                    {
                        latest.Status = AttemptStatuses.Blocked;
                        latest.Summary = "Interrupted by server restart; requires explicit retry on a clean fixture.";
                        latest.IsClosed = true;
                        latest.CompletedAt = now;
                    }

                    c.Status = AttemptStatuses.Blocked;
                    c.UpdatedAt = now;
                }

                r.Status = RunStatuses.Interrupted;
                r.Verdict = r.Cases.Any(c => c.Status == AttemptStatuses.Failed)
                    ? RunVerdicts.Failed
                    : RunVerdicts.Blocked;
                Touch(r, "run.interrupted", "Run interrupted by server restart; active browser attempts marked Blocked.");
                recovered++;
            }

            return recovered;
        }, ct);
    }

    public static void Recalc(TestRun r)
    {
        if (r.Status is RunStatuses.Cancelled or RunStatuses.Interrupted)
        {
            r.Verdict = r.Cases.Any(c => c.Status == AttemptStatuses.Failed)
                ? RunVerdicts.Failed
                : RunVerdicts.Blocked;
            return;
        }

        if (!r.PlanLocked)
        {
            r.Status = RunStatuses.Planning;
            r.Verdict = RunVerdicts.Pending;
            return;
        }

        // Preserve historical verdict once evidence is deleted after the run already closed.
        if (r.Status == RunStatuses.Completed && r.EvidenceIncomplete && r.CompletedAt is not null)
        {
            return;
        }

        if (r.Cases.Count == 0)
        {
            if (r.Status == RunStatuses.Completed)
            {
                r.Verdict = RunVerdicts.Blocked;
                r.CompletedAt ??= DateTimeOffset.UtcNow;
            }
            else
            {
                r.Status = RunStatuses.WaitingForAgent;
                r.Verdict = RunVerdicts.Pending;
            }
            return;
        }

        var allTerminal = r.Cases.All(c => AttemptStatuses.IsTerminal(c.Status));
        if (!allTerminal)
        {
            var hasActiveBrowser = r.Cases.Any(c =>
                c.Type == "browser" && c.Status is AttemptStatuses.Queued or AttemptStatuses.Running);
            r.Status = hasActiveBrowser ? RunStatuses.Running : RunStatuses.WaitingForAgent;
            r.CompletedAt = null;
            r.Verdict = r.Cases.Any(c => c.Status == AttemptStatuses.Failed)
                ? RunVerdicts.Failed
                : RunVerdicts.Pending;
            return;
        }

        r.Status = RunStatuses.Completed;
        r.CompletedAt ??= DateTimeOffset.UtcNow;
        r.Verdict = ComputeCompletedVerdict(r, allowDeletedAfterClose: false);
    }

    private static string ComputeCompletedVerdict(TestRun r, bool allowDeletedAfterClose)
    {
        if (r.Cases.Any(c => c.Status == AttemptStatuses.Failed))
        {
            return RunVerdicts.Failed;
        }

        var anyPassed = r.Cases.Any(c => c.Status == AttemptStatuses.Passed);
        var anyBlocked = r.Cases.Any(c => c.Status == AttemptStatuses.Blocked);
        var anyRequiredNotPassed = r.Cases.Any(c => c.Required && c.Status != AttemptStatuses.Passed);
        var anyMissingEvidence = r.Cases.Any(c => c.Status == AttemptStatuses.Passed && !HasRequiredEvidence(c, allowDeletedAfterClose));
        var uncoveredAc = ComputeUncoveredAcIds(r);
        var allAcVerified = r.AcceptanceCriteria.All(a => IsAcVerified(r, a.Id, allowDeletedAfterClose));

        if (!anyPassed || anyBlocked || anyRequiredNotPassed || anyMissingEvidence || uncoveredAc.Count > 0 || !allAcVerified)
        {
            return RunVerdicts.Blocked;
        }

        var anyFlakyHistory = r.Cases.Any(c =>
            c.Status == AttemptStatuses.Passed &&
            c.Attempts.Count > 1 &&
            c.Attempts.Take(c.Attempts.Count - 1).Any(a => a.Status == AttemptStatuses.Failed));

        if (anyFlakyHistory)
        {
            return !string.IsNullOrWhiteSpace(r.Revision)
                ? RunVerdicts.Flaky
                : RunVerdicts.NeedsVerification;
        }

        return RunVerdicts.Passed;
    }

    private static string ResolveEffectiveVerdict(TestRun r)
    {
        if (r.Status != RunStatuses.Completed)
        {
            return r.Verdict;
        }

        if (r.EvidenceIncomplete)
        {
            return r.Verdict != RunVerdicts.Blocked
                ? r.Verdict
                : ComputeCompletedVerdict(r, allowDeletedAfterClose: true);
        }

        return ComputeCompletedVerdict(r, allowDeletedAfterClose: false);
    }

    public static RunSummaryItem Summary(TestRun r) => new(
        r.RunId,
        r.ProjectId,
        r.TicketId,
        r.Title,
        r.Environment,
        r.Revision,
        r.Status,
        ResolveEffectiveVerdict(r),
        r.Cases.Count,
        r.Cases.Count(c => AttemptStatuses.IsTerminal(c.Status)),
        r.Cases.Count(c => c.Status == AttemptStatuses.Passed),
        r.Cases.Count(c => c.Status == AttemptStatuses.Failed),
        r.EvidenceIncomplete,
        r.Seq,
        r.CreatedAt,
        r.UpdatedAt,
        $"/runs/{r.TicketId}/{r.RunId}");

    public static PipelineViewResponse Pipeline(TestRun r) => Pipeline(r, afterSeq: null);

    public static PipelineViewResponse Pipeline(CaseSnapStoreState state, string runId, int? afterSeq)
    {
        var run = Need(state, runId);
        var preference = state.Projects.GetValueOrDefault(run.ProjectId)?.CoveragePreference ?? "ask";
        var first = run.Cases.FirstOrDefault(c => c.PageId != null);
        var page = first is null ? null : GetProjectPages(state, run.ProjectId, ValidateSafeOrigin(run.Environment, "environment"))
            .FirstOrDefault(p => p.PageId.Equals(first.PageId, StringComparison.OrdinalIgnoreCase)
                              && p.Role.Equals(first.Role, StringComparison.OrdinalIgnoreCase));
        return Pipeline(run, afterSeq) with
        {
            TargetUrl = Uri.TryCreate(page?.Url ?? run.Environment, UriKind.Absolute, out var uri)
                ? uri.GetLeftPart(UriPartial.Path) : null,
            CoveragePreference = preference,
            Coverage = preference != "skip" && run.Coverage?.Revision == run.Revision ? run.Coverage : null
        };
    }

    public static PipelineViewResponse Pipeline(TestRun r, int? afterSeq)
    {
        var verdict = ResolveEffectiveVerdict(r);
        var uncovered = ComputeUncoveredAcIds(r);
        var allowDeleted = r.Status == RunStatuses.Completed && r.EvidenceIncomplete;
        var acPassed = r.AcceptanceCriteria.Count(a => IsAcVerified(r, a.Id, allowDeleted));

        var progress = new PipelineProgress(
            r.Cases.Count,
            r.Cases.Count(c => AttemptStatuses.IsTerminal(c.Status)),
            r.Cases.Count(c => c.Status == AttemptStatuses.Passed),
            r.Cases.Count(c => c.Status == AttemptStatuses.Failed),
            r.Cases.Count(c => c.Status == AttemptStatuses.Blocked),
            r.Cases.Count(c => !AttemptStatuses.IsTerminal(c.Status)),
            r.Cases.Count(c => c.Type == "browser"),
            r.Cases.Count(c => c.Type == "unit"),
            r.AcceptanceCriteria.Count,
            acPassed,
            uncovered);

        var endTs = r.CompletedAt ?? r.UpdatedAt;
        var durationMs = (long)Math.Max(0, (endTs - r.CreatedAt).TotalMilliseconds);

        var events = afterSeq is int seq and > 0 && seq <= r.Seq
            ? r.Events.Where(e => e.Seq > seq).ToList()
            : r.Events;

        return new PipelineViewResponse(
            r.RunId,
            r.ProjectId,
            r.TicketId,
            r.Title,
            r.Environment,
            r.Revision,
            r.Status,
            verdict,
            r.Seq,
            r.PlanLocked,
            r.EvidenceIncomplete,
            durationMs,
            r.CreatedAt,
            r.UpdatedAt,
            r.CompletedAt,
            progress,
            BuildStepSummaries(r, progress, verdict),
            r.AcceptanceCriteria,
            r.Cases,
            events);
    }

    private static List<PipelineStepSummary> BuildStepSummaries(TestRun r, PipelineProgress p, string verdict)
    {
        var unitCases = r.Cases.Where(c => c.Type == "unit").ToList();
        var browserCases = r.Cases.Where(c => c.Type == "browser").ToList();
        var allArtifacts = r.Cases.SelectMany(c => c.Attempts).SelectMany(a => a.Artifacts).ToList();

        return
        [
            new("ticket", "Ticket", "Passed", $"{r.TicketId} · {r.AcceptanceCriteria.Count} AC"),
            new("context", "DOM sync", r.ContextVersion is not null || r.PlanLocked ? "Passed" : "Pending", r.ContextVersion is not null ? $"Context v{r.ContextVersion}" : "Awaiting context"),
            new("plan", "Test plan", r.PlanLocked ? (p.UncoveredAcIds.Count > 0 ? "Blocked" : "Passed") : "Running", r.PlanLocked ? $"{p.TotalCases} case(s) locked" : "Drafting"),
            new("unit", "Unit · Agent", SummarizeGroup(unitCases, r.PlanLocked), $"{unitCases.Count(c => AttemptStatuses.IsTerminal(c.Status))}/{unitCases.Count} completed"),
            new("browser", "Browser · casesnap-mcp", SummarizeGroup(browserCases, r.PlanLocked), $"{browserCases.Count(c => AttemptStatuses.IsTerminal(c.Status))}/{browserCases.Count} completed"),
            new("evidence", "Evidence", r.EvidenceIncomplete ? "Blocked" : allArtifacts.Any(a => !a.IsDeleted) ? "Passed" : "Pending", r.EvidenceIncomplete ? "Incomplete (deleted)" : $"{allArtifacts.Count(a => !a.IsDeleted)} artifact(s)"),
            new("report", "Report", r.Status == RunStatuses.Completed ? verdict : r.Status, $"{p.AcPassed}/{p.AcTotal} AC passed · {verdict}")
        ];
    }

    private static string SummarizeGroup(List<RunCase> cases, bool planLocked)
    {
        if (!planLocked) return "Pending";
        if (cases.Count == 0) return "Passed";
        if (cases.Any(c => c.Status == AttemptStatuses.Failed)) return "Failed";
        if (cases.Any(c => c.Status is AttemptStatuses.Queued or AttemptStatuses.Running)) return "Running";
        if (cases.Any(c => c.Status is AttemptStatuses.Blocked or AttemptStatuses.Cancelled)) return "Blocked";
        if (cases.All(c => c.Status == AttemptStatuses.Passed)) return "Passed";
        return "Pending";
    }

    private static bool HasRequiredEvidence(RunCase c, bool allowDeletedAfterClose = false)
    {
        var latest = c.Attempts.LastOrDefault();
        if (latest is null) return false;

        var artifacts = allowDeletedAfterClose
            ? latest.Artifacts
            : latest.Artifacts.Where(a => !a.IsDeleted).ToList();

        if (c.Type == "browser")
        {
            return artifacts.Any(a => string.Equals(a.Kind, "screenshot", StringComparison.OrdinalIgnoreCase));
        }

        return artifacts.Count > 0;
    }

    private static List<string> ComputeUncoveredAcIds(TestRun r) =>
        r.AcceptanceCriteria
            .Where(a => !r.Cases.Any(c => c.AcIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase)))
            .Select(a => a.Id)
            .ToList();

    private static bool IsAcVerified(TestRun r, string acId, bool allowDeletedAfterClose)
    {
        var covering = r.Cases.Where(c => c.AcIds.Contains(acId, StringComparer.OrdinalIgnoreCase)).ToList();
        return covering.Count > 0 &&
               covering.All(c => c.Status == AttemptStatuses.Passed && HasRequiredEvidence(c, allowDeletedAfterClose));
    }

    private static string NormalizeUnitStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            throw new DomainValidationException("status is required.");
        }

        return status.Trim().ToLowerInvariant() switch
        {
            "running" => AttemptStatuses.Running,
            "passed" => AttemptStatuses.Passed,
            "failed" => AttemptStatuses.Failed,
            "blocked" => AttemptStatuses.Blocked,
            _ => throw new DomainValidationException($"Unsupported unit attempt status '{status}'. Allowed: Running, Passed, Failed, Blocked.")
        };
    }

    private static ProjectProfile EnsureProjectOrigin(CaseSnapStoreState x, string projectId, string normalizedEnv, string envOrigin)
    {
        if (!x.Projects.TryGetValue(projectId, out var profile))
        {
            profile = new ProjectProfile
            {
                ProjectId = projectId,
                Environment = normalizedEnv,
                AllowedOrigins = [envOrigin]
            };
            x.Projects[projectId] = profile;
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

        return profile;
    }

    private static HashSet<string> GetAllowedOrigins(CaseSnapStoreState x, string projectId, string runOrigin)
    {
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { runOrigin };
        if (x.Projects.TryGetValue(projectId, out var profile))
        {
            foreach (var origin in profile.AllowedOrigins)
            {
                if (!string.IsNullOrWhiteSpace(origin))
                {
                    origins.Add(origin.Trim());
                }
            }
        }
        return origins;
    }

    private static List<PageDefinition> GetProjectPages(CaseSnapStoreState x, string projectId, string runOrigin)
    {
        var result = new List<PageDefinition>();
        foreach (var page in x.Pages.Values)
        {
            if (!page.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Uri.TryCreate(page.Environment, UriKind.Absolute, out var pageEnvUri) &&
                string.Equals(pageEnvUri.GetLeftPart(UriPartial.Authority), runOrigin, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(page);
            }
        }
        return result;
    }

    private static bool HasRegisteredPage(List<PageDefinition> pages, string pageId, string role) =>
        pages.Any(p =>
            p.PageId.Equals(pageId, StringComparison.OrdinalIgnoreCase) &&
            p.Role.Equals(role, StringComparison.OrdinalIgnoreCase));

    private static void ValidateBrowserStep(
        BrowserStep? step,
        bool allowInteractions,
        List<PageDefinition> projectPages,
        HashSet<string> allowedOrigins,
        ref string currentRole,
        string label)
    {
        if (step is null || string.IsNullOrWhiteSpace(step.Action))
        {
            throw new DomainValidationException($"Browser {label} requires an action.");
        }

        var action = step.Action.Trim().ToLowerInvariant();
        var isInteraction = InteractionActions.Contains(action);
        var isAssertion = AssertionActions.Contains(action);

        if (!isInteraction && !isAssertion)
        {
            throw new DomainValidationException($"Browser {label} uses unsupported action '{step.Action}'.");
        }

        if (!allowInteractions && isInteraction)
        {
            throw new DomainValidationException($"Browser {label} cannot use interaction action '{step.Action}' in assertions.");
        }

        if (LocatorRequiredActions.Contains(action) && string.IsNullOrWhiteSpace(step.Locator))
        {
            throw new DomainValidationException($"Browser {label} action '{action}' requires a locator.");
        }

        if (!string.IsNullOrWhiteSpace(step.Locator))
        {
            ValidateLocator(step.Locator, label);
        }

        switch (action)
        {
            case "open":
            {
                var targetRole = string.IsNullOrWhiteSpace(step.Role)
                    ? currentRole
                    : PathSafety.ValidateSafeId(step.Role, "role");

                if (!string.IsNullOrWhiteSpace(step.PageId))
                {
                    var pid = PathSafety.ValidateSafeId(step.PageId, "pageId");
                    if (!HasRegisteredPage(projectPages, pid, targetRole))
                    {
                        throw new DomainValidationException(
                            $"Browser {label} references unregistered page '{pid}' for role '{targetRole}'.");
                    }
                    currentRole = targetRole;
                }
                else if (!string.IsNullOrWhiteSpace(step.Value))
                {
                    var urlVal = step.Value.Trim();
                    if (!urlVal.StartsWith('/'))
                    {
                        var origin = ValidateSafeOrigin(urlVal, $"{label}.value");
                        if (!allowedOrigins.Contains(origin))
                        {
                            throw new DomainValidationException(
                                $"Browser {label} URL origin '{origin}' is outside allowed origins.");
                        }
                    }
                    currentRole = targetRole;
                }
                else
                {
                    throw new DomainValidationException($"Browser {label} action 'open' requires pageId or value.");
                }
                break;
            }
            case "fill":
                if (step.Value is null && string.IsNullOrWhiteSpace(step.SecretRef))
                {
                    throw new DomainValidationException($"Browser {label} action 'fill' requires value or secretRef.");
                }
                if (!string.IsNullOrWhiteSpace(step.SecretRef))
                {
                    PathSafety.ValidateSafeId(step.SecretRef, "secretRef");
                }
                break;
            case "select":
            case "press":
            case "text":
                if (string.IsNullOrWhiteSpace(step.Value))
                {
                    throw new DomainValidationException($"Browser {label} action '{action}' requires value.");
                }
                break;
            case "url":
                if (string.IsNullOrWhiteSpace(step.Value))
                {
                    throw new DomainValidationException($"Browser {label} action 'url' requires value.");
                }
                if (step.Value.Trim().StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                    step.Value.Trim().StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                    step.Value.Trim().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    throw new DomainValidationException($"Browser {label} action 'url' uses a disallowed scheme.");
                }
                break;
            case "count":
                if (step.Count is null or < 0)
                {
                    throw new DomainValidationException($"Browser {label} action 'count' requires a non-negative count.");
                }
                break;
        }
    }

    private static void ValidateLocator(string locator, string label)
    {
        var trimmed = locator.Trim();
        foreach (var prefix in AllowedLocatorPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (trimmed.Length <= prefix.Length || string.IsNullOrWhiteSpace(trimmed[prefix.Length..]))
                {
                    throw new DomainValidationException($"Browser {label} locator '{locator}' is missing a target value.");
                }
                return;
            }
        }

        throw new DomainValidationException(
            $"Browser {label} locator '{locator}' must start with one of: testid:, label:, role:, text:, css:.");
    }

    internal static string ComputePayloadHash<T>(string operation, T payload) =>
        PathSafety.ComputeSha256Hex($"{operation}:{JsonSerializer.Serialize(payload, JsonOptions)}");
}
