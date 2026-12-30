using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class McpJsonRpcTests : IDisposable
{
    private readonly CaseSnapApiFactory _factory = new();
    private readonly HttpClient _client;

    private static readonly string[] ExpectedTools =
    [
        "register_pages",
        "sync_pages",
        "search_context",
        "create_run",
        "register_tests",
        "run_browser_test",
        "update_result",
        "update_coverage",
        "get_run",
        "add_evidence",
        "get_evidence",
        "export_report"
    ];

    private static readonly string[] ExpectedBrowserActions =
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

    private static readonly string[] UiLinkedTools =
    [
        "create_run",
        "register_tests",
        "run_browser_test",
        "update_result",
        "update_coverage",
        "get_run",
        "add_evidence",
        "get_evidence",
        "export_report"
    ];

    public McpJsonRpcTests()
    {
        _client = _factory.CreateClient();
    }

    private async Task<(HttpResponseMessage Response, JsonDocument? Body)> SendRpcRawAsync(
        string json,
        Dictionary<string, string>? headers = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (headers is not null)
        {
            foreach (var (k, v) in headers)
            {
                req.Headers.TryAddWithoutValidation(k, v);
            }
        }

        var response = await _client.SendAsync(req);
        var text = await response.Content.ReadAsStringAsync();
        var body = string.IsNullOrWhiteSpace(text) ? null : JsonDocument.Parse(text);
        return (response, body);
    }

    private async Task<JsonDocument> PostRpcAsync(object payload, Dictionary<string, string>? headers = null)
    {
        var (response, body) = await SendRpcRawAsync(JsonSerializer.Serialize(payload), headers);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(body);
        return body!;
    }

    [Fact]
    public async Task McpInitialize_NegotiatesProtocolVersionReturnsCapabilitiesHeadersAndSession()
    {
        var (resp, doc) = await SendRpcRawAsync(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2025-06-18",
                capabilities = new { },
                clientInfo = new { name = "test-client", version = "1.0.0" }
            }
        }));

        using (doc)
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.NotNull(doc);
            Assert.Equal("2.0", doc!.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("id").GetInt32());

            var result = doc.RootElement.GetProperty("result");
            Assert.Equal("2025-06-18", result.GetProperty("protocolVersion").GetString());
            var serverInfo = result.GetProperty("serverInfo");
            var serverVersion = typeof(Options.CaseSnapOptions).Assembly.GetName().Version!.ToString(3);
            Assert.Equal("casesnap-mcp", serverInfo.GetProperty("name").GetString());
            Assert.Equal(serverVersion, serverInfo.GetProperty("version").GetString());
            var caps = result.GetProperty("capabilities");
            Assert.True(caps.TryGetProperty("tools", out _));
            Assert.True(caps.TryGetProperty("resources", out _));

            Assert.True(resp.Headers.TryGetValues("MCP-Protocol-Version", out var protoVals));
            Assert.Equal("2025-06-18", protoVals.Single());
            Assert.True(resp.Headers.TryGetValues("Mcp-Session-Id", out var sessionVals));
            Assert.False(string.IsNullOrWhiteSpace(sessionVals.Single()));
        }

        using var fallbackDoc = await PostRpcAsync(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "initialize",
            @params = new
            {
                protocolVersion = "2099-01-01",
                capabilities = new { },
                clientInfo = new { name = "future-client", version = "9.0.0" }
            }
        });
        Assert.Equal("2025-03-26", fallbackDoc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task McpStreamableHttp_HandlesNotificationsPingVersionValidationErrorsAndStatelessSession()
    {
        // Notifications (no id) return 202 Accepted with empty body
        var (notifResp, notifDoc) = await SendRpcRawAsync(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "notifications/initialized"
        }));
        Assert.Equal(HttpStatusCode.Accepted, notifResp.StatusCode);
        Assert.Null(notifDoc);

        var (cancelNotifResp, cancelNotifDoc) = await SendRpcRawAsync(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "notifications/cancelled",
            @params = new { requestId = 99, reason = "user cancelled" }
        }));
        Assert.Equal(HttpStatusCode.Accepted, cancelNotifResp.StatusCode);
        Assert.Null(cancelNotifDoc);

        // Ping returns empty result object
        using var pingDoc = await PostRpcAsync(new { jsonrpc = "2.0", id = "p1", method = "ping" });
        Assert.Equal(JsonValueKind.Object, pingDoc.RootElement.GetProperty("result").ValueKind);

        // Stateless session: works with or without Mcp-Session-Id, echoes safe session header
        var (echoResp, echoDoc) = await SendRpcRawAsync(
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 3, method = "ping" }),
            new Dictionary<string, string> { ["Mcp-Session-Id"] = "sess-stateless-123" });
        using (echoDoc)
        {
            Assert.Equal(HttpStatusCode.OK, echoResp.StatusCode);
            Assert.True(echoResp.Headers.TryGetValues("Mcp-Session-Id", out var echoed));
            Assert.Equal("sess-stateless-123", echoed.Single());
        }

        // Unsupported MCP-Protocol-Version header rejected with 400 + -32600
        var (badVerResp, badVerDoc) = await SendRpcRawAsync(
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method = "tools/list" }),
            new Dictionary<string, string> { ["MCP-Protocol-Version"] = "1999-01-01" });
        using (badVerDoc)
        {
            Assert.Equal(HttpStatusCode.BadRequest, badVerResp.StatusCode);
            Assert.Equal(-32600, badVerDoc!.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // Malformed JSON -> 400 + -32700 Parse error
        var (parseResp, parseDoc) = await SendRpcRawAsync("{not valid json");
        using (parseDoc)
        {
            Assert.Equal(HttpStatusCode.BadRequest, parseResp.StatusCode);
            Assert.Equal(-32700, parseDoc!.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // Invalid JSON-RPC version -> 400 + -32600 Invalid Request
        var (invResp, invDoc) = await SendRpcRawAsync(JsonSerializer.Serialize(new { jsonrpc = "1.0", id = 5, method = "ping" }));
        using (invDoc)
        {
            Assert.Equal(HttpStatusCode.BadRequest, invResp.StatusCode);
            Assert.Equal(-32600, invDoc!.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // Missing params.name in tools/call -> -32602 Invalid params
        using var badCallDoc = await PostRpcAsync(new { jsonrpc = "2.0", id = 6, method = "tools/call", @params = new { } });
        Assert.Equal(-32602, badCallDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());

        // Unknown JSON-RPC method -> -32601
        using var unknownDoc = await PostRpcAsync(new { jsonrpc = "2.0", id = 7, method = "does/not/exist" });
        Assert.Equal(-32601, unknownDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());

        // DELETE /mcp stateless close -> 204; GET /mcp -> 405
        var deleteResp = await _client.DeleteAsync("/mcp");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var getResp = await _client.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, getResp.StatusCode);
    }

    [Fact]
    public async Task McpToolsList_ExposesTwelveDiscoverableSchemasWithBrowserStepsLocatorsAndUiMetadata()
    {
        using var doc = await PostRpcAsync(new
        {
            jsonrpc = "2.0",
            id = 10,
            method = "tools/list",
            @params = new { }
        });

        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(12, tools.GetArrayLength());

        var byName = tools.EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        Assert.Equal(ExpectedTools.OrderBy(x => x), byName.Keys.OrderBy(x => x));
        var coverage = byName["update_coverage"].GetProperty("inputSchema").GetProperty("properties");
        Assert.True(coverage.GetProperty("files").GetProperty("items").GetProperty("properties")
            .GetProperty("diff").GetProperty("items").GetProperty("properties").TryGetProperty("testIds", out _));

        foreach (var (name, tool) in byName)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()));
            var schema = tool.GetProperty("inputSchema");
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.True(schema.GetProperty("properties").EnumerateObject().Any(), $"{name} must declare inputSchema properties");
        }

        // register_tests: required IDs, BrowserStep actions + locator syntax, NO simulation props
        var regTestsSchema = byName["register_tests"].GetProperty("inputSchema");
        var regRequired = regTestsSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToHashSet();
        Assert.Contains("requestId", regRequired);
        Assert.Contains("runId", regRequired);
        Assert.Contains("cases", regRequired);

        var caseProps = regTestsSchema.GetProperty("properties").GetProperty("cases").GetProperty("items").GetProperty("properties");
        Assert.False(caseProps.TryGetProperty("simulateOutcome", out _));
        Assert.False(caseProps.TryGetProperty("simulateActual", out _));

        var stepProps = caseProps.GetProperty("steps").GetProperty("items").GetProperty("properties");
        var actionsEnum = stepProps.GetProperty("action").GetProperty("enum").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
        foreach (var action in ExpectedBrowserActions)
        {
            Assert.Contains(action, actionsEnum);
        }

        var locatorDesc = stepProps.GetProperty("locator").GetProperty("description").GetString()!;
        Assert.Contains("testid:", locatorDesc);
        Assert.Contains("label:", locatorDesc);
        Assert.Contains("role:", locatorDesc);
        Assert.Contains("text:", locatorDesc);
        Assert.Contains("css:", locatorDesc);

        Assert.True(caseProps.GetProperty("assertions").GetProperty("items").GetProperty("properties").TryGetProperty("action", out _));

        // export_report: NO includeSensitive property
        var exportProps = byName["export_report"].GetProperty("inputSchema").GetProperty("properties");
        Assert.False(exportProps.TryGetProperty("includeSensitive", out _));
        var exportReq = byName["export_report"].GetProperty("inputSchema").GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToHashSet();
        Assert.Contains("runId", exportReq);
        Assert.Contains("format", exportReq);

        // get_run supports runId, jobId, afterSeq
        var getRunProps = byName["get_run"].GetProperty("inputSchema").GetProperty("properties");
        Assert.True(getRunProps.TryGetProperty("runId", out _));
        Assert.True(getRunProps.TryGetProperty("jobId", out _));
        Assert.True(getRunProps.TryGetProperty("afterSeq", out _));

        // get_evidence supports filters
        var getEvProps = byName["get_evidence"].GetProperty("inputSchema").GetProperty("properties");
        Assert.True(getEvProps.TryGetProperty("runId", out _));
        Assert.True(getEvProps.TryGetProperty("caseId", out _));
        Assert.True(getEvProps.TryGetProperty("attemptId", out _));
        Assert.True(getEvProps.TryGetProperty("artifactId", out _));
        Assert.True(getEvProps.TryGetProperty("kind", out _));

        // MCP Apps metadata linking ui://casesnap-mcp/run.html
        foreach (var uiTool in UiLinkedTools)
        {
            var meta = byName[uiTool].GetProperty("_meta");
            Assert.Equal("ui://casesnap-mcp/run.html", meta.GetProperty("ui").GetProperty("resourceUri").GetString());
        }
    }

    [Fact]
    public async Task McpResources_ExposesEmbeddedRunHtmlAppSecurely()
    {
        using var listDoc = await PostRpcAsync(new
        {
            jsonrpc = "2.0",
            id = 20,
            method = "resources/list",
            @params = new { }
        });

        var resources = listDoc.RootElement.GetProperty("result").GetProperty("resources");
        Assert.True(resources.GetArrayLength() >= 1);
        var runResource = resources.EnumerateArray()
            .FirstOrDefault(r => r.GetProperty("uri").GetString() == "ui://casesnap-mcp/run.html");
        Assert.Equal(JsonValueKind.Object, runResource.ValueKind);
        Assert.Equal("text/html;profile=mcp-app", runResource.GetProperty("mimeType").GetString());
        Assert.True(runResource.GetProperty("_meta").TryGetProperty("ui", out _));

        using var readDoc = await PostRpcAsync(new
        {
            jsonrpc = "2.0",
            id = 21,
            method = "resources/read",
            @params = new { uri = "ui://casesnap-mcp/run.html" }
        });

        var contents = readDoc.RootElement.GetProperty("result").GetProperty("contents");
        Assert.Equal(1, contents.GetArrayLength());
        var item = contents[0];
        Assert.Equal("ui://casesnap-mcp/run.html", item.GetProperty("uri").GetString());
        Assert.Equal("text/html;profile=mcp-app", item.GetProperty("mimeType").GetString());
        var html = item.GetProperty("text").GetString()!;
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Pipeline", html);
        Assert.Contains("Evidence", html);
        Assert.Contains("get_run", html);
        Assert.Contains("afterSeq", html);
        Assert.DoesNotContain(_factory.DataDirectory, html, StringComparison.OrdinalIgnoreCase);

        // Unknown / unsafe resource URI returns -32002
        using var missingDoc = await PostRpcAsync(new
        {
            jsonrpc = "2.0",
            id = 22,
            method = "resources/read",
            @params = new { uri = "file:///etc/passwd" }
        });
        Assert.Equal(-32002, missingDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task McpWorkflow_RealSafeEndToEnd_RedactsOutputsBlocksSensitiveExportAndHidesPaths()
    {
        await using var target = await StartLocalHtmlServerAsync(ctx =>
        {
            if (ctx.Request.Path == "/login")
            {
                ctx.Response.ContentType = "text/html; charset=utf-8";
                return ctx.Response.WriteAsync("""
                    <!doctype html>
                    <html><body>
                      <main>
                        <form aria-label="Login Form">
                          <label for="u">Username</label>
                          <input id="u" data-testid="username" type="text" required />
                          <label for="p">Password</label>
                          <input id="p" data-testid="password" type="password" required />
                          <button type="submit">Sign In</button>
                        </form>
                        <div data-testid="lock-banner">Account locked after 5 failures</div>
                      </main>
                    </body></html>
                    """);
            }
            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        });

        async Task<(JsonElement Result, JsonElement Structured, string RawJson)> CallToolAsync(
            int id, string name, object arguments, bool expectError = false)
        {
            using var doc = await PostRpcAsync(new
            {
                jsonrpc = "2.0",
                id,
                method = "tools/call",
                @params = new { name, arguments }
            });
            var raw = doc.RootElement.GetRawText();
            var result = doc.RootElement.GetProperty("result");
            var isError = result.TryGetProperty("isError", out var errProp) && errProp.GetBoolean();
            Assert.Equal(expectError, isError);
            Assert.True(result.GetProperty("content").GetArrayLength() > 0);
            Assert.DoesNotContain(_factory.DataDirectory, raw, StringComparison.OrdinalIgnoreCase);
            return (result.Clone(), result.GetProperty("structuredContent").Clone(), raw);
        }

        // 1. register_pages
        var (_, regPages, _) = await CallToolAsync(100, "register_pages", new
        {
            projectId = "mcp-safe-proj",
            environment = target.BaseUrl,
            pages = new[]
            {
                new
                {
                    pageId = "login",
                    url = $"{target.BaseUrl}/login",
                    description = "Login page with account lockout message",
                    role = "guest"
                }
            }
        });
        Assert.Equal(1, regPages.GetProperty("savedCount").GetInt32());

        // 2. sync_pages + get_run by jobId
        var (_, syncPages, _) = await CallToolAsync(101, "sync_pages", new
        {
            projectId = "mcp-safe-proj",
            pageIds = new[] { "login" }
        });
        var jobId = syncPages.GetProperty("jobId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(jobId));

        var (_, jobStatus, _) = await CallToolAsync(102, "get_run", new { jobId });
        Assert.Equal(jobId, jobStatus.GetProperty("jobId").GetString());
        Assert.Equal("mcp-safe-proj", jobStatus.GetProperty("projectId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(jobStatus.GetProperty("status").GetString()));

        // 3. search_context
        var (_, searchCtx, _) = await CallToolAsync(103, "search_context", new
        {
            projectId = "mcp-safe-proj",
            query = "login lockout",
            role = "guest",
            topK = 5
        });
        Assert.True(searchCtx.GetProperty("pages").GetArrayLength() >= 1);

        // 4. create_run (links MCP App view + idempotency)
        var createArgs = new
        {
            requestId = "mcp-safe-run-1",
            projectId = "mcp-safe-proj",
            ticketId = "AUTH-123",
            title = "AUTH-123 lockout",
            environment = target.BaseUrl,
            revision = "git-sha-safe",
            acceptanceCriteria = new[]
            {
                new { id = "AC-01", description = "Lock after 5 failures" },
                new { id = "AC-02", description = "Reject locked login" }
            }
        };
        var (createResult, createdRun, _) = await CallToolAsync(104, "create_run", createArgs);
        var runId = createdRun.GetProperty("runId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(runId));
        Assert.Equal("ui://casesnap-mcp/run.html", createResult.GetProperty("_meta").GetProperty("ui").GetProperty("resourceUri").GetString());
        Assert.Contains(createResult.GetProperty("content").EnumerateArray(),
            c => c.GetProperty("type").GetString() == "resource_link" &&
                 c.GetProperty("uri").GetString() == "ui://casesnap-mcp/run.html");

        // Idempotency replay & conflict
        var (_, replayRun, _) = await CallToolAsync(105, "create_run", createArgs);
        Assert.Equal(runId, replayRun.GetProperty("runId").GetString());
        await CallToolAsync(106, "create_run", new
        {
            requestId = "mcp-safe-run-1",
            projectId = "mcp-safe-proj",
            ticketId = "AUTH-999",
            title = "Different payload",
            environment = target.BaseUrl
        }, expectError: true);

        // 5. register_tests rejects simulated properties & invalid browser actions/locators
        await CallToolAsync(107, "register_tests", new
        {
            requestId = "mcp-sim-reject",
            runId,
            cases = new[]
            {
                new
                {
                    caseId = "E99",
                    type = "browser",
                    acIds = new[] { "AC-02" },
                    title = "Simulated case forbidden",
                    expected = "Should be rejected",
                    pageId = "login",
                    simulateOutcome = "Passed",
                    steps = new[] { new { action = "open", pageId = "login" } }
                }
            }
        }, expectError: true);

        await CallToolAsync(108, "register_tests", new
        {
            requestId = "mcp-bad-action",
            runId,
            cases = new[]
            {
                new
                {
                    caseId = "E98",
                    type = "browser",
                    acIds = new[] { "AC-02" },
                    title = "Invalid browser action",
                    expected = "Should be rejected",
                    pageId = "login",
                    steps = new[] { new { action = "eval_js", locator = "raw:body" } }
                }
            }
        }, expectError: true);

        var (_, regTests, _) = await CallToolAsync(109, "register_tests", new
        {
            requestId = "mcp-safe-tests-1",
            runId,
            contextVersion = "1",
            cases = new object[]
            {
                new
                {
                    caseId = "U01",
                    type = "unit",
                    acIds = new[] { "AC-01" },
                    title = "Unit lockout check",
                    expected = "Locks at 5th failure",
                    externalTestId = "AuthTests.LocksAtFive"
                },
                new
                {
                    caseId = "E01",
                    type = "browser",
                    acIds = new[] { "AC-02" },
                    title = "Browser login page check",
                    expected = "Shows locked banner on /login",
                    pageId = "login",
                    role = "guest",
                    steps = new object[]
                    {
                        new { action = "open", pageId = "login" },
                        new { action = "fill", locator = "testid:username", value = "alice" },
                        new { action = "click", locator = "role:button:Sign In" }
                    },
                    assertions = new object[]
                    {
                        new { action = "visible", locator = "testid:lock-banner" },
                        new { action = "text", locator = "testid:lock-banner", value = "Account locked" }
                    }
                }
            }
        });
        var u01AttemptId = regTests.GetProperty("cases")[0].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;
        var e01AttemptId = regTests.GetProperty("cases")[1].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;

        // 6. run_browser_test queues real browser case
        var (_, runBrowser, _) = await CallToolAsync(110, "run_browser_test", new
        {
            requestId = "mcp-safe-browser-1",
            runId,
            caseIds = new[] { "E01" }
        });
        Assert.Equal(1, runBrowser.GetProperty("queuedCount").GetInt32());
        Assert.Equal("E01", runBrowser.GetProperty("attempts")[0].GetProperty("caseId").GetString());

        // 7. update_result blocks browser case overwrite, accepts & redacts unit result
        await CallToolAsync(111, "update_result", new
        {
            requestId = "mcp-bad-browser-override",
            runId,
            caseId = "E01",
            attemptId = e01AttemptId,
            status = "Passed",
            summary = "Attempt to spoof browser verdict"
        }, expectError: true);

        var (_, updateUnit, updateUnitRaw) = await CallToolAsync(112, "update_result", new
        {
            requestId = "mcp-safe-unit-1",
            runId,
            caseId = "U01",
            attemptId = u01AttemptId,
            status = "Passed",
            summary = "Passed with Authorization: Bearer secret-jwt-xyz password=TopSecret42",
            diagnostics = new[] { "Cookie: session=unit-secret-cookie" },
            durationMs = 42
        });
        Assert.Equal("Passed", updateUnit.GetProperty("attempt").GetProperty("status").GetString());
        Assert.DoesNotContain("secret-jwt-xyz", updateUnitRaw);
        Assert.DoesNotContain("TopSecret42", updateUnitRaw);
        Assert.DoesNotContain("unit-secret-cookie", updateUnitRaw);

        // 8. add_evidence (normal log with secrets + sensitive report)
        var (_, addLog, addLogRaw) = await CallToolAsync(113, "add_evidence", new
        {
            requestId = "mcp-safe-ev-1",
            runId,
            caseId = "U01",
            attemptId = u01AttemptId,
            kind = "log",
            fileName = "pytest.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("1 passed\nAuthorization: Bearer log-secret-token\nCookie: sid=hidden999"))
        });
        var logArtifactId = addLog.GetProperty("artifactId").GetString()!;
        Assert.DoesNotContain("log-secret-token", addLogRaw);

        var (_, addSensitive, _) = await CallToolAsync(114, "add_evidence", new
        {
            requestId = "mcp-safe-ev-2",
            runId,
            caseId = "U01",
            attemptId = u01AttemptId,
            kind = "report",
            fileName = "raw.xml",
            contentType = "application/xml",
            isSensitive = true,
            contentText = "<Raw>PRIVATE-RAW-TRACE-DATA</Raw>"
        });
        var sensitiveArtifactId = addSensitive.GetProperty("artifactId").GetString()!;

        // 9. get_evidence filters + redaction + hides sensitive preview
        var (_, filteredEv, filteredEvRaw) = await CallToolAsync(115, "get_evidence", new
        {
            runId,
            caseId = "U01",
            attemptId = u01AttemptId,
            kind = "log"
        });
        var logArtifacts = filteredEv.GetProperty("artifacts");
        Assert.Equal(1, logArtifacts.GetArrayLength());
        Assert.Equal(logArtifactId, logArtifacts[0].GetProperty("artifactId").GetString());
        Assert.Contains("[REDACTED]", logArtifacts[0].GetProperty("preview").GetString()!);
        Assert.DoesNotContain("log-secret-token", filteredEvRaw);
        Assert.DoesNotContain("hidden999", filteredEvRaw);

        var (_, sensEv, sensEvRaw) = await CallToolAsync(116, "get_evidence", new
        {
            runId,
            artifactId = sensitiveArtifactId
        });
        Assert.Equal(1, sensEv.GetProperty("artifacts").GetArrayLength());
        Assert.True(sensEv.GetProperty("artifacts")[0].GetProperty("isSensitive").GetBoolean());
        Assert.DoesNotContain("PRIVATE-RAW-TRACE-DATA", sensEvRaw);

        // 10. get_run by runId + afterSeq delta filtering
        var (_, runFull, runFullRaw) = await CallToolAsync(117, "get_run", new { runId, afterSeq = 0 });
        var currentSeq = runFull.GetProperty("seq").GetInt32();
        Assert.True(currentSeq > 0);
        Assert.True(runFull.GetProperty("events").GetArrayLength() > 0);
        Assert.DoesNotContain("secret-jwt-xyz", runFullRaw);
        Assert.DoesNotContain("TopSecret42", runFullRaw);

        var (_, runDelta, _) = await CallToolAsync(118, "get_run", new { runId, afterSeq = currentSeq });
        Assert.Equal(0, runDelta.GetProperty("events").GetArrayLength());

        // 11. export_report blocks includeSensitive and never exposes localPath
        await CallToolAsync(119, "export_report", new
        {
            runId,
            format = "zip",
            scope = "run",
            includeSensitive = true
        }, expectError: true);

        var (_, exportRep, exportRaw) = await CallToolAsync(120, "export_report", new
        {
            runId,
            format = "zip",
            scope = "run"
        });
        Assert.False(string.IsNullOrWhiteSpace(exportRep.GetProperty("exportId").GetString()));
        Assert.True(exportRep.GetProperty("fileCount").GetInt32() >= 3);
        Assert.False(exportRep.TryGetProperty("localPath", out _));
        Assert.DoesNotContain(_factory.DataDirectory, exportRaw, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(exportRep.GetProperty("downloadUrl").GetString()));
        Assert.Equal("ui://casesnap-mcp/run.html", exportRep.GetProperty("uiResourceUri").GetString());
    }

    private static async Task<LocalHtmlServer> StartLocalHtmlServerAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new LocalHtmlServer(app, address.TrimEnd('/'));
    }

    private sealed class LocalHtmlServer(WebApplication app, string baseUrl) : IAsyncDisposable
    {
        public string BaseUrl { get; } = baseUrl;
        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _factory.CleanupDirectory();
    }
}
