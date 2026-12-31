namespace CaseSnap.Server.Services;

internal static class McpCatalog
{
    public const string UiResourceUri = "ui://casesnap-mcp/run.html";
    public const string UiMimeType = "text/html;profile=mcp-app";
    public const string DefaultProtocolVersion = "2025-03-26";

    public static readonly IReadOnlySet<string> SupportedProtocolVersions = new HashSet<string>(StringComparer.Ordinal)
    {
        "2025-06-18",
        "2025-03-26",
        "2024-11-05"
    };

    public static readonly string[] AllowedBrowserActions =
    [
        "open",
        "fill",
        "click",
        "select",
        "press",
        "url",
        "text",
        "visible",
        "hidden",
        "count",
        "enabled",
        "disabled",
        "checked"
    ];

    public static readonly string[] AllowedAssertionActions =
    [
        "url",
        "text",
        "visible",
        "hidden",
        "count",
        "enabled",
        "disabled",
        "checked"
    ];

    public static readonly string[] AllowedLocatorPrefixes =
    [
        "testid:",
        "label:",
        "role:",
        "text:",
        "css:"
    ];

    public static readonly string[] AllowedUnitEvidenceKinds =
    [
        "log",
        "report",
        "diagnostics",
        "note"
    ];

    public static readonly string[] AllowedEvidenceKinds =
    [
        "log",
        "report",
        "diagnostics",
        "note",
        "screenshot",
        "trace",
        "video"
    ];

    public static readonly string[] AllowedUnitStatuses =
    [
        "Running",
        "Passed",
        "Failed",
        "Blocked",
        "Cancelled"
    ];

