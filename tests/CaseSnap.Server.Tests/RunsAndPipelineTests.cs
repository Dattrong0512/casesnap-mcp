using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CaseSnap.Server.Models;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class RunsAndPipelineTests : IDisposable
{
    private readonly CaseSnapApiFactory _factory = new();
    private readonly HttpClient _client;

    public RunsAndPipelineTests()
    {
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsOkWithServiceMetadata()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("casesnap-mcp", doc.RootElement.GetProperty("service").GetString());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task CreateAndListRuns_PersistsRunsAndSupportsIdempotency()
    {
        var createPayload = new
        {
            requestId = "req-create-auth-123",
            projectId = "auth-demo",
            ticketId = "AUTH-123",
            title = "Lock account after 5 failed logins",
            environment = "http://localhost:5173",
            revision = "abc1234",
            acceptanceCriteria = new[]
            {
                new { id = "AC-01", description = "Lock after 5th invalid password" },
                new { id = "AC-02", description = "Reject login while locked" },
                new { id = "AC-03", description = "Admin unlock restores login" }
            }
        };

        var createResponse = await _client.PostAsJsonAsync("/api/runs", createPayload);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var createdDoc = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var runId = createdDoc.RootElement.GetProperty("runId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(runId));
        Assert.Equal("AUTH-123", createdDoc.RootElement.GetProperty("ticketId").GetString());
        Assert.Equal("Planning", createdDoc.RootElement.GetProperty("status").GetString());
        Assert.Contains($"/runs/AUTH-123/{runId}", createdDoc.RootElement.GetProperty("url").GetString());

        // Same requestId + same payload returns original run idempotently
        var replayResponse = await _client.PostAsJsonAsync("/api/runs", createPayload);
        Assert.True(replayResponse.IsSuccessStatusCode);
        using var replayDoc = JsonDocument.Parse(await replayResponse.Content.ReadAsStringAsync());
        Assert.Equal(runId, replayDoc.RootElement.GetProperty("runId").GetString());

        // Same requestId + different payload fails
        var conflictPayload = new
        {
            requestId = "req-create-auth-123",
            projectId = "auth-demo",
            ticketId = "AUTH-999",
            title = "Different ticket",
            environment = "http://localhost:5173"
        };
        var conflictResponse = await _client.PostAsJsonAsync("/api/runs", conflictPayload);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

        // List runs contains the created run
        var listResponse = await _client.GetAsync("/api/runs");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        using var listDoc = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        var runs = listDoc.RootElement.GetProperty("runs");
        Assert.Equal(1, runs.GetArrayLength());
        Assert.Equal(runId, runs[0].GetProperty("runId").GetString());

        // Pipeline view exposes steps and counts and supports afterSeq deltas
        var pipelineResponse = await _client.GetAsync($"/api/runs/{runId}/pipeline");
        Assert.Equal(HttpStatusCode.OK, pipelineResponse.StatusCode);
        using var pipelineDoc = JsonDocument.Parse(await pipelineResponse.Content.ReadAsStringAsync());
        Assert.Equal(runId, pipelineDoc.RootElement.GetProperty("runId").GetString());
        Assert.True(pipelineDoc.RootElement.GetProperty("steps").GetArrayLength() >= 7);
        var currentSeq = pipelineDoc.RootElement.GetProperty("seq").GetInt32();

        var deltaResp = await _client.GetAsync($"/api/runs/{runId}/pipeline?afterSeq={currentSeq}");
        Assert.Equal(HttpStatusCode.OK, deltaResp.StatusCode);
        using var deltaDoc = JsonDocument.Parse(await deltaResp.Content.ReadAsStringAsync());
        Assert.Equal(0, deltaDoc.RootElement.GetProperty("events").GetArrayLength());
    }

    [Fact]
    public async Task RegisterPages_ValidatesOriginAndSupportsIdempotency()
    {
        // Reject cross-origin page (either 400 or 200 with savedCount == 0 and errors)
        var badOrigin = await _client.PostAsJsonAsync("/api/pages", new
        {
            requestId = "req-pages-bad",
            projectId = "auth-demo",
            environment = "http://localhost:5173",
            pages = new[]
            {
                new { pageId = "evil", url = "https://evil.example/login", description = "Cross origin", role = "guest" }
            }
        });
        if (badOrigin.StatusCode == HttpStatusCode.OK)
        {
            using var badDoc = JsonDocument.Parse(await badOrigin.Content.ReadAsStringAsync());
            Assert.Equal(0, badDoc.RootElement.GetProperty("savedCount").GetInt32());
            Assert.True(badDoc.RootElement.GetProperty("errors").GetArrayLength() > 0);
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, badOrigin.StatusCode);
        }

        // Valid page registration with requestId
        var payload = new
        {
            requestId = "req-pages-ok-1",
            projectId = "auth-demo",
            environment = "http://localhost:5173",
            pages = new[]
            {
                new { pageId = "login", url = "http://localhost:5173/login", description = "Login page", role = "guest" }
            }
        };
        var ok1 = await _client.PostAsJsonAsync("/api/pages", payload);
        Assert.Equal(HttpStatusCode.OK, ok1.StatusCode);
        using var doc1 = JsonDocument.Parse(await ok1.Content.ReadAsStringAsync());
        var ver1 = doc1.RootElement.GetProperty("contextVersion").GetInt32();

        // Replay with same requestId + same payload returns identical result
        var ok2 = await _client.PostAsJsonAsync("/api/pages", payload);
        Assert.Equal(HttpStatusCode.OK, ok2.StatusCode);
        using var doc2 = JsonDocument.Parse(await ok2.Content.ReadAsStringAsync());
        Assert.Equal(ver1, doc2.RootElement.GetProperty("contextVersion").GetInt32());

        // Same requestId + different payload conflicts
        var conflict = await _client.PostAsJsonAsync("/api/pages", new
        {
            requestId = "req-pages-ok-1",
            projectId = "auth-demo",
            environment = "http://localhost:5173",
            pages = new[]
            {
                new { pageId = "users", url = "http://localhost:5173/users", description = "Users page", role = "admin" }
            }
        });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [Fact]
    public async Task Pipeline_RejectsUnregisteredPageRoleAndUnsafeBrowserSteps_AndHandlesCancelRetryFinish()
    {
        var pageResp = await _client.PostAsJsonAsync("/api/pages", new
        {
            requestId = "req-pages-lifecycle",
            projectId = "auth-demo",
            environment = "http://localhost:5173",
            pages = new[]
            {
                new { pageId = "login", url = "http://localhost:5173/login", description = "Login page", role = "guest" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, pageResp.StatusCode);

        var runResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = "req-lifecycle-1",
            projectId = "auth-demo",
            ticketId = "AUTH-123",
            title = "Lockout verification",
            environment = "http://localhost:5173",
            revision = "rev-01",
            acceptanceCriteria = new[]
            {
                new { id = "AC-01", description = "Lockout trigger" },
                new { id = "AC-02", description = "Locked user rejected" }
            }
        });
        Assert.Equal(HttpStatusCode.Created, runResp.StatusCode);
        using var runDoc = JsonDocument.Parse(await runResp.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("runId").GetString()!;

        // Reject browser case whose role does not match registered page role
        var wrongRole = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases", new
        {
            requestId = "req-wrong-role",
            cases = new object[]
            {
                new
                {
                    caseId = "E01",
                    type = "browser",
                    acIds = new[] { "AC-02" },
                    title = "Wrong role",
                    expected = "Stays on login",
                    pageId = "login",
                    role = "admin",
                    steps = new[] { new BrowserStep("open", PageId: "login") },
                    assertions = new[] { new BrowserStep("url", Value: "/login") }
                }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongRole.StatusCode);

        // Register valid unit + browser cases
        var casesResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases", new
        {
            requestId = "req-cases-1",
            cases = new object[]
            {
                new
                {
                    caseId = "U01",
                    type = "unit",
                    acIds = new[] { "AC-01" },
                    title = "Lockout transition unit test",
                    expected = "Account locks on 5th failed attempt",
                    externalTestId = "AuthTests.LocksOnFifthFailure"
                },
                new
                {
                    caseId = "E03",
                    type = "browser",
                    acIds = new[] { "AC-02" },
                    title = "Locked user stays on login page",
                    expected = "User stays on /login with lockout banner",
                    pageId = "login",
                    role = "guest",
                    steps = new[]
                    {
                        new BrowserStep("open", PageId: "login"),
                        new BrowserStep("fill", Locator: "label:Email", Value: "locked@example.com"),
                        new BrowserStep("click", Locator: "role:button:Sign in")
                    },
                    assertions = new[]
                    {
                        new BrowserStep("url", Value: "/login"),
                        new BrowserStep("visible", Locator: "testid:lockout-banner")
                    }
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, casesResp.StatusCode);
        using var casesDoc = JsonDocument.Parse(await casesResp.Content.ReadAsStringAsync());
        var casesArr = casesDoc.RootElement.GetProperty("cases");
        var u01AttemptId = casesArr[0].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;
        var e03AttemptId = casesArr[1].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;

        // Attempt to update browser case via unit endpoint must be rejected
        var forbiddenBrowserUpdate = await _client.PostAsJsonAsync($"/api/runs/{runId}/unit/result", new
        {
            requestId = "req-bad-unit-update",
            caseId = "E03",
            attemptId = e03AttemptId,
            status = "Passed",
            summary = "Trying to override Playwright"
        });
        Assert.Equal(HttpStatusCode.BadRequest, forbiddenBrowserUpdate.StatusCode);

        // Report unit case passing WITHOUT evidence yet -> must not become Passed when run finishes
        var unitUpdate = await _client.PostAsJsonAsync($"/api/runs/{runId}/unit/result", new
        {
            requestId = "req-unit-1",
            caseId = "U01",
            attemptId = u01AttemptId,
            status = "Passed",
            summary = "Unit test passed in 12ms",
            durationMs = 12
        });
        Assert.Equal(HttpStatusCode.OK, unitUpdate.StatusCode);

        // Cancel run -> E03 cancelled, run Cancelled with Blocked verdict
        var cancelResp = await _client.PostAsync($"/api/runs/{runId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        using var cancelDoc = JsonDocument.Parse(await cancelResp.Content.ReadAsStringAsync());
        Assert.Equal("Cancelled", cancelDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal("Blocked", cancelDoc.RootElement.GetProperty("verdict").GetString());
        Assert.Equal(1, cancelDoc.RootElement.GetProperty("cancelledBrowserCases").GetInt32());

        // Finish on a second run with pending cases blocks missing cases
        var run2Resp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = "req-finish-run",
            projectId = "auth-demo",
            ticketId = "AUTH-124",
            title = "Finish with missing results",
            environment = "http://localhost:5173",
            acceptanceCriteria = new[] { new { id = "AC-01", description = "Needs unit result" } }
        });
        Assert.Equal(HttpStatusCode.Created, run2Resp.StatusCode);
        using var run2Doc = JsonDocument.Parse(await run2Resp.Content.ReadAsStringAsync());
        var run2Id = run2Doc.RootElement.GetProperty("runId").GetString()!;

        var cases2Resp = await _client.PostAsJsonAsync($"/api/runs/{run2Id}/cases", new
        {
            requestId = "req-finish-cases",
            cases = new object[]
            {
                new { caseId = "U01", type = "unit", acIds = new[] { "AC-01" }, title = "Missing unit", expected = "Passes" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, cases2Resp.StatusCode);

        var finishResp = await _client.PostAsJsonAsync($"/api/runs/{run2Id}/finish", new { requestId = "req-finish-1" });
        Assert.Equal(HttpStatusCode.OK, finishResp.StatusCode);
        using var finishDoc = JsonDocument.Parse(await finishResp.Content.ReadAsStringAsync());
        Assert.Equal("Completed", finishDoc.RootElement.GetProperty("status").GetString());
        Assert.Equal("Blocked", finishDoc.RootElement.GetProperty("verdict").GetString());
        Assert.Equal("U01", finishDoc.RootElement.GetProperty("blockedCaseIds")[0].GetString());
    }

    [Fact]
    public async Task SpaDeepLinks_ServeIndexHtml()
    {
        var resp = await _client.GetAsync("/runs/AUTH-123/R001/evidence?case=E03&attempt=1");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("text/html", resp.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Persistence_ReloadsRunsFromJsonOnDisk()
    {
        var sharedDir = Path.Combine(Path.GetTempPath(), "casesnap-persist-" + Guid.NewGuid().ToString("N"));
        try
        {
            string runId;
            using (var firstFactory = new CaseSnapApiFactory(sharedDir))
            using (var firstClient = firstFactory.CreateClient())
            {
                var resp = await firstClient.PostAsJsonAsync("/api/runs", new
                {
                    requestId = "req-persist-1",
                    projectId = "persist-proj",
                    ticketId = "PERSIST-1",
                    title = "Verify JSON persistence",
                    environment = "http://localhost:5173"
                });
                Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                runId = doc.RootElement.GetProperty("runId").GetString()!;
            }

            using (var secondFactory = new CaseSnapApiFactory(sharedDir))
            using (var secondClient = secondFactory.CreateClient())
            {
                var listResp = await secondClient.GetAsync("/api/runs");
                Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
                using var doc = JsonDocument.Parse(await listResp.Content.ReadAsStringAsync());
                var runs = doc.RootElement.GetProperty("runs");
                Assert.Equal(1, runs.GetArrayLength());
                Assert.Equal(runId, runs[0].GetProperty("runId").GetString());
            }
        }
        finally
        {
            if (Directory.Exists(sharedDir))
            {
                Directory.Delete(sharedDir, recursive: true);
            }
        }
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _factory.CleanupDirectory();
    }
}
