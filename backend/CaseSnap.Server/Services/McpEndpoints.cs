using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace CaseSnap.Server.Services;

public static partial class McpEndpoints
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,128}$", RegexOptions.Compiled)]
    private static partial Regex SafeSessionIdRegex();

    public static IEndpointRouteBuilder MapCaseSnapMcp(this IEndpointRouteBuilder app)
    {
        app.MapPost("/mcp", HandlePostAsync);
        app.MapDelete("/mcp", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        });
        app.MapGet("/mcp", (HttpContext ctx) =>
        {
            ctx.Response.Headers.Allow = "POST, DELETE";
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        });

        return app;
    }

    private static async Task HandlePostAsync(
        HttpContext http,
        JsonDataStore store,
        ContextService contextService,
        BrowserQueue browserQueue,
        IOptions<CaseSnapOptions> optionsAccessor)
    {
        http.Response.Headers.CacheControl = "no-store";

        var reqProtoHeader = http.Request.Headers["MCP-Protocol-Version"].ToString().Trim();
        if (!string.IsNullOrEmpty(reqProtoHeader) && !McpCatalog.SupportedProtocolVersions.Contains(reqProtoHeader))
        {
            http.Response.Headers["MCP-Protocol-Version"] = McpCatalog.DefaultProtocolVersion;
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(
                RpcError(null, -32600, $"Unsupported MCP-Protocol-Version '{reqProtoHeader}'."),
                CamelJson,
                http.RequestAborted);
            return;
        }

        var responseProto = string.IsNullOrEmpty(reqProtoHeader) ? McpCatalog.DefaultProtocolVersion : reqProtoHeader;
        var incomingSession = http.Request.Headers["Mcp-Session-Id"].ToString().Trim();
        if (!string.IsNullOrEmpty(incomingSession) && SafeSessionIdRegex().IsMatch(incomingSession))
        {
            http.Response.Headers["Mcp-Session-Id"] = incomingSession;
        }

        JsonDocument doc;
        try
        {
            doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
        }
        catch (JsonException)
        {
            http.Response.Headers["MCP-Protocol-Version"] = responseProto;
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(
                RpcError(null, -32700, "Parse error: invalid JSON payload."),
                CamelJson,
                http.RequestAborted);
            return;
        }

        using (doc)
        {
            var options = optionsAccessor.Value;
            var baseUrl = http.Request.Host.HasValue
                ? $"{http.Request.Scheme}://{http.Request.Host}"
                : options.BaseUrl.TrimEnd('/');

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                if (doc.RootElement.GetArrayLength() == 0)
                {
                    http.Response.Headers["MCP-Protocol-Version"] = responseProto;
                    http.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await http.Response.WriteAsJsonAsync(
                        RpcError(null, -32600, "Invalid Request: empty JSON-RPC batch."),
                        CamelJson,
                        http.RequestAborted);
                    return;
                }

                var batchResponses = new List<object>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var outcome = await HandleSingleMessageAsync(item, store, contextService, browserQueue, options, baseUrl, incomingSession);
                    if (outcome.NegotiatedProtocol is not null)
                    {
                        responseProto = outcome.NegotiatedProtocol;
                    }
                    if (outcome.IssuedSessionId is not null)
                    {
                        http.Response.Headers["Mcp-Session-Id"] = outcome.IssuedSessionId;
                    }
                    if (outcome.Response is not null)
                    {
                        batchResponses.Add(outcome.Response);
                    }
                }

                http.Response.Headers["MCP-Protocol-Version"] = responseProto;
                if (batchResponses.Count == 0)
                {
                    http.Response.StatusCode = StatusCodes.Status202Accepted;
                    return;
                }

                http.Response.StatusCode = StatusCodes.Status200OK;
                await http.Response.WriteAsJsonAsync(batchResponses, CamelJson, http.RequestAborted);
                return;
            }

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                http.Response.Headers["MCP-Protocol-Version"] = responseProto;
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                await http.Response.WriteAsJsonAsync(
                    RpcError(null, -32600, "Invalid Request: expected JSON-RPC object or batch array."),
                    CamelJson,
                    http.RequestAborted);
                return;
            }

            var single = await HandleSingleMessageAsync(
                doc.RootElement, store, contextService, browserQueue, options, baseUrl, incomingSession);

            if (single.NegotiatedProtocol is not null)
            {
                responseProto = single.NegotiatedProtocol;
            }
            if (single.IssuedSessionId is not null)
            {
                http.Response.Headers["Mcp-Session-Id"] = single.IssuedSessionId;
            }

            http.Response.Headers["MCP-Protocol-Version"] = responseProto;

            if (single.IsNotification)
            {
                http.Response.StatusCode = StatusCodes.Status202Accepted;
                return;
            }

            http.Response.StatusCode = single.HttpStatusCode;
            await http.Response.WriteAsJsonAsync(single.Response, CamelJson, http.RequestAborted);
        }
    }

    private sealed record RpcOutcome(
        object? Response,
        int HttpStatusCode = StatusCodes.Status200OK,
        bool IsNotification = false,
        string? NegotiatedProtocol = null,
        string? IssuedSessionId = null);

    private static async Task<RpcOutcome> HandleSingleMessageAsync(
        JsonElement msg,
        JsonDataStore store,
        ContextService contextService,
        BrowserQueue browserQueue,
        CaseSnapOptions options,
        string baseUrl,
        string incomingSession)
    {
        if (msg.ValueKind != JsonValueKind.Object)
        {
            return new RpcOutcome(RpcError(null, -32600, "Invalid Request: message must be an object."), StatusCodes.Status400BadRequest);
        }

        var hasId = msg.TryGetProperty("id", out var idEl);
        object? id = hasId ? CloneId(idEl) : null;

        if (!msg.TryGetProperty("jsonrpc", out var verEl) || verEl.ValueKind != JsonValueKind.String || verEl.GetString() != "2.0")
        {
            return new RpcOutcome(RpcError(id, -32600, "Invalid Request: jsonrpc must be '2.0'."), StatusCodes.Status400BadRequest);
        }

        if (!msg.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(methodEl.GetString()))
        {
            return new RpcOutcome(RpcError(id, -32600, "Invalid Request: method must be a non-empty string."), StatusCodes.Status400BadRequest);
        }

        var method = methodEl.GetString()!;

        // JSON-RPC notifications have no "id" member and must receive 202 Accepted with no body.
        if (!hasId)
        {
            return new RpcOutcome(null, StatusCodes.Status202Accepted, IsNotification: true);
        }

        var hasParams = msg.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind != JsonValueKind.Null && paramsEl.ValueKind != JsonValueKind.Undefined;

        switch (method)
        {
            case "initialize":
            {
                var requestedVersion = hasParams && paramsEl.ValueKind == JsonValueKind.Object &&
                                       paramsEl.TryGetProperty("protocolVersion", out var pv) && pv.ValueKind == JsonValueKind.String
                    ? pv.GetString()
                    : null;

                var negotiated = requestedVersion is not null && McpCatalog.SupportedProtocolVersions.Contains(requestedVersion)
                    ? requestedVersion
                    : McpCatalog.DefaultProtocolVersion;

                var sessionId = !string.IsNullOrEmpty(incomingSession) && SafeSessionIdRegex().IsMatch(incomingSession)
                    ? incomingSession
                    : Guid.NewGuid().ToString("N");

                var result = new Dictionary<string, object>
                {
                    ["protocolVersion"] = negotiated,
                    ["capabilities"] = new Dictionary<string, object>
                    {
                        ["tools"] = new Dictionary<string, object> { ["listChanged"] = false },
                        ["resources"] = new Dictionary<string, object> { ["subscribe"] = false, ["listChanged"] = false },
                        ["extensions"] = new Dictionary<string, object>
                        {
                            ["io.modelcontextprotocol/ui"] = new Dictionary<string, object>
                            {
                                ["mimeTypes"] = new[] { McpCatalog.UiMimeType }
                            }
                        }
                    },
                    ["serverInfo"] = new Dictionary<string, object>
                    {
                        ["name"] = "casesnap-mcp",
                        ["version"] = string.IsNullOrWhiteSpace(options.Version) ? "1.0.0" : options.Version
                    },
                    ["instructions"] = """
                        Register pages, sync DOM, search context, create a run with revision, lock tests, run browser tests, report unit results and export evidence.
                        Check get_run.coveragePreference first. If skip, run normally without coverage and do not prompt. Detect language, framework and existing coverage config, then standalone tools.
                        Before installing missing tooling ask whether to install isolated outside the repository, add a project dependency or skip. Only at installation, if generated files will land in the repository, ask whether to ignore those files. Save choices via update_coverage (coveragePreference only).
                        Run tests and parse machine-readable reports yourself. Submit measured counts and small redacted diff hunks with update_coverage. Include line testIds only with measured attribution. Never infer coverage or block tests when unavailable.
                        """.Trim()
                };

                return new RpcOutcome(RpcOk(id, result), NegotiatedProtocol: negotiated, IssuedSessionId: sessionId);
            }

            case "ping":
                return new RpcOutcome(RpcOk(id, new Dictionary<string, object>()));

            case "tools/list":
                return new RpcOutcome(RpcOk(id, new { tools = McpCatalog.Tools }));

            case "resources/list":
                return new RpcOutcome(RpcOk(id, new { resources = McpCatalog.Resources }));

            case "resources/templates/list":
                return new RpcOutcome(RpcOk(id, new { resourceTemplates = Array.Empty<object>() }));

            case "resources/read":
            {
                if (!hasParams || paramsEl.ValueKind != JsonValueKind.Object ||
                    !paramsEl.TryGetProperty("uri", out var uriEl) || uriEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(uriEl.GetString()))
                {
                    return new RpcOutcome(RpcError(id, -32602, "Invalid params: uri is required."));
                }

                var uri = uriEl.GetString()!.Trim();
                if (!string.Equals(uri, McpCatalog.UiResourceUri, StringComparison.Ordinal))
                {
                    return new RpcOutcome(RpcError(id, -32002, "Resource not found."));
                }

                var contentItem = new Dictionary<string, object>
                {
                    ["uri"] = McpCatalog.UiResourceUri,
                    ["mimeType"] = McpCatalog.UiMimeType,
                    ["text"] = McpCatalog.EmbeddedRunHtml,
                    ["_meta"] = McpCatalog.GetResourceUiMeta()
                };

                return new RpcOutcome(RpcOk(id, new { contents = new[] { contentItem } }));
            }

            case "tools/call":
            {
                if (!hasParams || paramsEl.ValueKind != JsonValueKind.Object ||
                    !paramsEl.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    return new RpcOutcome(RpcError(id, -32602, "Invalid params: tools/call requires a string 'name'."));
                }

                var toolName = nameEl.GetString()!.Trim();
                JsonElement argsEl = default;
                if (paramsEl.TryGetProperty("arguments", out var rawArgs) &&
                    rawArgs.ValueKind != JsonValueKind.Null &&
                    rawArgs.ValueKind != JsonValueKind.Undefined)
                {
                    if (rawArgs.ValueKind != JsonValueKind.Object)
                    {
                        return new RpcOutcome(RpcError(id, -32602, "Invalid params: arguments must be a JSON object."));
                    }
                    argsEl = rawArgs;
                }

                return new RpcOutcome(await ExecuteToolAsync(id, toolName, argsEl, store, contextService, browserQueue, options, baseUrl));
            }

            default:
                return new RpcOutcome(RpcError(id, -32601, $"Method not found: '{method}'."));
        }
    }

    private static async Task<object> ExecuteToolAsync(
        object? id,
        string toolName,
        JsonElement args,
        JsonDataStore store,
        ContextService contextService,
        BrowserQueue browserQueue,
        CaseSnapOptions options,
        string baseUrl)
    {
        try
        {
            var dataRoot = store.DataRoot;
            object structured = toolName switch
            {
                "register_pages" => await CallRegisterPagesAsync(args, contextService, dataRoot),
                "sync_pages" => await CallSyncPagesAsync(args, contextService, dataRoot),
                "search_context" => await CallSearchContextAsync(args, contextService, store),
                "create_run" => await CallCreateRunAsync(args, store, baseUrl, dataRoot),
                "register_tests" => await CallRegisterTestsAsync(args, store, dataRoot),
                "run_browser_test" => await CallRunBrowserTestAsync(args, store, browserQueue, dataRoot),
                "update_result" => await CallUpdateResultAsync(args, store, dataRoot),
                "update_coverage" => await CallUpdateCoverageAsync(args, store),
                "get_run" => await CallGetRunAsync(args, store, contextService, baseUrl, dataRoot),
                "add_evidence" => await CallAddEvidenceAsync(args, store, options),
                "get_evidence" => await CallGetEvidenceAsync(args, store, baseUrl, dataRoot),
                "export_report" => await CallExportReportAsync(args, store, baseUrl, dataRoot),
                _ => throw new DomainValidationException($"Unknown tool '{toolName}'.", 404)
            };

            var content = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["text"] = JsonSerializer.Serialize(structured, CamelJson)
                }
            };

            var toolResult = new Dictionary<string, object>
            {
                ["content"] = content,
                ["structuredContent"] = structured
            };

            if (McpCatalog.UiLinkedToolNames.Contains(toolName))
            {
                content.Add(new Dictionary<string, object>
                {
                    ["type"] = "resource_link",
                    ["uri"] = McpCatalog.UiResourceUri,
                    ["name"] = "CaseSnap Pipeline & Evidence",
                    ["mimeType"] = McpCatalog.UiMimeType
                });
                toolResult["_meta"] = McpCatalog.GetToolUiMeta();
            }

            return RpcOk(id, toolResult);
        }
        catch (DomainValidationException ex)
        {
            return ToolError(id, SanitizeText(ex.Message, store.DataRoot, 500) ?? "Validation error.", ex.StatusCode);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException or KeyNotFoundException)
        {
            return ToolError(id, SanitizeText(ex.Message, store.DataRoot, 500) ?? "Invalid tool arguments.", 400);
        }
        catch
        {
            return ToolError(id, "Internal server error.", 500);
        }
    }

    private static async Task<object> CallRegisterPagesAsync(JsonElement args, ContextService contextService, string dataRoot)
    {
        var projectId = RequireString(args, "projectId");
        var environment = RequireString(args, "environment");
        var pagesEl = RequireArray(args, "pages");
        if (pagesEl.GetArrayLength() == 0)
        {
            throw new DomainValidationException("pages must contain at least one page.");
        }

        var req = DeserializeArgs<RegisterPagesRequest>(args);
        if (req.Pages is null || req.Pages.Count == 0)
        {
            throw new DomainValidationException("pages must contain at least one page.");
        }

        var res = await contextService.RegisterAsync(req with { ProjectId = projectId, Environment = environment });
        return new
        {
            projectId = res.ProjectId,
            environment = res.Environment,
            savedCount = res.SavedCount,
            contextVersion = res.ContextVersion,
            pages = res.Pages.Select(p => new
            {
                p.PageId,
                p.Url,
                p.Role,
                description = SanitizeText(p.Description, dataRoot, 300),
                p.LastSyncedAt
            }).ToList(),
            errors = SanitizeList(res.Errors, dataRoot)
        };
    }

    private static async Task<object> CallSyncPagesAsync(JsonElement args, ContextService contextService, string dataRoot)
    {
        var projectId = RequireString(args, "projectId");
        var pageIds = OptionalStringList(args, "pageIds");
        var res = await contextService.SyncAsync(new SyncPagesRequest(projectId, pageIds));
        return new
        {
            res.JobId,
            res.ProjectId,
            res.Status,
            res.Added,
            res.Updated,
            res.Deleted,
            res.Reused,
            res.ContextVersion,
            errors = SanitizeList(res.Errors, dataRoot)
        };
    }

    private static async Task<object> CallSearchContextAsync(JsonElement args, ContextService contextService, JsonDataStore store)
    {
        var dataRoot = store.DataRoot;
        var id = OptionalString(args, "projectId");
        var profile = await store.ReadAsync(s => id == null ? ProjectDirectory.Selected(s) :
            s.Projects.GetValueOrDefault(PathSafety.ValidateSafeId(id, "projectId")));
        if (profile == null)
        {
            return new { credentialsMissing = true, message = "Tell the user to create or select the project in CaseSnap before login." };
        }
        var project = ProjectDirectory.Describe(profile, dataRoot);
        var url = OptionalString(args, "url");
        var query = OptionalString(args, "query");
        var role = OptionalString(args, "role");
        var login = LoginProfiles.Describe(dataRoot, project, url == null ? project.ActiveUrl : ProjectDirectory.ValidateUrl(url), role);
        if (query == null)
        {
            return new { project.ProjectId, project.Urls, project.ActiveUrl, login };
        }
        var topK = OptionalInt(args, "topK") ?? 5;
        topK = Math.Clamp(topK, 1, 20);

        var res = await contextService.SearchAsync(new SearchContextRequest(project.ProjectId, query, role, topK));
        return new
        {
            res.ProjectId,
            project.Urls,
            project.ActiveUrl,
            login,
            query = SanitizeText(res.Query, dataRoot, 300),
            res.SearchMode,
            res.ContextVersion,
            pages = res.Pages.Select(p => new
            {
                p.PageId,
                p.Url,
                p.Role,
                description = SanitizeText(p.Description, dataRoot, 300),
                p.Score,
                reason = SanitizeText(p.Reason, dataRoot, 200),
                p.LastSyncedAt
            }).ToList(),
            components = res.Components.Select(c => new
            {
                c.ComponentId,
                c.PageId,
                c.Role,
                name = SanitizeText(c.Name, dataRoot, 200),
                c.UiRole,
                c.Locator,
                c.Score,
                reason = SanitizeText(c.Reason, dataRoot, 200),
                c.Version
            }).ToList(),
            historicalCases = res.HistoricalCases.Select(h => new
            {
                h.RunId,
                h.CaseId,
                h.Type,
                title = SanitizeText(h.Title, dataRoot, 200),
                expected = SanitizeText(h.Expected, dataRoot, 300),
                h.Status,
                h.Score,
                reason = SanitizeText(h.Reason, dataRoot, 200)
            }).ToList()
        };
    }

    private static async Task<object> CallCreateRunAsync(JsonElement args, JsonDataStore store, string baseUrl, string dataRoot)
    {
        var requestId = RequireString(args, "requestId");
        var projectId = RequireString(args, "projectId");
        var ticketId = RequireString(args, "ticketId");
        var title = RequireString(args, "title");
        var environment = RequireString(args, "environment");

        var req = DeserializeArgs<CreateRunRequest>(args) with
        {
            RequestId = requestId,
            ProjectId = projectId,
            TicketId = ticketId,
            Title = SanitizeText(title, dataRoot, 300) ?? title,
            Environment = environment
        };

        var res = await PipelineService.Create(req, store, baseUrl);
        var project = await store.ReadAsync(s => ProjectDirectory.Describe(s.Projects[res.ProjectId], dataRoot));
        return new
        {
            res.RunId,
            res.ProjectId,
            login = LoginProfiles.Describe(dataRoot, project, res.Environment),
            res.TicketId,
            title = SanitizeText(res.Title, dataRoot, 300),
            res.Environment,
            res.Revision,
            res.Status,
            res.Verdict,
            res.Seq,
            res.Url,
            res.ShortUrl,
            res.EvidenceUrl,
            uiResourceUri = McpCatalog.UiResourceUri,
            res.CreatedAt
        };
    }

    private static async Task<object> CallRegisterTestsAsync(JsonElement args, JsonDataStore store, string dataRoot)
    {
        var requestId = RequireString(args, "requestId");
        var runId = RequireString(args, "runId");
        var casesEl = RequireArray(args, "cases");
        if (casesEl.GetArrayLength() == 0)
        {
            throw new DomainValidationException("cases must contain at least one test case.");
        }

        // Enforce real v1 workflow: reject removed simulation properties and validate BrowserStep syntax upfront.
        foreach (var item in casesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new DomainValidationException("Each item in cases must be an object.");
            }
            if (HasPropertyIgnoreCase(item, "simulateOutcome") || HasPropertyIgnoreCase(item, "simulateActual"))
            {
                throw new DomainValidationException("Simulation properties (simulateOutcome, simulateActual) are not supported in v1.");
            }
        }

        var req = DeserializeArgs<RegisterTestsRequest>(args) with { RequestId = requestId };
        if (req.Cases is null || req.Cases.Count == 0)
        {
            throw new DomainValidationException("cases must contain at least one test case.");
        }

        foreach (var c in req.Cases)
        {
            ValidateBrowserSteps(c.CaseId, c.Steps, allowAllActions: true);
            ValidateBrowserSteps(c.CaseId, c.Assertions, allowAllActions: false);
        }

        var res = await PipelineService.Tests(runId, req, store);
        return new
        {
            res.RunId,
            res.Status,
            res.PlanLocked,
            res.BrowserCaseCount,
            res.UnitCaseCount,
            res.UncoveredAcIds,
            warnings = SanitizeList(res.Warnings, dataRoot),
            cases = res.Cases.Select(c => new
            {
                c.CaseId,
                c.Type,
                c.AcIds,
                title = SanitizeText(c.Title, dataRoot, 240),
                c.Status,
                c.Required,
                c.PageId,
                c.Role,
                attempts = c.Attempts.Select(a => new
                {
                    a.AttemptId,
                    a.AttemptNumber,
                    a.Status
                }).ToList()
            }).ToList(),
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<object> CallRunBrowserTestAsync(
        JsonElement args, JsonDataStore store, BrowserQueue browserQueue, string dataRoot)
    {
        var requestId = RequireString(args, "requestId");
        var runId = RequireString(args, "runId");
        var req = DeserializeArgs<RunBrowserTestRequest>(args) with { RequestId = requestId };
        var res = await PipelineService.Browser(runId, req, store, browserQueue);
        return new
        {
            res.RunId,
            res.Status,
            res.Verdict,
            res.QueuedCount,
            attempts = res.Attempts.Select(a => new
            {
                a.CaseId,
                a.AttemptId,
                a.AttemptNumber,
                a.Status,
                summary = SanitizeText(a.Summary, dataRoot, 300)
            }).ToList(),
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<object> CallUpdateResultAsync(JsonElement args, JsonDataStore store, string dataRoot)
    {
        var requestId = RequireString(args, "requestId");
        var runId = RequireString(args, "runId");
        var caseId = RequireString(args, "caseId");
        var status = RequireString(args, "status");
        var summary = RequireString(args, "summary");

        if (!McpCatalog.AllowedUnitStatuses.Contains(status, StringComparer.Ordinal))
        {
            throw new DomainValidationException(
                $"Invalid status '{status}'. Allowed values: {string.Join(", ", McpCatalog.AllowedUnitStatuses)}.");
        }

        var rawReq = DeserializeArgs<UpdateUnitResultRequest>(args);
        if (!rawReq.CreateNewAttempt && string.IsNullOrWhiteSpace(rawReq.AttemptId))
        {
            throw new DomainValidationException("attemptId is required unless createNewAttempt is true.");
        }

        var sanitizedReq = rawReq with
        {
            RequestId = requestId,
            CaseId = caseId,
            Status = status,
            Summary = SanitizeText(summary, dataRoot, 1000) ?? string.Empty,
            Actual = SanitizeText(rawReq.Actual, dataRoot, 1000),
            FailedStep = SanitizeText(rawReq.FailedStep, dataRoot, 500),
            Diagnostics = SanitizeList(rawReq.Diagnostics, dataRoot)
        };

        var res = await store.WriteAsync(state => PipelineService.Unit(runId, sanitizedReq, state));
        return new
        {
            res.RunId,
            res.CaseId,
            res.RunStatus,
            res.RunVerdict,
            attempt = CompactAttempt(res.Attempt, dataRoot),
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<CoverageReceipt> CallUpdateCoverageAsync(JsonElement args, JsonDataStore store)
    {
        if (args.GetRawText().Length > 512 * 1024)
            throw new DomainValidationException("Coverage payload exceeds 512 KiB.", 413);
        var request = DeserializeArgs<CoverageUpdate>(args);
        return await store.WriteAsync(state => CoverageService.Update(state, request));
    }

    private static object? AgentHandoff(PipelineViewResponse run, string dataRoot)
    {
        var login = run.Cases.Where(c => c.LoginAccountName != null && c.LoginUrl != null)
            .MaxBy(c => c.UpdatedAt);
        if (login == null) return null;
        var profile = LoginProfiles.Resolve(dataRoot, run.ProjectId, login.LoginUrl!, login.LoginAccountId);
        if (profile == null || profile.Name != login.LoginAccountName) return null;
        string? Clean(string? text)
        {
            if (text == null) return null;
            foreach (var secret in new[] { profile.Password, profile.Username })
                if (secret.Length > 0) text = text.Replace(secret, "[redacted]", StringComparison.Ordinal);
            return SanitizeText(text, dataRoot, 4000);
        }
        return new { name = Clean(profile.Name), role = Clean(profile.Role), note = Clean(profile.Note) };
    }

    private static async Task<object> CallGetRunAsync(
        JsonElement args, JsonDataStore store, ContextService contextService, string baseUrl, string dataRoot)
    {
        var runId = OptionalString(args, "runId");
        var jobId = OptionalString(args, "jobId");

        if (!string.IsNullOrWhiteSpace(runId) && !string.IsNullOrWhiteSpace(jobId))
        {
            throw new DomainValidationException("Provide either runId or jobId, not both.");
        }
        if (string.IsNullOrWhiteSpace(runId) && string.IsNullOrWhiteSpace(jobId))
        {
            throw new DomainValidationException("Either runId or jobId is required.");
        }

        if (!string.IsNullOrWhiteSpace(jobId))
        {
            var job = await contextService.GetJobAsync(jobId);
            return new
            {
                kind = "sync_job",
                job.JobId,
                job.ProjectId,
                job.Status,
                job.PageIds,
                job.Added,
                job.Updated,
                job.Deleted,
                job.Reused,
                job.ContextVersion,
                errors = SanitizeList(job.Errors, dataRoot),
                job.CreatedAt,
                job.CompletedAt,
                uiResourceUri = McpCatalog.UiResourceUri
            };
        }

        var afterSeq = OptionalInt(args, "afterSeq");
        if (afterSeq is < 0)
        {
            throw new DomainValidationException("afterSeq must be >= 0.");
        }

        var (view, project) = await store.ReadAsync(s =>
        {
            var run = PipelineService.Pipeline(s, runId!, afterSeq);
            return (run, s.Projects.GetValueOrDefault(run.ProjectId));
        });
        var missingInfo = new List<string>();
        if (view.Progress.UncoveredAcIds.Count > 0)
        {
            missingInfo.Add($"Uncovered AC IDs: {string.Join(", ", view.Progress.UncoveredAcIds)}");
        }
        if (view.Progress.PendingCases > 0)
        {
            missingInfo.Add($"{view.Progress.PendingCases} case(s) still pending or running.");
        }
        if (view.EvidenceIncomplete)
        {
            missingInfo.Add("Evidence incomplete: one or more artifacts were deleted.");
        }

        return new
        {
            kind = "run",
            view.RunId,
            view.ProjectId,
            view.TicketId,
            title = SanitizeText(view.Title, dataRoot, 300),
            view.Environment,
            view.Revision,
            view.Status,
            view.Verdict,
            view.Seq,
            view.PlanLocked,
            view.EvidenceIncomplete,
            view.DurationMs,
            view.Progress,
            view.CoveragePreference,
            view.Coverage,
            login = project == null ? null : LoginProfiles.Describe(dataRoot, ProjectDirectory.Describe(project, dataRoot), view.TargetUrl ?? view.Environment),
            agentHandoff = AgentHandoff(view, dataRoot),
            steps = view.Steps.Select(s => new
            {
                s.Key,
                s.Label,
                s.Status,
                summary = SanitizeText(s.Summary, dataRoot, 300)
            }).ToList(),
            cases = view.Cases.Select(c => new
            {
                c.CaseId,
                c.Type,
                c.AcIds,
                title = SanitizeText(c.Title, dataRoot, 240),
                c.Status,
                c.Source,
                c.Required,
                latestAttempt = c.Attempts.Count > 0 ? CompactAttempt(c.Attempts[^1], dataRoot) : null,
                attempts = c.Attempts.Select(a => CompactAttempt(a, dataRoot)).ToList()
            }).ToList(),
            events = view.Events.Select(e => new
            {
                e.Seq,
                e.Type,
                message = SanitizeText(e.Message, dataRoot, 300),
                e.CaseId,
                e.AttemptId,
                e.Timestamp
            }).ToList(),
            missingInfo,
            url = $"{baseUrl}/runs/{view.TicketId}/{view.RunId}",
            shortUrl = $"{baseUrl}/runs/{view.TicketId}",
            evidenceUrl = $"{baseUrl}/runs/{view.TicketId}/{view.RunId}/evidence",
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<object> CallAddEvidenceAsync(
        JsonElement args, JsonDataStore store, CaseSnapOptions options)
    {
        var requestId = RequireString(args, "requestId");
        var runId = RequireString(args, "runId");
        var caseId = RequireString(args, "caseId");
        var attemptId = RequireString(args, "attemptId");
        var kind = RequireString(args, "kind").ToLowerInvariant();
        var fileName = PathSafety.ValidateSafeFileName(RequireString(args, "fileName"));

        var contentBase64 = OptionalString(args, "contentBase64");
        var contentText = OptionalString(args, "contentText");
        if (contentBase64 is null && contentText is null)
        {
            throw new DomainValidationException("Either contentText or contentBase64 is required.");
        }

        var req = new AddEvidenceRequest(
            requestId,
            kind,
            fileName,
            OptionalString(args, "contentType"),
            contentBase64,
            contentText,
            OptionalBool(args, "isSensitive") ?? false);

        var res = await EvidenceService.Evidence(runId, caseId, attemptId, req, store, options);
        return new
        {
            res.ArtifactId,
            res.RunId,
            res.CaseId,
            res.AttemptId,
            res.Kind,
            res.FileName,
            res.SizeBytes,
            res.Sha256,
            res.IsSensitive,
            res.EvidenceState,
            res.ContentUrl,
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<object> CallGetEvidenceAsync(
        JsonElement args, JsonDataStore store, string baseUrl, string dataRoot)
    {
        var runId = RequireString(args, "runId");
        var caseFilter = OptionalString(args, "caseId");
        var attemptIdFilter = OptionalString(args, "attemptId");
        var attemptNumFilter = OptionalInt(args, "attempt");
        var artifactIdFilter = OptionalString(args, "artifactId");
        var kindFilter = OptionalString(args, "kind")?.ToLowerInvariant();

        if (kindFilter is not null && !McpCatalog.AllowedEvidenceKinds.Contains(kindFilter, StringComparer.Ordinal))
        {
            throw new DomainValidationException(
                $"Invalid kind '{kindFilter}'. Allowed values: {string.Join(", ", McpCatalog.AllowedEvidenceKinds)}.");
        }

        var view = await store.ReadAsync(s => EvidenceService.EvidenceView(PipelineService.Need(s, runId)));

        var filteredCases = new List<object>();
        var filteredArtifacts = new List<object>();

        foreach (var c in view.Cases)
        {
            if (caseFilter is not null && !string.Equals(c.CaseId, caseFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var matchingAttempts = new List<object>();
            foreach (var a in c.Attempts)
            {
                if (attemptIdFilter is not null && !string.Equals(a.AttemptId, attemptIdFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (attemptNumFilter is not null && a.AttemptNumber != attemptNumFilter.Value)
                {
                    continue;
                }

                var arts = a.Artifacts
                    .Where(z => artifactIdFilter is null || string.Equals(z.ArtifactId, artifactIdFilter, StringComparison.OrdinalIgnoreCase))
                    .Where(z => kindFilter is null || string.Equals(z.Kind, kindFilter, StringComparison.OrdinalIgnoreCase))
                    .Select(z => CompactArtifact(z, dataRoot))
                    .ToList();

                if ((artifactIdFilter is not null || kindFilter is not null) && arts.Count == 0)
                {
                    continue;
                }

                filteredArtifacts.AddRange(arts);
                matchingAttempts.Add(new
                {
                    a.AttemptId,
                    a.AttemptNumber,
                    a.Status,
                    a.Source,
                    a.EvidenceState,
                    summary = SanitizeText(a.Summary, dataRoot, 500),
                    expected = SanitizeText(a.Expected, dataRoot, 500),
                    actual = SanitizeText(a.Actual, dataRoot, 500),
                    failedStep = SanitizeText(a.FailedStep, dataRoot, 300),
                    diagnostics = SanitizeList(a.Diagnostics, dataRoot),
                    a.DurationMs,
                    a.CreatedAt,
                    a.CompletedAt,
                    artifacts = arts
                });
            }

            if ((attemptIdFilter is not null || attemptNumFilter is not null || artifactIdFilter is not null || kindFilter is not null) &&
                matchingAttempts.Count == 0)
            {
                continue;
            }

            filteredCases.Add(new
            {
                c.CaseId,
                c.Type,
                c.AcIds,
                title = SanitizeText(c.Title, dataRoot, 240),
                expected = SanitizeText(c.Expected, dataRoot, 400),
                c.Source,
                c.Status,
                c.EvidenceState,
                attempts = matchingAttempts
            });
        }

        return new
        {
            view.RunId,
            view.ProjectId,
            view.TicketId,
            view.Status,
            view.Verdict,
            view.EvidenceIncomplete,
            warning = SanitizeText(view.Warning, dataRoot, 300),
            view.DefaultCaseId,
            cases = filteredCases,
            artifacts = filteredArtifacts,
            evidenceUrl = $"{baseUrl}/runs/{view.TicketId}/{view.RunId}/evidence",
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static async Task<object> CallExportReportAsync(
        JsonElement args, JsonDataStore store, string baseUrl, string dataRoot)
    {
        if (TryGetPropertyIgnoreCase(args, "includeSensitive", out var incEl) &&
            (incEl.ValueKind == JsonValueKind.True ||
             (incEl.ValueKind == JsonValueKind.String && string.Equals(incEl.GetString(), "true", StringComparison.OrdinalIgnoreCase))))
        {
            throw new DomainValidationException(
                "includeSensitive is not allowed via MCP; sensitive artifacts can only be exported locally in the web UI.",
                400);
        }

        var runId = RequireString(args, "runId");
        var format = RequireString(args, "format").ToLowerInvariant();
        if (format is not ("html" or "zip"))
        {
            throw new DomainValidationException("format must be 'html' or 'zip'.");
        }

        var scope = (OptionalString(args, "scope") ?? "run").ToLowerInvariant();
        if (scope is not ("run" or "case" or "failed" or "filtered"))
        {
            throw new DomainValidationException("scope must be one of: run, case, failed, filtered.");
        }

        var caseIds = OptionalStringList(args, "caseIds");

        // Always force IncludeSensitive = false on MCP exports and omit LocalPath from response.
        var res = await EvidenceService.Export(
            runId,
            new ExportReportRequest(format, scope, caseIds, IncludeSensitive: false),
            store);

        return new
        {
            res.ExportId,
            res.RunId,
            res.TicketId,
            res.Format,
            res.Scope,
            res.FileCount,
            res.SizeBytes,
            res.Sha256,
            res.IsPartial,
            res.EvidenceIncomplete,
            warnings = SanitizeList(res.Warnings, dataRoot),
            res.DownloadUrl,
            url = $"{baseUrl}/runs/{res.TicketId}/{res.RunId}",
            uiResourceUri = McpCatalog.UiResourceUri
        };
    }

    private static void ValidateBrowserSteps(string caseId, List<BrowserStep>? steps, bool allowAllActions)
    {
        if (steps is null || steps.Count == 0)
        {
            return;
        }

        var allowed = allowAllActions ? McpCatalog.AllowedBrowserActions : McpCatalog.AllowedAssertionActions;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (string.IsNullOrWhiteSpace(step.Action) || !allowed.Contains(step.Action, StringComparer.OrdinalIgnoreCase))
            {
                throw new DomainValidationException(
                    $"Case '{caseId}' step {i + 1}: invalid action '{step.Action}'. Allowed: {string.Join(", ", allowed)}.");
            }

            if (!string.IsNullOrWhiteSpace(step.Locator))
            {
                var loc = step.Locator.Trim();
                var validPrefix = McpCatalog.AllowedLocatorPrefixes.Any(prefix =>
                    loc.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && loc.Length > prefix.Length);
                if (!validPrefix)
                {
                    throw new DomainValidationException(
                        $"Case '{caseId}' step {i + 1}: invalid locator '{loc}'. Use testid:xxx, label:xxx, role:button:Name, text:xxx, or css:xxx.");
                }
            }
        }
    }

    private static object CompactAttempt(TestAttempt a, string dataRoot) => new
    {
        a.AttemptId,
        a.AttemptNumber,
        a.Status,
        a.Source,
        summary = SanitizeText(a.Summary, dataRoot, 500),
        actual = SanitizeText(a.Actual, dataRoot, 500),
        failedStep = SanitizeText(a.FailedStep, dataRoot, 300),
        diagnostics = SanitizeList(a.Diagnostics, dataRoot),
        a.DurationMs,
        a.IsClosed,
        artifactCount = a.Artifacts.Count(z => !z.IsDeleted),
        a.CompletedAt
    };

    private static object CompactArtifact(EvidenceArtifactView z, string dataRoot) => new
    {
        z.ArtifactId,
        z.Kind,
        z.FileName,
        z.ContentType,
        z.SizeBytes,
        z.Sha256,
        z.IsSensitive,
        z.Redacted,
        z.IsDeleted,
        z.CreatedAt,
        z.DeletedAt,
        preview = z.IsDeleted
            ? "[DELETED]"
            : z.IsSensitive
                ? "[SENSITIVE ARTIFACT - VIEW LOCALLY]"
                : SanitizeText(z.Preview, dataRoot, 1000) ?? string.Empty,
        z.ContentUrl
    };

    internal static string? SanitizeText(string? text, string dataRoot, int maxLen)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var cleaned = StripDataRoot(text, dataRoot);
        var (redacted, _) = PathSafety.RedactSensitiveText(cleaned);
        return redacted.Length > maxLen ? string.Concat(redacted.AsSpan(0, maxLen), "...") : redacted;
    }

    private static List<string> SanitizeList(IEnumerable<string>? items, string dataRoot, int maxItems = 20, int maxLen = 500)
    {
        if (items is null)
        {
            return [];
        }

        return items
            .Take(maxItems)
            .Select(x => SanitizeText(x, dataRoot, maxLen) ?? string.Empty)
            .ToList();
    }

    private static string StripDataRoot(string input, string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            return input;
        }

        var normalized = dataRoot.TrimEnd('\\', '/');
        var result = input.Replace(normalized, "[DATA_ROOT]", StringComparison.OrdinalIgnoreCase);
        var forward = normalized.Replace('\\', '/');
        if (!string.Equals(forward, normalized, StringComparison.Ordinal))
        {
            result = result.Replace(forward, "[DATA_ROOT]", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    private static T DeserializeArgs<T>(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            throw new DomainValidationException("Tool arguments must be a JSON object.");
        }

        return args.Deserialize<T>(CamelJson)
            ?? throw new DomainValidationException("Invalid tool arguments.");
    }

    private static string RequireString(JsonElement obj, string name)
    {
        var value = OptionalString(obj, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainValidationException($"{name} is required.");
        }
        return value;
    }

    private static string? OptionalString(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            throw new DomainValidationException($"{name} must be a string.");
        }
        return el.GetString()?.Trim();
    }

    private static int? OptionalInt(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var val))
        {
            throw new DomainValidationException($"{name} must be an integer.");
        }
        return val;
    }

    private static bool? OptionalBool(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new DomainValidationException($"{name} must be a boolean.");
        }
        return el.GetBoolean();
    }

    private static JsonElement RequireArray(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            throw new DomainValidationException($"{name} must be an array.");
        }
        return el;
    }

    private static List<string>? OptionalStringList(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var el) || el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new DomainValidationException($"{name} must be an array of strings.");
        }

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            {
                throw new DomainValidationException($"{name} must contain non-empty strings.");
            }
            list.Add(item.GetString()!.Trim());
        }
        return list;
    }

    private static bool HasPropertyIgnoreCase(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out _);

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static object? CloneId(JsonElement idEl) => idEl.ValueKind switch
    {
        JsonValueKind.String => idEl.GetString(),
        JsonValueKind.Number when idEl.TryGetInt64(out var l) => l,
        JsonValueKind.Number => idEl.GetDouble(),
        JsonValueKind.Null => null,
        _ => idEl.Clone()
    };

    private static object RpcOk(object? id, object result) => new
    {
        jsonrpc = "2.0",
        id,
        result
    };

    private static object RpcError(object? id, int code, string message) => new
    {
        jsonrpc = "2.0",
        id,
        error = new { code, message }
    };

    private static object ToolError(object? id, string message, int statusCode) => RpcOk(id, new
    {
        isError = true,
        content = new[] { new { type = "text", text = message } },
        structuredContent = new { error = message, statusCode }
    });
}
