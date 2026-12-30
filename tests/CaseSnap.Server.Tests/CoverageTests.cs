using System.Net.Http.Json;
using System.Text.Json;
using CaseSnap.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class CoverageTests : IDisposable
{
    private readonly CaseSnapApiFactory factory = new();
    private readonly HttpClient client;
    public CoverageTests() => client = factory.CreateClient();

    private async Task<JsonElement> Tool(string name, object arguments, int? expectedError = null)
    {
        var response = await client.PostAsJsonAsync("/mcp", new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments }
        });
        var result = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
        var content = result.GetProperty("structuredContent");
        if (expectedError.HasValue)
            Assert.Equal(expectedError.Value, content.GetProperty("statusCode").GetInt32());
        else
            Assert.False(result.TryGetProperty("isError", out var error) && error.GetBoolean(), content.ToString());
        return content;
    }

    private async Task<string> Create(string revision = "abc", string projectId = "app")
    {
        var run = await Tool("create_run", new
        {
            requestId = Guid.NewGuid().ToString(), projectId, ticketId = "AUTH-123", title = "Check login",
            environment = "http://localhost:5173", revision
        });
        return run.GetProperty("runId").GetString()!;
    }

    private static object Measurement(string runId, string requestId = "measure", int hit = 23) => new
    {
        requestId, projectId = "app", runId, revision = "abc", baseRevision = "xyz",
        sourceTool = "c8", measurementScope = "changed_lines", measuredAt = "2026-04-03T00:00:00Z",
        lines = new { covered = hit, total = 25 }, branches = new { covered = 0, total = 0 },
        functions = new { covered = 5, total = 6 }, reportArtifactRef = "reports/result.json",
        files = new[] { new
        {
            path = "src/login.ts", lines = new { covered = 23, total = 25 }, uncoveredLines = new[] { 13, 27 },
            diff = new object[]
            {
                new { oldLine = 11, kind = "removed", text = "return false" },
                new { newLine = 12, kind = "added", text = "if (locked) return false", covered = true, testIds = new[] { "U01" } },
                new { newLine = 13, kind = "added", text = "return true", covered = false }
            }
        }}
    };

    [Fact]
    public async Task DiffAndMeasuredMetricsRoundTripWithoutChangingVerdict()
    {
        var runId = await Create();
        await Tool("register_tests", new
        {
            runId, requestId = "tests",
            cases = new[] { new { caseId = "U01", type = "unit", title = "Lockout", expected = "Reject login", externalTestId = "LoginTests.Lockout" } }
        });
        var before = await Tool("get_run", new { runId });
        Assert.False(before.TryGetProperty("coverage", out _));
        var first = await Tool("update_coverage", Measurement(runId));
        var replay = await Tool("update_coverage", Measurement(runId));
        Assert.Equal(first.ToString(), replay.ToString());
        await Tool("update_coverage", Measurement(runId, hit: 22), 409);
        var after = await Tool("get_run", new { runId });
        Assert.Equal(before.GetProperty("verdict").GetString(), after.GetProperty("verdict").GetString());
        Assert.Equal(before.GetProperty("seq").GetInt32() + 1, after.GetProperty("seq").GetInt32());
        var coverage = after.GetProperty("coverage");
        Assert.Equal(92, coverage.GetProperty("lines").GetProperty("pct").GetDouble());
        Assert.Equal(83.33, coverage.GetProperty("functions").GetProperty("pct").GetDouble());
        var diff = coverage.GetProperty("files")[0].GetProperty("diff");
        Assert.Equal("U01", diff[1].GetProperty("testIds")[0].GetString());
        Assert.False(diff[2].GetProperty("covered").GetBoolean());
        using var restarted = new CaseSnapApiFactory(factory.DataDirectory);
        using var second = restarted.CreateClient();
        var pipeline = await second.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}/pipeline");
        Assert.Equal(92, pipeline.GetProperty("coverage").GetProperty("lines").GetProperty("pct").GetDouble());
    }

    [Fact]
    public async Task PreferenceFollowsProjectButNeverOverwritesMeasuredHistory()
    {
        var runId = await Create();
        await Tool("update_coverage", new
        {
            runId, projectId = "app", requestId = "metrics", revision = "abc", lines = new { covered = 1, total = 2 },
            sourceTool = "pytest-cov", measuredAt = "2026-04-03T00:00:00Z", measurementScope = "project"
        });
        await Tool("update_coverage", new { runId, projectId = "app", requestId = "decline", coveragePreference = "skip" });
        Assert.False((await Tool("get_run", new { runId })).TryGetProperty("coverage", out _));
        var next = await Create("def");
        Assert.Equal("skip", (await Tool("get_run", new { runId = next })).GetProperty("coveragePreference").GetString());
        var other = await Create("def", "other");
        Assert.Equal("ask", (await Tool("get_run", new { runId = other })).GetProperty("coveragePreference").GetString());
        var response = await client.PostAsJsonAsync($"/api/runs/{next}/coverage-preference", new { coveragePreference = "ask" });
        response.EnsureSuccessStatusCode();
        Assert.False((await Tool("get_run", new { runId = next })).TryGetProperty("coverage", out _));
        Assert.Equal("abc", (await Tool("get_run", new { runId })).GetProperty("coverage").GetProperty("revision").GetString());
    }

    [Fact]
    public async Task RejectsInvalidMetricsPathsAttributionAndStaleRevisions()
    {
        var runId = await Create();
        var payload = JsonSerializer.SerializeToNode(Measurement(runId))!;
        foreach (var count in new[] { -1, 26 })
        {
            payload["lines"]!["covered"] = count;
            await Tool("update_coverage", payload, 400);
        }
        payload["lines"]!["covered"] = 23;
        payload["revision"] = "old";
        await Tool("update_coverage", payload, 409);
        payload["revision"] = "abc";
        var file = payload["files"]![0]!;
        foreach (var path in new[] { "/home/private/file", "C:/secrets", "../secrets", "file://test" })
        {
            file["path"] = path;
            await Tool("update_coverage", payload, 400);
        }
        file["path"] = "src/a.ts";
        await Tool("update_coverage", payload, 400); // U01 isn't registered for this run
        file["diff"]![1]!["testIds"] = null;
        file["diff"]![1]!["text"] = "const password = 'no-plain-secrets';";
        await Tool("update_coverage", payload);
        Assert.DoesNotContain("no-plain-secrets", (await Tool("get_run", new { runId })).ToString());
    }

    [Fact]
    public async Task LoginHandoffMatchesSuccessfulAccountWithoutSendingCredentials()
    {
        if (!OperatingSystem.IsWindows()) return;
        var runId = await Create();
        var account = new { projectId = "app", url = "http://localhost:5173", name = "QA", role = "admin",
            username = "test@localhost", password = "CaseSnapTest123", note = "Check ledger" };
        (await client.PostAsJsonAsync("/api/profiles", account)).EnsureSuccessStatusCode();
        Assert.False((await Tool("get_run", new { runId })).TryGetProperty("agentHandoff", out _));
        await factory.Services.GetRequiredService<JsonDataStore>().WriteAsync(state =>
        {
            state.Runs[runId].Cases.Add(new()
            {
                CaseId = "E01", Type = "browser", Title = "Login", Status = "Passed", Expected = "Signed in",
                LoginUrl = account.url, LoginAccountName = account.name
            });
            return true;
        });
        var view = await Tool("get_run", new { runId });
        Assert.Equal(account.note, view.GetProperty("agentHandoff").GetProperty("note").GetString());
        Assert.DoesNotContain(account.password, view.ToString());
        Assert.DoesNotContain(account.username, view.ToString());
        (await client.PostAsJsonAsync("/api/profiles", account with { name = "Other" })).EnsureSuccessStatusCode();
        Assert.False((await Tool("get_run", new { runId })).TryGetProperty("agentHandoff", out _));
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
        factory.CleanupDirectory();
    }
}
