using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class ExportPathSafetyTests : IDisposable
{
    private readonly CaseSnapApiFactory _factory = new();
    private readonly HttpClient _client;

    public ExportPathSafetyTests()
    {
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task ExportReport_HtmlAndZip_EscapesHtmlAndKeepsPathsInsideExportsRoot()
    {
        var runResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = "req-exp-1",
            projectId = "exp-demo",
            ticketId = "AUTH-123",
            title = "XSS <script>alert('xss')</script> check",
            environment = "http://localhost:5173",
            revision = "rev-export",
            acceptanceCriteria = new[] { new { id = "AC-01", description = "Safe HTML <b>escaped</b>" } }
        });
        Assert.Equal(HttpStatusCode.Created, runResp.StatusCode);
        using var runDoc = JsonDocument.Parse(await runResp.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("runId").GetString()!;

        var caseResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases", new
        {
            requestId = "req-exp-cases",
            cases = new[]
            {
                new
                {
                    caseId = "U01",
                    type = "unit",
                    acIds = new[] { "AC-01" },
                    title = "Safe case <img src=x onerror=alert(1)>",
                    expected = "Escaped output"
                }
            }
        });
        caseResp.EnsureSuccessStatusCode();
        using var caseDoc = JsonDocument.Parse(await caseResp.Content.ReadAsStringAsync());
        var attemptId = caseDoc.RootElement.GetProperty("cases")[0].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;

        // Add normal unit log + sensitive unit XML report (unit agents cannot attach browser traces)
        var addLogResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases/U01/attempts/{attemptId}/evidence", new
        {
            requestId = "req-exp-ev-1",
            kind = "log",
            fileName = "result.log",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Authorization: Bearer secret123\nOK"))
        });
        Assert.Equal(HttpStatusCode.Created, addLogResp.StatusCode);

        var addSensitiveResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases/U01/attempts/{attemptId}/evidence", new
        {
            requestId = "req-exp-ev-2",
            kind = "report",
            fileName = "raw-report.xml",
            contentType = "application/xml",
            isSensitive = true,
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("<TestRun><Note>raw sensitive report</Note></TestRun>"))
        });
        Assert.Equal(HttpStatusCode.Created, addSensitiveResp.StatusCode);

        // HTML export
        var htmlExportResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/export", new
        {
            format = "html",
            scope = "run"
        });
        Assert.Equal(HttpStatusCode.OK, htmlExportResp.StatusCode);
        using var htmlExportDoc = JsonDocument.Parse(await htmlExportResp.Content.ReadAsStringAsync());
        var htmlExportId = htmlExportDoc.RootElement.GetProperty("exportId").GetString()!;
        var htmlFilePath = htmlExportDoc.RootElement.GetProperty("localPath").GetString()!;

        var exportsRoot = Path.GetFullPath(Path.Combine(_factory.DataDirectory, "exports"));
        Assert.StartsWith(exportsRoot, Path.GetFullPath(htmlFilePath), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(htmlFilePath));

        var htmlDownload = await _client.GetStringAsync($"/api/exports/{htmlExportId}");
        Assert.DoesNotContain("<script>alert('xss')</script>", htmlDownload);
        Assert.Contains("&lt;script&gt;", htmlDownload);
        Assert.DoesNotContain("secret123", htmlDownload);

        // ZIP export (default excludes sensitive trace)
        var zipExportResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/export", new
        {
            format = "zip",
            scope = "run"
        });
        Assert.Equal(HttpStatusCode.OK, zipExportResp.StatusCode);
        using var zipExportDoc = JsonDocument.Parse(await zipExportResp.Content.ReadAsStringAsync());
        var zipExportId = zipExportDoc.RootElement.GetProperty("exportId").GetString()!;
        Assert.True(zipExportDoc.RootElement.GetProperty("warnings").GetArrayLength() > 0);

        var zipBytes = await _client.GetByteArrayAsync($"/api/exports/{zipExportId}");
        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
        var entryNames = archive.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("index.html", entryNames);
        Assert.Contains("manifest.json", entryNames);
        Assert.Contains("results.json", entryNames);
        Assert.DoesNotContain(entryNames, name => name.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(name));
        Assert.DoesNotContain(entryNames, name => name.EndsWith("raw-report.xml", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entryNames, name => name.EndsWith("result.log", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExportPathSafety_RejectsPathTraversalAttempts()
    {
        // Reject traversal in ticketId / projectId
        var badTicketResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = "req-bad-ticket",
            projectId = "../escape",
            ticketId = "../../etc/passwd",
            title = "Traversal attempt",
            environment = "http://localhost:5173"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badTicketResp.StatusCode);

        // Create valid run, then reject traversal in artifact fileName
        var validRunResp = await _client.PostAsJsonAsync("/api/runs", new
        {
            requestId = "req-safe-run",
            projectId = "safe-proj",
            ticketId = "SAFE-1",
            title = "Safe run",
            environment = "http://localhost:5173"
        });
        Assert.Equal(HttpStatusCode.Created, validRunResp.StatusCode);
        using var runDoc = JsonDocument.Parse(await validRunResp.Content.ReadAsStringAsync());
        var runId = runDoc.RootElement.GetProperty("runId").GetString()!;

        var caseResp = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases", new
        {
            requestId = "req-safe-cases",
            cases = new[]
            {
                new { caseId = "U01", type = "unit", acIds = Array.Empty<string>(), title = "Case 1", expected = "Pass" }
            }
        });
        caseResp.EnsureSuccessStatusCode();
        using var caseDoc = JsonDocument.Parse(await caseResp.Content.ReadAsStringAsync());
        var attemptId = caseDoc.RootElement.GetProperty("cases")[0].GetProperty("attempts")[0].GetProperty("attemptId").GetString()!;

        var traversalArtifact = await _client.PostAsJsonAsync($"/api/runs/{runId}/cases/U01/attempts/{attemptId}/evidence", new
        {
            requestId = "req-traversal-file",
            kind = "log",
            fileName = "../../outside.txt",
            contentType = "text/plain",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("bad"))
        });
        Assert.Equal(HttpStatusCode.BadRequest, traversalArtifact.StatusCode);

        // Traversal on export download endpoint is rejected
        var badExportDownload = await _client.GetAsync("/api/exports/..%2Fcasesnap-state.json");
        Assert.True(badExportDownload.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _factory.CleanupDirectory();
    }
}
