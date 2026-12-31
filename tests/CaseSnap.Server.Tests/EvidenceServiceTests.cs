using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class EvidenceServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly CaseSnapOptions _options;
    private readonly JsonDataStore _store;

    public EvidenceServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "casesnap-ev-svc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _options = new CaseSnapOptions
        {
            DataDirectory = _tempDir,
            BaseUrl = "http://localhost:5278",
            MaxArtifactSizeBytes = 65536
        };
        _store = new JsonDataStore(
            Microsoft.Extensions.Options.Options.Create(_options),
            new TestHostEnvironment(_tempDir));
    }

    private sealed class TestHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "CaseSnap.Server.Tests";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private async Task<TestRun> SeedRunAsync(
        string runId = "R001",
        string status = RunStatuses.Running,
        string verdict = RunVerdicts.Pending,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? completedAt = null)
    {
        var now = createdAt ?? DateTimeOffset.UtcNow;
        return await _store.WriteAsync(state =>
        {
            var run = new TestRun
            {
                RunId = runId,
                ProjectId = "ev-proj",
                TicketId = "AUTH-123",
                Title = "Account lockout <script>alert(1)</script>",
                Environment = "http://localhost:5173",
                Revision = "rev-42",
                Status = status,
                Verdict = verdict,
                PlanLocked = true,
                CreatedAt = now,
                UpdatedAt = completedAt ?? now,
                CompletedAt = completedAt,
                AcceptanceCriteria =
                [
                    new AcceptanceCriterion { Id = "AC-01", Description = "Lock after 5 failures" },
                    new AcceptanceCriterion { Id = "AC-02", Description = "Reject locked user" }
                ],
                Cases =
                [
                    new RunCase
                    {
                        CaseId = "U01",
                        Type = "unit",
                        AcIds = ["AC-01"],
                        Title = "Unit lockout check",
                        Expected = "Locks after 5 failures",
                        Source = "Agent reported",
                        Status = status == RunStatuses.Completed ? AttemptStatuses.Passed : AttemptStatuses.Pending,
                        Attempts =
                        [
                            new TestAttempt
                            {
                                AttemptId = "att-u01-1",
                                AttemptNumber = 1,
                                Status = status == RunStatuses.Completed ? AttemptStatuses.Passed : AttemptStatuses.Pending,
                                Source = "Agent reported",
                                Expected = "Locks after 5 failures",
                                Summary = "Passed with Authorization: Bearer unit-secret-token",
                                Actual = "password=HiddenActualPassword",
                                Diagnostics = ["Cookie: session=super-secret-cookie"],
                                IsClosed = status == RunStatuses.Completed,
                                CreatedAt = now,
                                CompletedAt = completedAt
                            }
                        ]
                    },
                    new RunCase
                    {
                        CaseId = "E01",
                        Type = "browser",
                        AcIds = ["AC-02"],
                        Title = "Browser locked login",
                        Expected = "Stays on /login",
                        PageId = "login",
                        Role = "guest",
                        Source = "casesnap-mcp",
                        Status = status == RunStatuses.Completed ? AttemptStatuses.Failed : AttemptStatuses.Pending,
                        Attempts =
                        [
                            new TestAttempt
                            {
                                AttemptId = "att-e01-1",
                                AttemptNumber = 1,
                                Status = status == RunStatuses.Completed ? AttemptStatuses.Failed : AttemptStatuses.Pending,
                                Source = "casesnap-mcp",
                                Expected = "Stays on /login",
                                Actual = "Redirected to /dashboard?token=leak-in-url",
                                FailedStep = "url /login",
                                IsClosed = status == RunStatuses.Completed,
                                CreatedAt = now,
                                CompletedAt = completedAt
                            }
                        ]
                    }
                ]
            };
            state.Runs[runId] = run;
            return run;
        });
    }

    private async Task<EvidenceArtifact> SeedBrowserArtifactDirectAsync(
        string runId,
        string caseId,
        string attemptId,
        string kind,
        string fileName,
        string contentType,
        byte[] bytes,
        bool isSensitive,
        DateTimeOffset? createdAt = null)
    {
        return await _store.WriteAsync(async state =>
        {
            var run = state.Runs[runId];
            var testCase = run.Cases.First(c => c.CaseId == caseId);
            var attempt = testCase.Attempts.First(a => a.AttemptId == attemptId);
            var artId = $"art-{Guid.NewGuid():N}";
            var rel = await _store.WriteArtifactFileAtomicAsync(
                run.ProjectId, runId, "browser", caseId, attempt.AttemptNumber, artId, fileName, bytes);
            var artifact = new EvidenceArtifact
            {
                ArtifactId = artId,
                RunId = runId,
                CaseId = caseId,
                AttemptId = attemptId,
                Kind = kind,
                FileName = fileName,
                ContentType = contentType,
                RelativePath = rel,
                SizeBytes = bytes.LongLength,
                Sha256 = PathSafety.ComputeSha256Hex(bytes),
                IsSensitive = isSensitive,
                CreatedAt = createdAt ?? DateTimeOffset.UtcNow
            };
            attempt.Artifacts.Add(artifact);
            return artifact;
        });
    }

    private static byte[] CreateValidPngWithSecretTextChunk(int width, int height, string secretText)
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        // IHDR: 8-bit RGB (colorType = 2)
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        WriteChunk(ms, "IHDR", ihdr);

        // tEXt chunk embedding a secret
        var textBytes = Encoding.Latin1.GetBytes($"Comment\0{secretText}");
        WriteChunk(ms, "tEXt", textBytes);

        // IDAT: solid bright green pixels (filter byte 0 per row)
        using var rawRows = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            rawRows.WriteByte(0); // filter: None
            for (var x = 0; x < width; x++)
            {
                rawRows.WriteByte(20);  // R
                rawRows.WriteByte(220); // G
                rawRows.WriteByte(40);  // B
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            rawRows.Position = 0;
            rawRows.CopyTo(zlib);
        }

        WriteChunk(ms, "IDAT", compressed.ToArray());
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        stream.Write(len);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        // IEEE CRC32 over type + data
        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var arr in new[] { a, b })
        {
            foreach (var bt in arr)
            {
                crc ^= bt;
                for (var i = 0; i < 8; i++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }
        }
        return ~crc;
    }

    [Fact]
    public async Task Evidence_Idempotency_ReplaysSameRequestIdAndRejectsDifferentPayload()
    {
        await SeedRunAsync("R001");
        var req = new AddEvidenceRequest(
            RequestId: "req-idem-1",
            Kind: "log",
            FileName: "pytest.log",
            ContentType: "text/plain",
            ContentBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes("2 passed")));

        var first = await EvidenceService.Evidence("R001", "U01", "att-u01-1", req, _store, _options);
        var replay = await EvidenceService.Evidence("R001", "U01", "att-u01-1", req, _store, _options);

        Assert.Equal(first.ArtifactId, replay.ArtifactId);
        Assert.Equal(first.Sha256, replay.Sha256);

        var count = await _store.ReadAsync(s => s.Runs["R001"].Cases[0].Attempts[0].Artifacts.Count);
        Assert.Equal(1, count);

        var conflicting = req with { ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("different content")) };
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EvidenceService.Evidence("R001", "U01", "att-u01-1", conflicting, _store, _options));
        Assert.Equal(409, ex.StatusCode);
    }

    [Fact]
    public async Task Evidence_RejectsUnitAgentAttachingBrowserResultsAndUntrustedMimeOrBinary()
    {
        await SeedRunAsync("R001");

        // 1. Browser cases accept supplemental text diagnostics, but the runner owns media.
        var browserSupplement = await EvidenceService.Evidence(
            "R001", "E01", "att-e01-1",
            new AddEvidenceRequest("req-b1", "log", "supplement.log", "text/plain", ContentText: "redirect observed"),
            _store, _options);
        Assert.Equal("log", browserSupplement.Kind);
        Assert.Contains("supplement", browserSupplement.FileName, StringComparison.OrdinalIgnoreCase);

        // 2. Reject browser-only kinds (screenshot, trace, video) on a unit case
        foreach (var forbiddenKind in new[] { "screenshot", "trace", "video" })
        {
            var kindEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
                EvidenceService.Evidence(
                    "R001", "U01", "att-u01-1",
                    new AddEvidenceRequest($"req-k-{forbiddenKind}", forbiddenKind, "unit.log", "text/plain", ContentText: "ok"),
                    _store, _options));
            Assert.True(kindEx.StatusCode is 400 or 403);
        }

        // 3. Reject PNG bytes disguised as kind="log" + fileName="unit.log" + contentType="text/plain"
        var pngBytes = CreateValidPngWithSecretTextChunk(8, 8, "not-a-log");
        var disguisedEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EvidenceService.Evidence(
                "R001", "U01", "att-u01-1",
                new AddEvidenceRequest("req-png-disguise", "log", "unit.log", "text/plain", Convert.ToBase64String(pngBytes)),
                _store, _options));
        Assert.Equal(400, disguisedEx.StatusCode);

        // 4. Reject unsafe extension (.html / .png / .zip)
        var htmlExtEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EvidenceService.Evidence(
                "R001", "U01", "att-u01-1",
                new AddEvidenceRequest("req-html-ext", "report", "xss.html", "text/html", ContentText: "<script>alert(1)</script>"),
                _store, _options));
        Assert.Equal(400, htmlExtEx.StatusCode);

        // 5. Do not trust spoofed MIME type (agent sends text/html for JSON report)
        var spoofedResp = await EvidenceService.Evidence(
            "R001", "U01", "att-u01-1",
            new AddEvidenceRequest("req-json-spoof", "log", "results.json", "text/html", ContentText: "{\"passed\": 3}"),
            _store, _options);
        var storedArtifact = await _store.ReadAsync(s => s.Runs["R001"].Cases[0].Attempts[0].Artifacts.Single(a => a.ArtifactId == spoofedResp.ArtifactId));
        Assert.Equal("application/json; charset=utf-8", storedArtifact.ContentType);
        Assert.Equal("report", storedArtifact.Kind);
    }

    [Fact]
    public async Task Delete_RequiresClosedRun_ClearsPreviews_AndGuardsActiveWrites()
    {
        await SeedRunAsync("R001", status: RunStatuses.Running, verdict: RunVerdicts.Pending);
        await EvidenceService.Evidence(
            "R001", "U01", "att-u01-1",
            new AddEvidenceRequest("req-del-1", "log", "unit.log", "text/plain", ContentText: "Visible log preview line"),
            _store, _options);

        // Active run cannot be deleted
        var activeEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EvidenceService.Delete("R001", confirm: true, _store));
        Assert.Equal(409, activeEx.StatusCode);

        // Close the run
        await _store.WriteAsync(state =>
        {
            var r = state.Runs["R001"];
            r.Status = RunStatuses.Completed;
            r.Verdict = RunVerdicts.Failed;
            r.CompletedAt = DateTimeOffset.UtcNow;
            return true;
        });

        // Active write/export lease blocks deletion even on a closed run
        using (EvidenceActiveWriteGuard.AcquireWriteLease("R001"))
        {
            var busyEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
                EvidenceService.Delete("R001", confirm: true, _store));
            Assert.Equal(409, busyEx.StatusCode);
        }

        // Confirmed delete removes files AND purges previews while keeping history & verdict
        var del = await EvidenceService.Delete("R001", confirm: true, _store);
        Assert.True(del.Deleted);
        Assert.Equal(1, del.FileCount);
        Assert.True(del.EvidenceIncomplete);

        var runAfter = await _store.ReadAsync(s => s.Runs["R001"]);
        Assert.Equal(RunVerdicts.Failed, runAfter.Verdict);
        var art = runAfter.Cases[0].Attempts[0].Artifacts[0];
        Assert.True(art.IsDeleted);
        Assert.Equal(string.Empty, art.Preview);
        Assert.False(File.Exists(_store.ResolveDataFile(art.RelativePath)));

        var view = EvidenceService.EvidenceView(runAfter);
        Assert.True(view.EvidenceIncomplete);
        Assert.Contains("Bằng chứng không còn đầy đủ", view.Warning ?? string.Empty);
        Assert.Equal(string.Empty, view.Cases[0].Attempts[0].Artifacts[0].Preview);
        Assert.Equal(EvidenceStates.Deleted, view.Cases[0].Attempts[0].EvidenceState);
    }

    [Fact]
    public async Task Export_RedactsSecretsAcrossAllOutputsIncludingZipBytes_AndInlinesMaskedScreenshots()
    {
        await SeedRunAsync("R001", status: RunStatuses.Completed, verdict: RunVerdicts.Failed, completedAt: DateTimeOffset.UtcNow);

        var secretLog = """
            Authorization: Bearer top-secret-bearer-999
            {"password": "JsonSecretPassword!", "api_key": "sk-secret-key-888"}
            Cookie: auth_session=cookie-secret-777
            URL: http://localhost:5173/cb?token=query-secret-666
            OK: 1 test passed
            """;
        await EvidenceService.Evidence(
            "R001", "U01", "att-u01-1",
            new AddEvidenceRequest("req-red-1", "log", "unit.log", "text/plain", ContentText: secretLog),
            _store, _options);

        var rawPng = CreateValidPngWithSecretTextChunk(32, 32, "PNG_METADATA_SECRET_555");
        await SeedBrowserArtifactDirectAsync(
            "R001", "E01", "att-e01-1",
            "screenshot", "fail.png", "image/png", rawPng, isSensitive: false);
        await SeedBrowserArtifactDirectAsync(
            "R001", "E01", "att-e01-1",
            "trace", "fail-trace.zip", "application/zip", Encoding.UTF8.GetBytes("raw-trace-secret-data"), isSensitive: true);

        // 1. HTML export
        var htmlRes = await EvidenceService.Export("R001", new ExportReportRequest("html", "run"), _store);
        var htmlText = await File.ReadAllTextAsync(htmlRes.LocalPath);
        Assert.DoesNotContain("top-secret-bearer-999", htmlText);
        Assert.DoesNotContain("JsonSecretPassword!", htmlText);
        Assert.DoesNotContain("sk-secret-key-888", htmlText);
        Assert.DoesNotContain("cookie-secret-777", htmlText);
        Assert.DoesNotContain("query-secret-666", htmlText);
        Assert.DoesNotContain("unit-secret-token", htmlText);
        Assert.DoesNotContain("HiddenActualPassword", htmlText);
        Assert.DoesNotContain("super-secret-cookie", htmlText);
        Assert.DoesNotContain("leak-in-url", htmlText);
        Assert.DoesNotContain("<script>alert(1)</script>", htmlText);

        // Must contain inline masked PNG screenshot
        var imgMatch = Regex.Match(htmlText, @"data:image/png;base64,([A-Za-z0-9+/=]+)");
        Assert.True(imgMatch.Success, "HTML export must inline masked PNG screenshots.");
        var inlinedPngBytes = Convert.FromBase64String(imgMatch.Groups[1].Value);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, inlinedPngBytes[..8]);
        Assert.DoesNotContain("PNG_METADATA_SECRET_555", Encoding.Latin1.GetString(inlinedPngBytes));
        Assert.NotEqual(rawPng, inlinedPngBytes);

        // 2. ZIP export (default excludes sensitive trace; redacts ALL ZIP entry bytes)
        var zipRes = await EvidenceService.Export("R001", new ExportReportRequest("zip", "run"), _store);
        using var zip = ZipFile.OpenRead(zipRes.LocalPath);
        Assert.Equal(zipRes.FileCount, zip.Entries.Count);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.EndsWith("fail-trace.zip", StringComparison.OrdinalIgnoreCase));

        foreach (var entry in zip.Entries)
        {
            using var es = entry.Open();
            using var ms = new MemoryStream();
            await es.CopyToAsync(ms);
            var bytes = ms.ToArray();
            var asLatin1 = Encoding.Latin1.GetString(bytes);
            Assert.DoesNotContain("top-secret-bearer-999", asLatin1);
            Assert.DoesNotContain("JsonSecretPassword!", asLatin1);
            Assert.DoesNotContain("sk-secret-key-888", asLatin1);
            Assert.DoesNotContain("cookie-secret-777", asLatin1);
            Assert.DoesNotContain("query-secret-666", asLatin1);
            Assert.DoesNotContain("unit-secret-token", asLatin1);
            Assert.DoesNotContain("HiddenActualPassword", asLatin1);
            Assert.DoesNotContain("super-secret-cookie", asLatin1);
            Assert.DoesNotContain("leak-in-url", asLatin1);
            Assert.DoesNotContain("PNG_METADATA_SECRET_555", asLatin1);
        }

        // Verify manifest.json hashes and counts match EVERY non-manifest ZIP entry
        var manifestEntry = zip.GetEntry("manifest.json");
        Assert.NotNull(manifestEntry);
        using var manifestDoc = JsonDocument.Parse(manifestEntry!.Open());
        Assert.Equal(zip.Entries.Count, manifestDoc.RootElement.GetProperty("fileCount").GetInt32());

        var filesArr = manifestDoc.RootElement.GetProperty("files");
        Assert.Equal(zip.Entries.Count - 1, filesArr.GetArrayLength());
        foreach (var fileElem in filesArr.EnumerateArray())
        {
            var path = fileElem.GetProperty("path").GetString()!;
            var expectedSize = fileElem.GetProperty("sizeBytes").GetInt64();
            var expectedSha = fileElem.GetProperty("sha256").GetString()!;
            var entry = zip.GetEntry(path);
            Assert.NotNull(entry);
            using var ms = new MemoryStream();
            await entry!.Open().CopyToAsync(ms);
            var actualBytes = ms.ToArray();
            Assert.Equal(expectedSize, actualBytes.LongLength);
            Assert.Equal(expectedSha, PathSafety.ComputeSha256Hex(actualBytes));
        }
    }

    [Fact]
    public async Task Export_RetryAttemptsProduceUniqueSafeZipPaths_AndRespectsScopes()
    {
        await SeedRunAsync("R001", status: RunStatuses.Completed, verdict: RunVerdicts.Failed, completedAt: DateTimeOffset.UtcNow);
        // Add second retry attempt to E01 with the SAME screenshot filename
        await _store.WriteAsync(state =>
        {
            var e01 = state.Runs["R001"].Cases.First(c => c.CaseId == "E01");
            e01.Attempts.Add(new TestAttempt
            {
                AttemptId = "att-e01-2",
                AttemptNumber = 2,
                Status = AttemptStatuses.Failed,
                Source = "casesnap-mcp",
                Expected = "Stays on /login",
                Actual = "Still redirected",
                IsClosed = true
            });
            return true;
        });

        var png1 = CreateValidPngWithSecretTextChunk(16, 16, "a1");
        var png2 = CreateValidPngWithSecretTextChunk(16, 16, "a2");
        await SeedBrowserArtifactDirectAsync("R001", "E01", "att-e01-1", "screenshot", "fail.png", "image/png", png1, false);
        await SeedBrowserArtifactDirectAsync("R001", "E01", "att-e01-2", "screenshot", "fail.png", "image/png", png2, false);

        // Scope = "failed" should include only E01 (both retry screenshots with unique paths) while keeping run verdict
        var zipRes = await EvidenceService.Export("R001", new ExportReportRequest("zip", "failed"), _store);
        using var zip = ZipFile.OpenRead(zipRes.LocalPath);
        var names = zip.Entries.Select(e => e.FullName).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var pngEntries = names.Where(n => n.EndsWith("fail.png", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(2, pngEntries.Count);
        Assert.Contains(pngEntries, n => n.Contains("attempt-1", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(pngEntries, n => n.Contains("attempt-2", StringComparison.OrdinalIgnoreCase));

        using var resultsDoc = JsonDocument.Parse(zip.GetEntry("results.json")!.Open());
        Assert.Equal(RunVerdicts.Failed, resultsDoc.RootElement.GetProperty("verdict").GetString());
        Assert.Equal(1, resultsDoc.RootElement.GetProperty("cases").GetArrayLength());
        Assert.Equal("E01", resultsDoc.RootElement.GetProperty("cases")[0].GetProperty("caseId").GetString());
    }

    [Fact]
    public async Task Export_OnlyWebUserCanIncludeSensitive_McpDirectCallIsRejected()
    {
        await SeedRunAsync("R001", status: RunStatuses.Completed, verdict: RunVerdicts.Failed, completedAt: DateTimeOffset.UtcNow);
        await SeedBrowserArtifactDirectAsync(
            "R001", "E01", "att-e01-1",
            "trace", "trace.zip", "application/zip", Encoding.UTF8.GetBytes("PK\x03\x04trace"), isSensitive: true);

        // Non-web / MCP call with IncludeSensitive = true MUST be rejected
        var ex = await Assert.ThrowsAsync<DomainValidationException>(() =>
            EvidenceService.Export("R001", new ExportReportRequest("zip", "run", IncludeSensitive: true), _store));
        Assert.Equal(403, ex.StatusCode);

        // Local web endpoint via MapCaseSnapEvidence ALLOWS IncludeSensitive = true
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = _tempDir,
            ["CaseSnap:RetentionEnabled"] = "false"
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection("CaseSnap"));
        builder.Services.AddSingleton(_store);

        await using var app = builder.Build();
        app.MapCaseSnapEvidence();
        await app.StartAsync();

        using var client = app.GetTestClient();
        var webResp = await client.PostAsJsonAsync("/api/runs/R001/export", new
        {
            format = "zip",
            scope = "run",
            includeSensitive = true
        });
        Assert.Equal(HttpStatusCode.OK, webResp.StatusCode);
        using var doc = JsonDocument.Parse(await webResp.Content.ReadAsStringAsync());
        var exportId = doc.RootElement.GetProperty("exportId").GetString()!;
        var zipBytes = await client.GetByteArrayAsync($"/api/exports/{exportId}");
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        Assert.Contains(zip.Entries, e => e.FullName.EndsWith("trace.zip", StringComparison.OrdinalIgnoreCase));

        await app.StopAsync();
    }

    [Fact]
    public async Task Retention_SweepsOldClosedRuns_SkipsActiveAndLockedWrites_AndRegistersViaAppLifetime()
    {
        var oldTime = DateTimeOffset.UtcNow.AddDays(-45);
        await SeedRunAsync("R001", status: RunStatuses.Completed, verdict: RunVerdicts.Passed, createdAt: oldTime, completedAt: oldTime);
        await SeedRunAsync("R002", status: RunStatuses.Running, verdict: RunVerdicts.Pending, createdAt: oldTime);
        await SeedRunAsync("R003", status: RunStatuses.Completed, verdict: RunVerdicts.Passed, createdAt: oldTime, completedAt: oldTime);

        await EvidenceService.Evidence("R001", "U01", "att-u01-1", new AddEvidenceRequest("r1", "log", "old.log", "text/plain", ContentText: "old log"), _store, _options);
        await EvidenceService.Evidence("R002", "U01", "att-u01-1", new AddEvidenceRequest("r2", "log", "active.log", "text/plain", ContentText: "active log"), _store, _options);
        await EvidenceService.Evidence("R003", "U01", "att-u01-1", new AddEvidenceRequest("r3", "log", "busy.log", "text/plain", ContentText: "busy log"), _store, _options);

        // Backdate artifact CreatedAt to match oldTime
        await _store.WriteAsync(state =>
        {
            foreach (var r in state.Runs.Values)
            {
                foreach (var a in r.Cases.SelectMany(c => c.Attempts).SelectMany(at => at.Artifacts))
                {
                    a.CreatedAt = oldTime;
                }
            }
            return true;
        });

        RetentionSweepResult sweep;
        using (EvidenceActiveWriteGuard.AcquireWriteLease("R003"))
        {
            sweep = await EvidenceRetention.RunRetentionSweepAsync(_store, TimeSpan.FromDays(30));
        }

        Assert.Equal(1, sweep.SweptRuns);
        Assert.Equal(1, sweep.DeletedArtifacts);
        Assert.Equal(2, sweep.SkippedActiveRuns); // R002 (Running) + R003 (active write lease)

        var r1Art = await _store.ReadAsync(s => s.Runs["R001"].Cases[0].Attempts[0].Artifacts[0]);
        var r2Art = await _store.ReadAsync(s => s.Runs["R002"].Cases[0].Attempts[0].Artifacts[0]);
        var r3Art = await _store.ReadAsync(s => s.Runs["R003"].Cases[0].Attempts[0].Artifacts[0]);

        Assert.True(r1Art.IsDeleted);
        Assert.Equal(string.Empty, r1Art.Preview);
        Assert.False(File.Exists(_store.ResolveDataFile(r1Art.RelativePath)));

        Assert.False(r2Art.IsDeleted);
        Assert.True(File.Exists(_store.ResolveDataFile(r2Art.RelativePath)));

        Assert.False(r3Art.IsDeleted);
        Assert.True(File.Exists(_store.ResolveDataFile(r3Art.RelativePath)));

        // Now verify automatic sweep via app lifetime when R003 is no longer locked
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = _tempDir,
            ["CaseSnap:RetentionEnabled"] = "true",
            ["CaseSnap:RetentionDays"] = "30",
            ["CaseSnap:RetentionSweepIntervalSeconds"] = "1"
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection("CaseSnap"));
        builder.Services.AddSingleton(_store);

        await using var app = builder.Build();
        app.MapCaseSnapEvidence();
        await app.StartAsync();

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var deleted = await _store.ReadAsync(s => s.Runs["R003"].Cases[0].Attempts[0].Artifacts[0].IsDeleted);
            if (deleted) break;
            await Task.Delay(100);
        }

        Assert.True(await _store.ReadAsync(s => s.Runs["R003"].Cases[0].Attempts[0].Artifacts[0].IsDeleted));
        await app.StopAsync();
    }

    [Fact]
    public async Task MapCaseSnapEvidence_AllRestRoutes_WorkEndToEndAndKeepStateFreeOfBinaryBase64()
    {
        await SeedRunAsync("R010", status: RunStatuses.Running, verdict: RunVerdicts.Pending);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = _tempDir,
            ["CaseSnap:MaxArtifactSizeBytes"] = "65536",
            ["CaseSnap:RetentionEnabled"] = "false"
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection("CaseSnap"));
        builder.Services.AddSingleton(_store);

        await using var app = builder.Build();
        app.MapCaseSnapEvidence();
        await app.StartAsync();
        using var client = app.GetTestClient();

        // 1. Add unit evidence via REST
        var secretPayload = "Authorization: Bearer rest-secret-token\n{\"password\": \"RestPwd123\"}\nPASS";
        var addResp = await client.PostAsJsonAsync("/api/runs/R010/cases/U01/attempts/att-u01-1/evidence", new
        {
            requestId = "req-rest-1",
            kind = "log",
            fileName = "rest.log",
            contentType = "text/html",
            contentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secretPayload))
        });
        Assert.Equal(HttpStatusCode.Created, addResp.StatusCode);
        using var addDoc = JsonDocument.Parse(await addResp.Content.ReadAsStringAsync());
        var artId = addDoc.RootElement.GetProperty("artifactId").GetString()!;

        // 2. Content download redacts secrets and sets nosniff
        var contentResp = await client.GetAsync($"/api/runs/R010/evidence/artifacts/{artId}/content");
        Assert.Equal(HttpStatusCode.OK, contentResp.StatusCode);
        Assert.Equal("nosniff", contentResp.Headers.GetValues("X-Content-Type-Options").Single());
        var contentBody = await contentResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("rest-secret-token", contentBody);
        Assert.DoesNotContain("RestPwd123", contentBody);

        // 3. Query filtered evidence view
        var filteredViewResp = await client.GetAsync($"/api/runs/R010/evidence?caseId=U01&artifactId={artId}");
        Assert.Equal(HttpStatusCode.OK, filteredViewResp.StatusCode);
        using var fvDoc = JsonDocument.Parse(await filteredViewResp.Content.ReadAsStringAsync());
        Assert.Equal(1, fvDoc.RootElement.GetProperty("cases").GetArrayLength());
        Assert.Equal("U01", fvDoc.RootElement.GetProperty("cases")[0].GetProperty("caseId").GetString());

        // 4. Partial export while run is still Running sets isPartial=true + "Chưa hoàn tất"
        var partialExportResp = await client.PostAsJsonAsync("/api/runs/R010/export", new
        {
            format = "html",
            scope = "case",
            caseIds = new[] { "U01" }
        });
        Assert.Equal(HttpStatusCode.OK, partialExportResp.StatusCode);
        using var peDoc = JsonDocument.Parse(await partialExportResp.Content.ReadAsStringAsync());
        Assert.True(peDoc.RootElement.GetProperty("isPartial").GetBoolean());
        var peId = peDoc.RootElement.GetProperty("exportId").GetString()!;
        var peHtml = await client.GetStringAsync($"/api/exports/{peId}");
        Assert.Contains("Chưa hoàn tất", peHtml);

        // 5. Agent header on web export with includeSensitive=true is rejected (403)
        using var agentExportReq = new HttpRequestMessage(HttpMethod.Post, "/api/runs/R010/export")
        {
            Content = JsonContent.Create(new { format = "zip", scope = "run", includeSensitive = true })
        };
        agentExportReq.Headers.Add("X-CaseSnap-Caller", "agent");
        var agentExportResp = await client.SendAsync(agentExportReq);
        Assert.Equal(HttpStatusCode.Forbidden, agentExportResp.StatusCode);

        // 6. Export path traversal rejected
        var badExportResp = await client.GetAsync("/api/exports/..%2Fstate.json");
        Assert.True(badExportResp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);

        // 7. Confirmed delete rejected while Running (409), succeeds after closing run
        var delActiveResp = await client.DeleteAsync("/api/runs/R010/evidence?confirm=true");
        Assert.Equal(HttpStatusCode.Conflict, delActiveResp.StatusCode);

        await _store.WriteAsync(s =>
        {
            s.Runs["R010"].Status = RunStatuses.Completed;
            s.Runs["R010"].Verdict = RunVerdicts.Passed;
            s.Runs["R010"].CompletedAt = DateTimeOffset.UtcNow;
            return true;
        });

        var delClosedResp = await client.DeleteAsync("/api/runs/R010/evidence?confirm=true");
        Assert.Equal(HttpStatusCode.OK, delClosedResp.StatusCode);

        var goneResp = await client.GetAsync($"/api/runs/R010/evidence/artifacts/{artId}/content");
        Assert.Equal(HttpStatusCode.Gone, goneResp.StatusCode);

        // 8. Verify persisted store (SQLite db + wal or state.json) contains NO raw base64 binary payload or unredacted secrets
        var dbPath = Path.Combine(_tempDir, "casesnap-mcp.db");
        var stateJsonPath = Path.Combine(_tempDir, "state.json");
        var storeFile = File.Exists(dbPath) ? dbPath : stateJsonPath;
        Assert.True(File.Exists(storeFile), "Expected persisted store file in temp directory.");
        var storeChunks = new StringBuilder();
        foreach (var candidate in new[] { storeFile, storeFile + "-wal" }.Where(File.Exists))
        {
            using var fs = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var ms = new MemoryStream();
            await fs.CopyToAsync(ms);
            storeChunks.Append(Encoding.Latin1.GetString(ms.ToArray()));
        }
        var storeRaw = storeChunks.ToString();
        Assert.DoesNotContain("rest-secret-token", storeRaw);
        Assert.DoesNotContain("RestPwd123", storeRaw);
        Assert.DoesNotContain("contentBase64", storeRaw, StringComparison.OrdinalIgnoreCase);

        await app.StopAsync();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup file locks.
        }
    }
}