    public static readonly IReadOnlySet<string> UiLinkedToolNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "create_run",
        "register_tests",
        "run_browser_test",
        "update_result",
        "update_coverage",
        "get_run",
        "add_evidence",
        "get_evidence",
        "export_report"
    };

    private static readonly Dictionary<string, object> UiMeta = new()
    {
        ["ui"] = new Dictionary<string, object> { ["resourceUri"] = UiResourceUri },
        ["ui/resourceUri"] = UiResourceUri
    };

    private static readonly Dictionary<string, object> ResourceUiMeta = new()
    {
        ["ui"] = new Dictionary<string, object>
        {
            ["prefersBorder"] = true,
            ["csp"] = new Dictionary<string, object>
            {
                ["connectDomains"] = Array.Empty<string>(),
                ["resourceDomains"] = Array.Empty<string>()
            }
        }
    };

    public static readonly object[] Tools = BuildTools();
    public static readonly object[] Resources = BuildResources();
    public static readonly string EmbeddedRunHtml = BuildEmbeddedRunHtml();

    public static Dictionary<string, object> GetToolUiMeta() => UiMeta;
    public static Dictionary<string, object> GetResourceUiMeta() => ResourceUiMeta;

    private static object[] BuildResources() =>
    [
        new Dictionary<string, object>
        {
            ["uri"] = UiResourceUri,
            ["name"] = "CaseSnap Pipeline & Evidence",
            ["title"] = "CaseSnap Pipeline & Evidence",
            ["description"] = "Embedded CaseSnap Pipeline and Evidence view showing live run progress, cases, attempts, and redacted artifacts.",
            ["mimeType"] = UiMimeType,
            ["_meta"] = ResourceUiMeta
        }
    ];

    private static Dictionary<string, object> CoverageSchema()
    {
        static Dictionary<string, object> Schema(object properties, params string[] required) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required
        };
        var str = new { type = "string", minLength = 1, maxLength = 128 };
        var path = new { type = "string", maxLength = 512, description = "Relative path or artifact ID only." };
        var count = new { type = "integer", minimum = 0 };
        var metric = Schema(new { covered = count, total = count }, "covered", "total");
        var line = new { type = new[] { "integer", "null" }, minimum = 1 };
        var entry = Schema(new
        {
            oldLine = line, newLine = line,
            kind = new { type = "string", @enum = new[] { "added", "removed", "context" } },
            text = new { type = "string", maxLength = 1024 },
            covered = new { type = new[] { "boolean", "null" }, description = "True for a measured hit, false for a miss, null for unmeasured or removed lines." },
            testIds = new { type = "array", items = str, maxItems = 64, description = "Only case or external test IDs proven by per-test instrumentation. Omit when unavailable." }
        }, "kind", "text");
        var file = Schema(new
        {
            path, lines = metric, branches = metric, functions = metric,
            uncoveredLines = new { type = "array", items = new { type = "integer", minimum = 1 }, uniqueItems = true },
            diff = new { type = "array", items = entry, maxItems = 1000 }
        }, "path", "lines");
        return Schema(new
        {
            requestId = str, runId = str, projectId = str, revision = str, baseRevision = str, sourceTool = str,
            measurementScope = new { type = "string", @enum = new[] { "project", "changed_files", "changed_lines" } },
            coveragePreference = new { type = "string", @enum = new[] { "ask", "isolated", "dependency", "skip" } },
            lines = metric, branches = metric, functions = metric,
            files = new { type = "array", items = file, maxItems = 500 },
            measuredAt = new { type = "string", format = "date-time" }, reportArtifactRef = path
        }, "requestId", "runId", "projectId");
    }

    private static object[] BuildTools()
    {
        const string safeIdDesc = "Safe identifier matching ^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$ (no slashes or '..').";
        const string locatorDesc = "Structured locator syntax: testid:<id>, label:<text>, role:<ariaRole>:<Name> (e.g. role:button:Sign In), text:<text>, or css:<selector>.";

        object BrowserStepSchema(string[] actions, string desc) => new Dictionary<string, object>
        {
            ["type"] = "object",
            ["description"] = desc,
            ["additionalProperties"] = false,
            ["required"] = new[] { "action" },
            ["properties"] = new Dictionary<string, object>
            {
                ["action"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["enum"] = actions,
                    ["description"] = "Structured browser action or assertion."
                },
                ["locator"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["description"] = locatorDesc
                },
                ["value"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["description"] = "Value to fill/select, key to press, or expected URL/text substring."
                },
                ["pageId"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["description"] = "Registered pageId to open (for action='open')."
                },
                ["role"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["description"] = "Optional role/profile context override for this step."
                },
                ["secretRef"] = new Dictionary<string, object>
                {
                    ["type"] = "string",
                    ["description"] = "For fill, use usernameRef/passwordRef from search_context or a named local secret. Never pass raw passwords."
                },
                ["count"] = new Dictionary<string, object>
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Expected matched element count for action='count'."
                }
            }
        };

        object Tool(string name, string description, Dictionary<string, object> inputSchema, bool linkUi = false)
        {
            var dict = new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = inputSchema
            };
            if (linkUi)
            {
                dict["_meta"] = UiMeta;
            }
            return dict;
        }

        return
        [
            Tool(
                "register_pages",
                "Register allowed pages for a project and environment. Saves by pageId without crawling outside allowed origins.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "projectId", "environment", "pages" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional idempotency key." },
                        ["projectId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Project identifier. {safeIdDesc}" },
                        ["environment"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Absolute http/https base origin or URL (e.g. http://localhost:5173)." },
                        ["pages"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["minItems"] = 1,
                            ["description"] = "Pages to register within allowed origins.",
                            ["items"] = new Dictionary<string, object>
                            {
                                ["type"] = "object",
                                ["required"] = new[] { "pageId", "url" },
                                ["properties"] = new Dictionary<string, object>
                                {
                                    ["pageId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Page identifier. {safeIdDesc}" },
                                    ["url"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Absolute http/https URL belonging to an allowed project origin." },
                                    ["description"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Human description of the page." },
                                    ["note"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional testing notes or caveats." },
                                    ["role"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Role/persona for this page (default: 'default')." },
                                    ["profileName"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Named local auth profile reference; never pass raw credentials." },
                                    ["readyCondition"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Optional ready selector. {locatorDesc}" }
                                }
                            }
                        }
                    }
                }),

            Tool(
                "sync_pages",
                "Queue a DOM sync job for registered pages of a project. Returns jobId immediately; poll progress with get_run(jobId).",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "projectId" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["projectId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Project identifier. {safeIdDesc}" },
                        ["pageIds"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["description"] = "Optional subset of pageIds to sync. Omit to sync all registered pages."
                        }
                    }
                }),

            Tool(
                "search_context",
                "Call with {} first for the selected project, URLs and login accounts. Pass url and role to scope credentials. Tell the user about missing credentials before login. With query, search pages, DOM and historical cases.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["projectId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Defaults to the selected desktop project. {safeIdDesc}" },
                        ["url"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Target URL for account lookup. Defaults to the selected project URL." },
                        ["query"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Acceptance criterion text or natural-language search query." },
                        ["role"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional role filter (e.g. guest, admin)." },
                        ["topK"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 20, ["default"] = 5, ["description"] = "Maximum matches per category (1-20)." }
                    }
                }),

            Tool(
                "create_run",
                "Create a new test run for a ticket and acceptance criteria. Returns runId, status, and local Pipeline/Evidence view URLs.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "requestId", "projectId", "ticketId", "title", "environment" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Required idempotency key. Replaying with same payload returns original run; different payload fails with 409." },
                        ["projectId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Project identifier. {safeIdDesc}" },
                        ["ticketId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Ticket key (e.g. AUTH-123). {safeIdDesc}" },
                        ["title"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Ticket or run title." },
                        ["environment"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Target environment base URL." },
                        ["revision"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional git SHA or build version." },
                        ["acceptanceCriteria"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["description"] = "Ticket acceptance criteria tracked by this run.",
                            ["items"] = new Dictionary<string, object>
                            {
                                ["type"] = "object",
                                ["required"] = new[] { "id", "description" },
                                ["properties"] = new Dictionary<string, object>
                                {
                                    ["id"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "AC identifier (e.g. AC-01)." },
                                    ["description"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Acceptance criterion requirement." }
                                }
                            }
                        }
                    }
                },
                linkUi: true),

            Tool(
                "register_tests",
                "Validate and lock the browser and unit test plan for a run. Reports uncovered ACs; does not execute tests.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "requestId", "runId", "cases" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Required idempotency key." },
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["contextVersion"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional context version from sync_pages or search_context." },
                        ["cases"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["minItems"] = 1,
                            ["description"] = "Complete list of browser and unit test cases to lock into the run plan.",
                            ["items"] = new Dictionary<string, object>
                            {
                                ["type"] = "object",
                                ["additionalProperties"] = false,
                                ["required"] = new[] { "caseId", "type", "title", "expected" },
                                ["properties"] = new Dictionary<string, object>
                                {
                                    ["caseId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Unique case identifier (e.g. U01, E01). {safeIdDesc}" },
                                    ["type"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "browser", "unit" }, ["description"] = "Case owner: 'browser' (Playwright) or 'unit' (agent-reported)." },
                                    ["acIds"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = new Dictionary<string, object> { ["type"] = "string" }, ["description"] = "Linked acceptance criterion IDs." },
                                    ["title"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Concise case title." },
                                    ["expected"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Expected behavior derived from ticket AC." },
                                    ["preconditions"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional preconditions or fixture requirements." },
                                    ["input"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional test input summary (no raw secrets)." },
                                    ["expectedSource"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Source of expected outcome (default: 'Ticket AC')." },
                                    ["pageId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Registered pageId for browser cases." },
                                    ["role"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Role/profile for browser cases (default: 'default')." },
                                    ["steps"] = new Dictionary<string, object>
                                    {
                                        ["type"] = "array",
                                        ["description"] = "Structured browser interaction steps.",
                                        ["items"] = BrowserStepSchema(AllowedBrowserActions, "Browser step with action and structured locator.")
                                    },
                                    ["assertions"] = new Dictionary<string, object>
                                    {
                                        ["type"] = "array",
                                        ["description"] = "Structured browser assertions.",
                                        ["items"] = BrowserStepSchema(AllowedAssertionActions, "Browser assertion step with action and structured locator.")
                                    },
                                    ["externalTestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "External unit test identifier (e.g. AuthTests.LocksAtFive)." },
                                    ["required"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = true, ["description"] = "Whether this case is required for a Passed verdict." }
                                }
                            }
                        }
                    }
                },
                linkUi: true),

            Tool(
                "run_browser_test",
                "Queue registered browser cases for serial Playwright execution. Returns attempt IDs immediately without waiting for completion.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "requestId", "runId" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Required idempotency key." },
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["caseId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Single registered browser caseId to queue." },
                        ["caseIds"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["description"] = "List of registered browser caseIds to queue. Omit both caseId and caseIds to queue all browser cases."
                        }
                    }
                },
                linkUi: true),

            Tool(
                "update_result",
                "Report agent-owned unit test status and summary for a specific attemptId. Cannot overwrite browser/Playwright results.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "requestId", "runId", "caseId", "attemptId", "status", "summary" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Required idempotency key." },
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["caseId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Registered unit caseId." },
                        ["attemptId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Exact attemptId to update." },
                        ["status"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = AllowedUnitStatuses, ["description"] = "Unit attempt status." },
                        ["summary"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Concise result summary (secrets are redacted)." },
                        ["durationMs"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["description"] = "Execution duration in milliseconds." },
                        ["actual"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Observed actual outcome on failure." },
                        ["failedStep"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Failing test assertion or step description." },
                        ["diagnostics"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["description"] = "Redacted diagnostic lines."
                        },
                        ["createNewAttempt"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Set true to open a new retry attempt for a closed unit case." }
                    }
                },
                linkUi: true),

            Tool("update_coverage",
                "Save project coverage preference or submit measured coverage for the exact run revision. For changed_lines, compare git diff $(git merge-base main HEAD)..HEAD and send every executable changed row with measured test IDs only. Send small, sanitized hunks with relative paths. Never estimate coverage. Omit measurement fields for preference-only changes.",
                CoverageSchema(), linkUi: true),
            Tool(
                "get_run",
                "Inspect compact redacted run status, progress, cases, and delta events (by runId + optional afterSeq), or sync job status (by jobId). Provide either runId or jobId.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Run identifier to inspect (mutually exclusive with jobId). {safeIdDesc}" },
                        ["jobId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Sync job identifier from sync_pages (mutually exclusive with runId). {safeIdDesc}" },
                        ["afterSeq"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 0, ["description"] = "When querying runId, return only events with seq > afterSeq." }
                    }
                },
                linkUi: true),

            Tool(
                "add_evidence",
                "Attach a size-checked artifact (log, report, diagnostics, etc.) to a specific run case attempt.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "requestId", "runId", "caseId", "attemptId", "kind", "fileName" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["requestId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Required idempotency key." },
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["caseId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Target caseId." },
                        ["attemptId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Target attemptId." },
                        ["kind"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = AllowedUnitEvidenceKinds, ["description"] = "Unit evidence artifact kind (log, report, diagnostics, note). Browser artifacts are captured only by casesnap-mcp." },
                        ["fileName"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Safe filename only (no directory separators or '..')." },
                        ["contentType"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "MIME type (e.g. text/plain, application/json, application/xml)." },
                        ["contentText"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Plain UTF-8 artifact text (provide either contentText or contentBase64)." },
                        ["contentBase64"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Base64-encoded artifact bytes (provide either contentText or contentBase64)." },
                        ["isSensitive"] = new Dictionary<string, object> { ["type"] = "boolean", ["default"] = false, ["description"] = "Marks artifact as sensitive so MCP previews and MCP exports exclude raw content." }
                    }
                },
                linkUi: true),

            Tool(
                "get_evidence",
                "List redacted evidence metadata and safe previews for a run, optionally filtered by caseId, attemptId, attempt number, artifactId, or kind.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["required"] = new[] { "runId" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["caseId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional filter by caseId." },
                        ["attemptId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional filter by attemptId." },
                        ["attempt"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["description"] = "Optional filter by 1-based attempt number." },
                        ["artifactId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Optional filter by specific artifactId." },
                        ["kind"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = AllowedEvidenceKinds, ["description"] = "Optional filter by artifact kind." }
                    }
                },
                linkUi: true),

            Tool(
                "export_report",
                "Export a redacted offline HTML or ZIP report snapshot for a run. Always excludes sensitive artifacts and never exposes filesystem paths.",
                new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["required"] = new[] { "runId", "format" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["runId"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = $"Target runId. {safeIdDesc}" },
                        ["format"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "html", "zip" }, ["description"] = "Export format." },
                        ["scope"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "run", "case", "failed", "filtered" }, ["default"] = "run", ["description"] = "Export scope." },
                        ["caseIds"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["items"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["description"] = "Optional caseIds when scope is 'case' or 'filtered'."
                        }
                    }
                },
                linkUi: true)
        ];
    }

    private static string BuildEmbeddedRunHtml() => """
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline';">
  <title>CaseSnap — Pipeline &amp; Evidence</title>
  <style>
    :root { color-scheme: light dark; font-family: system-ui, -apple-system, sans-serif; }
    body { margin: 0; padding: 12px; background: #0f172a; color: #e2e8f0; font-size: 13px; }
    header { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px; border-bottom: 1px solid #334155; padding-bottom: 10px; margin-bottom: 12px; }
    .title { font-weight: 700; font-size: 15px; }
    .meta { color: #94a3b8; font-size: 12px; }
    .tabs { display: flex; gap: 6px; }
    button { background: #1e293b; color: #e2e8f0; border: 1px solid #334155; border-radius: 6px; padding: 5px 10px; cursor: pointer; font-size: 12px; }
    button.active { background: #4f46e5; border-color: #6366f1; color: #fff; }
    .badge { display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 11px; font-weight: 600; background: #334155; }
    .badge.Passed { background: #14532d; color: #bbf7d0; }
    .badge.Failed { background: #7f1d1d; color: #fecaca; }
    .badge.Blocked { background: #78350f; color: #fde68a; }
    .card { background: #1e293b; border: 1px solid #334155; border-radius: 8px; padding: 10px; margin-bottom: 10px; }
    table { width: 100%; border-collapse: collapse; }
    th, td { text-align: left; padding: 6px 8px; border-bottom: 1px solid #334155; vertical-align: top; }
    th { color: #94a3b8; font-weight: 600; font-size: 11px; text-transform: uppercase; }
    pre { white-space: pre-wrap; word-break: break-word; background: #0b1220; padding: 8px; border-radius: 6px; margin: 6px 0 0; font-size: 11px; max-height: 220px; overflow: auto; }
    a { color: #38bdf8; }
    .hidden { display: none; }
    .warn { background: #78350f; color: #fef3c7; padding: 6px 10px; border-radius: 6px; margin-bottom: 10px; }
  </style>
</head>
<body>
  <header>
    <div>
      <div class="title" id="hdr-title">CaseSnap Run</div>
      <div class="meta" id="hdr-meta">Waiting for run payload...</div>
    </div>
    <div class="tabs">
      <button id="tab-pipeline" class="active" type="button">Pipeline</button>
      <button id="tab-evidence" type="button">Evidence</button>
      <a id="open-local" href="#" target="_blank" rel="noopener noreferrer" class="hidden">Open local web</a>
    </div>
  </header>

  <div id="warn-incomplete" class="warn hidden">Evidence incomplete: one or more files were deleted; case history is preserved.</div>

  <section id="view-pipeline">
    <div class="card" id="summary-card">No run loaded yet.</div>
    <div class="card">
      <table>
        <thead><tr><th>Case</th><th>Type</th><th>AC</th><th>Status</th><th>Summary</th></tr></thead>
        <tbody id="cases-body"></tbody>
      </table>
    </div>
  </section>

  <section id="view-evidence" class="hidden">
    <div class="card" id="evidence-body">Select Evidence to inspect redacted artifacts.</div>
  </section>

  <script>
    (() => {
      const state = { runId: null, seq: 0, view: 'pipeline', run: null, evidence: null, pollTimer: null, rpcId: 1, pending: new Map() };
      const terminalStatuses = new Set(['Completed', 'Cancelled', 'Interrupted']);
      const $ = (id) => document.getElementById(id);

      function clear(el) { while (el.firstChild) el.removeChild(el.firstChild); }
      function el(tag, text, cls) {
        const node = document.createElement(tag);
        if (cls) node.className = cls;
        if (text !== undefined && text !== null) node.textContent = String(text);
        return node;
      }

      function setView(v) {
        state.view = v;
        $('tab-pipeline').classList.toggle('active', v === 'pipeline');
        $('tab-evidence').classList.toggle('active', v === 'evidence');
        $('view-pipeline').classList.toggle('hidden', v !== 'pipeline');
        $('view-evidence').classList.toggle('hidden', v !== 'evidence');
        if (v === 'evidence' && state.runId) {
          callTool('get_evidence', { runId: state.runId }).then(applyEvidence).catch(() => {});
        }
      }

      $('tab-pipeline').addEventListener('click', () => setView('pipeline'));
      $('tab-evidence').addEventListener('click', () => setView('evidence'));

      function callTool(name, args) {
        const id = state.rpcId++;
        return new Promise((resolve, reject) => {
          state.pending.set(id, { resolve, reject });
          window.parent.postMessage({ jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: args } }, '*');
          setTimeout(() => {
            if (state.pending.has(id)) { state.pending.delete(id); reject(new Error('timeout')); }
          }, 8000);
        });
      }

      function renderRun(data) {
        if (!data || !data.runId) return;
        state.run = data;
        state.runId = data.runId;
        if (typeof data.seq === 'number') state.seq = Math.max(state.seq, data.seq);

        $('hdr-title').textContent = (data.ticketId ? data.ticketId + ' · ' : '') + data.runId + (data.title ? ' — ' + data.title : '');
        $('hdr-meta').textContent = [data.status, data.verdict, data.environment, data.revision].filter(Boolean).join(' · ');

        const link = $('open-local');
        if (data.url && /^https?:\/\/(127\.0\.0\.1|localhost)(:\d+)?\//i.test(data.url)) {
          link.href = data.url;
          link.classList.remove('hidden');
        }
        $('warn-incomplete').classList.toggle('hidden', !data.evidenceIncomplete);

        const summary = $('summary-card');
        clear(summary);
        const p = data.progress;
        if (p) {
          summary.appendChild(el('span', `${p.completedCases}/${p.totalCases} completed · ${p.passedCases} passed · ${p.failedCases} failed · ${p.blockedCases} blocked · AC ${p.acPassed}/${p.acTotal}`));
        } else {
          summary.appendChild(el('span', `Status: ${data.status || 'Unknown'} · Verdict: ${data.verdict || 'Pending'}`));
        }

        const tbody = $('cases-body');
        clear(tbody);
        for (const c of (data.cases || [])) {
          const tr = document.createElement('tr');
          const caseBtn = el('button', c.caseId, '');
          caseBtn.type = 'button';
          caseBtn.addEventListener('click', () => {
            setView('evidence');
            callTool('get_evidence', { runId: state.runId, caseId: c.caseId }).then(applyEvidence).catch(() => {});
          });
          const tdId = document.createElement('td');
          tdId.appendChild(caseBtn);
          tr.appendChild(tdId);
          tr.appendChild(el('td', c.type || ''));
          tr.appendChild(el('td', (c.acIds || []).join(', ')));
          const tdStatus = document.createElement('td');
          tdStatus.appendChild(el('span', c.status || 'Pending', 'badge ' + (c.status || '')));
          tr.appendChild(tdStatus);
          const latest = c.latestAttempt || (c.attempts && c.attempts[c.attempts.length - 1]);
          tr.appendChild(el('td', (latest && latest.summary) || c.title || ''));
          tbody.appendChild(tr);
        }

        if (terminalStatuses.has(data.status)) {
          stopPolling();
        } else {
          startPolling();
        }
      }

      function applyEvidence(res) {
        const data = res && res.structuredContent ? res.structuredContent : res;
        if (!data) return;
        state.evidence = data;
        const host = $('evidence-body');
        clear(host);
        const artifacts = data.artifacts || [];
        if (artifacts.length === 0) {
          host.appendChild(el('div', 'No artifacts available for the selected filter.'));
          return;
        }
        for (const a of artifacts) {
          const item = el('div', null, 'card');
          item.appendChild(el('div', `${a.kind} · ${a.fileName} (${a.sizeBytes} bytes)${a.isSensitive ? ' [Sensitive]' : ''}${a.isDeleted ? ' [Deleted]' : ''}`));
          if (a.preview) item.appendChild(el('pre', a.preview));
          host.appendChild(item);
        }
      }

      function pollOnce() {
        if (!state.runId || document.hidden) return;
        callTool('get_run', { runId: state.runId, afterSeq: state.seq })
          .then((res) => renderRun(res && res.structuredContent ? res.structuredContent : res))
          .catch(() => {});
      }

      function startPolling() {
        if (state.pollTimer) return;
        state.pollTimer = setInterval(pollOnce, 2000);
      }

      function stopPolling() {
        if (state.pollTimer) { clearInterval(state.pollTimer); state.pollTimer = null; }
      }

      window.addEventListener('message', (event) => {
        const msg = event.data;
        if (!msg || typeof msg !== 'object') return;
        if (msg.id && state.pending.has(msg.id)) {
          const p = state.pending.get(msg.id);
          state.pending.delete(msg.id);
          if (msg.error) p.reject(msg.error); else p.resolve(msg.result);
          return;
        }
        if (msg.method === 'ui/notifications/tool-result' && msg.params) {
          const sc = msg.params.structuredContent || msg.params;
          if (sc && sc.artifacts && !sc.cases) applyEvidence(sc);
          else if (sc && sc.runId) renderRun(sc);
        }
      });

      window.parent.postMessage({
        jsonrpc: '2.0',
        id: state.rpcId++,
        method: 'ui/initialize',
        params: { appInfo: { name: 'casesnap-mcp-ui', version: '1.0.0' }, appCapabilities: {} }
      }, '*');
    })();
  </script>
</body>
</html>
""";
}
