using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class EvidenceStateTests : IDisposable
{
    private readonly CaseSnapApiFactory _factory = new();
    private readonly HttpClient _client;

    public EvidenceStateTests()
    {
        _client = _factory.CreateClient();
    }

    private async Task<(string RunId, string AttemptId)> SeedRunWithUnitCaseAsync(string ticketId)
    {
        var runResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = $"req-run-{Guid.NewGuid():N}",
            projectId = "ev-demo",
            ticketId,
            title = $"Evidence test for {ticketId}",
            environment = "http://localhost:5173",
            acceptanceCriteria = new[] { new { id = "AC-01", description = "Has evidence" } }
        });
        runResp.EnsureSuccessStatusCode();
        using var runDoc = JsonDocument.Parse(await runResp.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("runId").GetString()!;

        var caseResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases", new
        {
            requestId = $"req-cases-{Guid.NewGuid():N}",
            cases = new[]
            {
                new
                {
                    caseId = "U01",
                    type = "unit",
                    acIds = new[] { "AC-01" },
                    title = "Auth log check",
                    expected = "No failure"
                }
            }
        });
        caseResp.EnsureSuccessStatusCode();
        using var caseDoc = JsonDocument.Parse(await caseResp.Content.ReadAsStringAsync());
        var attemptId = caseDoc.RootElement.GetProperty("cases")[0]
            .GetProperty("attempts")[0]
            .GetProperty("attemptId").GetString()!;

        return (runId, attemptId);
    }

    [Fact]
    public async Task AddAndGetEvidence_TracksArtifactsAndRedactsSensitivePreview()
    {
        var (runId, attemptId) = await SeedRunWithUnitCaseAsync("EV-101");

        var logText = "Request failed\nAuthorization: Bearer super-secret-jwt-token\npassword=MySecretPassword123\nStatus: 401";
        var addResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases/U01/attempts/{attemptId}/evidence", new
        {
            requestId = "req-ev-1",
            kind = "log",
            fileName = "unit.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(logText))
        });
        Assert.Equal(HttpStatusCode.Created, addResp.StatusCode);

        using var addDoc = JsonDocument.Parse(await addResp.Content.ReadAsStringAsync());
        var artifactId = addDoc.RootElement.GetProperty("artifactId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(artifactId));

        var evResp = await _client.GetAsync($"/api/runs/{runId}/evidence");
        Assert.Equal(HttpStatusCode.OK, evResp.StatusCode);
        using var evDoc = JsonDocument.Parse(await evResp.Content.ReadAsStringAsync());
        Assert.False(evDoc.RootElement.GetProperty("evidenceIncomplete").GetBoolean());

        var firstCase = evDoc.RootElement.GetProperty("cases")[0];
        var firstAttempt = firstCase.GetProperty("attempts")[0];
        Assert.Equal("Complete", firstAttempt.GetProperty("evidenceState").GetString());

        var artifact = firstAttempt.GetProperty("artifacts")[0];
        var preview = artifact.GetProperty("preview").GetString()!;
        Assert.DoesNotContain("super-secret-jwt-token", preview);
        Assert.DoesNotContain("MySecretPassword123", preview);
        Assert.Contains("[REDACTED]", preview);

        var contentResp = await _client.GetAsync($"/api/runs/{runId}/evidence/artifacts/{artifactId}/content");
        Assert.Equal(HttpStatusCode.OK, contentResp.StatusCode);
    }

    [Fact]
    public async Task DeleteEvidence_RequiresConfirmAndPreservesHistoryAndMarksIncomplete()
    {
        var (runIdA, attemptIdA) = await SeedRunWithUnitCaseAsync("EV-201");
        var (runIdB, attemptIdB) = await SeedRunWithUnitCaseAsync("EV-202");

        var addA = await _client.PostAsJsonAsync($"/api/runs/{runIdA}/cases/U01/attempts/{attemptIdA}/evidence", new
        {
            requestId = "req-ev-a",
            kind = "log",
            fileName = "run-a.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Run A evidence log"))
        });
        Assert.Equal(HttpStatusCode.Created, addA.StatusCode);
        using var addADoc = JsonDocument.Parse(await addA.Content.ReadAsStringAsync());
        var artifactIdA = addADoc.RootElement.GetProperty("artifactId").GetString()!;

        var addB = await _client.PostAsJsonAsync($"/api/runs/{runIdB}/cases/U01/attempts/{attemptIdB}/evidence", new
        {
            requestId = "req-ev-b",
            kind = "log",
            fileName = "run-b.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Run B evidence log"))
        });
        Assert.Equal(HttpStatusCode.Created, addB.StatusCode);
        using var addBDoc = JsonDocument.Parse(await addB.Content.ReadAsStringAsync());
        var artifactIdB = addBDoc.RootElement.GetProperty("artifactId").GetString()!;

        // Dry run without confirm=true previews count and size without deleting
        var dryRunResp = await _client.DeleteAsync($"/api/runs/{runIdA}/evidence?confirm=false");
        Assert.Equal(HttpStatusCode.OK, dryRunResp.StatusCode);
        using var dryDoc = JsonDocument.Parse(await dryRunResp.Content.ReadAsStringAsync());
        Assert.False(dryDoc.RootElement.GetProperty("deleted").GetBoolean());
        Assert.Equal(1, dryDoc.RootElement.GetProperty("fileCount").GetInt32());
        Assert.True(dryDoc.RootElement.GetProperty("totalBytes").GetInt64() > 0);

        // Artifact still downloadable after dry run
        var stillThere = await _client.GetAsync($"/api/runs/{runIdA}/evidence/artifacts/{artifactIdA}/content");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);

        // Close Run A before confirmed deletion (deleting an active run is rejected)
        var closeA = await _client.PostAsJsonAsync($"/api/runs/{runIdA}/unit/result", new
        {
            requestId = "req-close-a",
            caseId = "U01",
            attemptId = attemptIdA,
            status = "Passed",
            summary = "Completed before delete",
            durationMs = 10
        });
        Assert.Equal(HttpStatusCode.OK, closeA.StatusCode);

        // Confirmed delete removes file, preserves history, clears preview, sets incomplete warning
        var confirmResp = await _client.DeleteAsync($"/api/runs/{runIdA}/evidence?confirm=true");
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
        using var confirmDoc = JsonDocument.Parse(await confirmResp.Content.ReadAsStringAsync());
        Assert.True(confirmDoc.RootElement.GetProperty("deleted").GetBoolean());
        Assert.Equal(1, confirmDoc.RootElement.GetProperty("fileCount").GetInt32());

        // Download now returns 410 Gone
        var goneResp = await _client.GetAsync($"/api/runs/{runIdA}/evidence/artifacts/{artifactIdA}/content");
        Assert.Equal(HttpStatusCode.Gone, goneResp.StatusCode);

        // History preserved, evidenceIncomplete = true, artifact marked isDeleted = true
        var evA = await _client.GetAsync($"/api/runs/{runIdA}/evidence");
        Assert.Equal(HttpStatusCode.OK, evA.StatusCode);
        using var evADoc = JsonDocument.Parse(await evA.Content.ReadAsStringAsync());
        Assert.True(evADoc.RootElement.GetProperty("evidenceIncomplete").GetBoolean());
        var attemptA = evADoc.RootElement.GetProperty("cases")[0].GetProperty("attempts")[0];
        Assert.Equal("Deleted", attemptA.GetProperty("evidenceState").GetString());
        Assert.True(attemptA.GetProperty("artifacts")[0].GetProperty("isDeleted").GetBoolean());

        // Run B's artifact is completely untouched
        var runBContent = await _client.GetAsync($"/api/runs/{runIdB}/evidence/artifacts/{artifactIdB}/content");
        Assert.Equal(HttpStatusCode.OK, runBContent.StatusCode);
    }

    [Fact]
    public async Task AddEvidence_RejectsOversizedPayload()
    {
        var (runId, attemptId) = await SeedRunWithUnitCaseAsync("EV-301");
        var oversized = new byte[100_000]; // exceeds test factory limit of 65536 bytes

        var resp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases/U01/attempts/{attemptId}/evidence", new
        {
            requestId = "req-ev-oversized",
            kind = "log",
            fileName = "huge.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(oversized)
        });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, resp.StatusCode);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _factory.CleanupDirectory();
    }
}
