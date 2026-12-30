using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace CaseSnap.Server.Services;

public static class EvidenceService
{
    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions CompactCamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static T MapCaseSnapEvidence<T>(this T app) where T : IEndpointRouteBuilder
    {
        EvidenceRetention.RegisterWithLifetime(app.ServiceProvider);

        app.MapGet("/api/runs/{id}/evidence", async (
            string id,
            string? caseId,
            string? attemptId,
            int? attempt,
            string? artifactId,
            JsonDataStore s) =>
        {
            var run = await s.ReadAsync(x => x.Runs.GetValueOrDefault(id));
            return run is null
                ? Results.NotFound()
                : Results.Ok(EvidenceView(run, caseId, attemptId, attempt, artifactId));
        });

        app.MapPost("/api/runs/{id}/cases/{cid}/attempts/{aid}/evidence", async (
            string id,
            string cid,
            string aid,
            AddEvidenceRequest q,
            JsonDataStore s,
            IOptions<CaseSnapOptions> o) =>
            await SafeAsync(async () =>
                Results.Created(
                    $"/api/runs/{id}/evidence",
                    await Evidence(id, cid, aid, q, s, o.Value))));

        app.MapGet("/api/runs/{id}/evidence/artifacts/{aid}/content", async (
            string id,
            string aid,
            HttpContext ctx,
            JsonDataStore s) =>
            await SafeAsync(async () =>
            {
                var artifact = await s.ReadAsync(x => x.Runs.GetValueOrDefault(id)?
                    .Cases.SelectMany(c => c.Attempts.Concat(c.DiagnosticReplays))
                    .SelectMany(a => a.Artifacts)
                    .FirstOrDefault(a => a.ArtifactId == aid));

                if (artifact is null || artifact.IsDeleted)
                {
                    return Results.StatusCode(StatusCodes.Status410Gone);
                }

                var path = s.ResolveDataFile(artifact.RelativePath);
                if (!File.Exists(path))
                {
                    return Results.StatusCode(StatusCodes.Status410Gone);
                }

                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                var rawBytes = await File.ReadAllBytesAsync(path, ctx.RequestAborted);

                if (EvidenceRedactor.IsTextArtifact(artifact))
                {
                    var text = Encoding.UTF8.GetString(rawBytes);
                    var redacted = EvidenceRedactor.Redact(text);
                    return Results.File(
                        Encoding.UTF8.GetBytes(redacted),
                        artifact.ContentType,
                        artifact.FileName);
                }

                return artifact.Kind == "video"
                    ? Results.File(rawBytes, artifact.ContentType, enableRangeProcessing: true)
                    : Results.File(rawBytes, artifact.ContentType, artifact.FileName);
            }));

        app.MapDelete("/api/runs/{id}/evidence", async (
            string id,
            bool? confirm,
            JsonDataStore s) =>
            await SafeAsync(async () => Results.Ok(await Delete(id, confirm == true, s))));

        app.MapPost("/api/runs/{id}/export", async (
            string id,
            ExportReportRequest q,
            HttpContext ctx,
            JsonDataStore s) =>
            await SafeAsync(async () =>
                Results.Ok(await Export(id, q, s, allowSensitive: IsLocalWebUserRequest(ctx)))));

        app.MapGet("/api/exports/{eid}", async (
            string eid,
            HttpContext ctx,
            JsonDataStore s) =>
            await SafeAsync(async () =>
            {
                var safeId = PathSafety.ValidateSafeId(eid, "exportId");
                var export = await s.ReadAsync(x => x.Exports.GetValueOrDefault(safeId));
                if (export is null)
                {
                    return Results.NotFound();
                }

                var path = s.ResolveExportFile(export.RelativePath);
                if (!File.Exists(path))
                {
                    return Results.NotFound();
                }

                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                var contentType = export.Format == "zip" ? "application/zip" : "text/html; charset=utf-8";
                return Results.File(path, contentType, export.FileName);
            }));

        return app;
    }

    public static async Task<AddEvidenceResponse> Evidence(
        string id,
        string cid,
        string aid,
        AddEvidenceRequest q,
        JsonDataStore s,
        CaseSnapOptions o)
    {
        if (q is null)
        {
            throw new DomainValidationException("Evidence request body is required.");
        }

        var payloadHash = ComputeEvidencePayloadHash(id, cid, aid, q);

        using var _ = EvidenceActiveWriteGuard.AcquireWriteLease(s.DataRoot, id);
        return await s.WriteAsync(async x =>
        {
            var r = NeedRun(x, id);

            if (!string.IsNullOrWhiteSpace(q.RequestId) &&
                x.IdempotencyRecords.TryGetValue(q.RequestId, out var existing))
            {
                if (!string.Equals(existing.Operation, "add_evidence", StringComparison.Ordinal) ||
                    !string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
                {
                    throw new DomainValidationException(
                        "requestId was already used with a different payload.", 409);
                }

                return JsonSerializer.Deserialize<AddEvidenceResponse>(existing.ResponseJson, CompactCamelJson)
                    ?? throw new DomainValidationException("Corrupted idempotency response.", 500);
            }

            if (r.Status == RunStatuses.Cancelled)
            {
                throw new DomainValidationException("Cannot attach evidence to a cancelled run.", 409);
            }

            var c = r.Cases.FirstOrDefault(z => z.CaseId.Equals(cid, StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainValidationException("Case not found.", 404);

            // Agents may only attach unit evidence; browser evidence is exclusively captured by casesnap-mcp's browser runner.
            if (!c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainValidationException(
                    "Browser case evidence can only be captured by the casesnap-mcp browser runner.", 403);
            }

            var a = c.Attempts.FirstOrDefault(z => z.AttemptId.Equals(aid, StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainValidationException("Attempt not found.", 404);

            var rawBytes = q.ContentBase64 is null
                ? Encoding.UTF8.GetBytes(q.ContentText ?? string.Empty)
                : Convert.FromBase64String(q.ContentBase64);

            if (rawBytes.LongLength > o.MaxArtifactSizeBytes)
            {
                throw new DomainValidationException("Artifact exceeds the configured size limit.", 413);
            }

            var validated = EvidenceRedactor.SniffAndValidateUnitEvidence(q.Kind, q.FileName, rawBytes);
            var (redactedText, wasRedacted) = EvidenceRedactor.RedactText(validated.DecodedText);
            var storedBytes = Encoding.UTF8.GetBytes(redactedText);

            var artId = $"art-{Guid.NewGuid():N}";
            var rel = await s.WriteArtifactFileAtomicAsync(
                r.ProjectId,
                r.RunId,
                "unit",
                c.CaseId,
                a.AttemptNumber,
                artId,
                validated.FileName,
                storedBytes);

            var artifact = new EvidenceArtifact
            {
                ArtifactId = artId,
                RunId = r.RunId,
                CaseId = c.CaseId,
                AttemptId = a.AttemptId,
                Kind = validated.Kind,
                FileName = validated.FileName,
                ContentType = validated.ContentType,
                RelativePath = rel,
                SizeBytes = storedBytes.LongLength,
                Sha256 = PathSafety.ComputeSha256Hex(storedBytes),
                IsSensitive = q.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(validated.Kind),
                Redacted = wasRedacted,
                Preview = redactedText[..Math.Min(4000, redactedText.Length)]
            };

            a.Artifacts.Add(artifact);
            Touch(r, "evidence.added", $"Evidence '{artifact.FileName}' added", c.CaseId, a.AttemptId);

            var evidenceState = ComputeAttemptEvidenceState(c, a);
            var response = new AddEvidenceResponse(
                artId,
                r.RunId,
                c.CaseId,
                a.AttemptId,
                artifact.Kind,
                artifact.FileName,
                artifact.SizeBytes,
                artifact.Sha256,
                artifact.IsSensitive,
                evidenceState,
                $"/api/runs/{r.RunId}/evidence/artifacts/{artId}/content");

            if (!string.IsNullOrWhiteSpace(q.RequestId))
            {
                x.IdempotencyRecords[q.RequestId] = new IdempotencyRecord
                {
                    RequestId = q.RequestId,
                    Operation = "add_evidence",
                    PayloadHash = payloadHash,
                    ResponseJson = JsonSerializer.Serialize(response, CompactCamelJson)
                };
            }

            return response;
        });
    }

    public static async Task<DeleteEvidenceResponse> Delete(string id, bool confirm, JsonDataStore s)
    {
        return await s.WriteAsync(x =>
        {
            var r = NeedRun(x, id);
            var liveArtifacts = r.Cases
                .SelectMany(c => c.Attempts.Concat(c.DiagnosticReplays))
                .SelectMany(a => a.Artifacts)
                .Where(a => !a.IsDeleted)
                .ToList();
            var totalBytes = liveArtifacts.Sum(a => a.SizeBytes);

            if (!confirm)
            {
                var msg = EvidenceRetention.IsRunClosed(r.Status)
                    ? "Confirmation required."
                    : "Run must be closed before evidence can be deleted.";
                return new DeleteEvidenceResponse(
                    r.RunId,
                    Deleted: false,
                    liveArtifacts.Count,
                    totalBytes,
                    r.EvidenceIncomplete,
                    DeletedAt: null,
                    msg);
            }

            if (!EvidenceRetention.IsRunClosed(r.Status))
            {
                throw new DomainValidationException(
                    $"Cannot delete evidence while run '{r.RunId}' is active ({r.Status}). Close or cancel the run first.",
                    409);
            }

            if (EvidenceActiveWriteGuard.HasActiveWrites(s.DataRoot, r.RunId) || EvidenceActiveWriteGuard.HasActiveWrites(r.RunId))
            {
                throw new DomainValidationException(
                    $"Cannot delete evidence while writes or exports are in progress for run '{r.RunId}'.",
                    409);
            }

            var now = DateTimeOffset.UtcNow;
            foreach (var artifact in liveArtifacts)
            {
                s.TryDeleteDataFile(artifact.RelativePath);
                artifact.IsDeleted = true;
                artifact.DeletedAt = now;
                artifact.Preview = string.Empty;
            }

            if (liveArtifacts.Count > 0)
            {
                r.EvidenceIncomplete = true;
                Touch(r, "evidence.deleted", $"Deleted {liveArtifacts.Count} evidence file(s); historical verdict preserved.");
            }

            return new DeleteEvidenceResponse(
                r.RunId,
                Deleted: true,
                liveArtifacts.Count,
                totalBytes,
                r.EvidenceIncomplete,
                now,
                "Evidence files and previews deleted; historical case results and verdict preserved.");
        });
    }

    public static Task<ExportReportResponse> Export(string id, ExportReportRequest q, JsonDataStore s) =>
        Export(id, q, s, allowSensitive: false);

    public static async Task<ExportReportResponse> Export(
        string id,
        ExportReportRequest q,
        JsonDataStore s,
        bool allowSensitive)
    {
        if (q is null)
        {
            throw new DomainValidationException("Export request body is required.");
        }

        var fmt = (q.Format ?? "html").Trim().ToLowerInvariant();
        if (fmt is not ("html" or "zip"))
        {
            throw new DomainValidationException("format must be html or zip.");
        }

        var scope = (q.Scope ?? "run").Trim().ToLowerInvariant();
        if (scope is not ("run" or "case" or "failed" or "filtered"))
        {
            throw new DomainValidationException("scope must be run, case, failed, or filtered.");
        }

        if (q.IncludeSensitive && !allowSensitive)
        {
            throw new DomainValidationException(
                "Only a user via the local web UI can include sensitive artifacts in exports.", 403);
        }

        using var _ = EvidenceActiveWriteGuard.AcquireWriteLease(s.DataRoot, id);

        // Read snapshot and build bytes BEFORE mutating state so export failures never affect run data.
        var run = await s.ReadAsync(x => NeedRun(x, id));
        var scopedCases = SelectScopedCases(run, scope, q.CaseIds);
        var includeSensitive = allowSensitive && q.IncludeSensitive;
        var exportId = $"exp-{Guid.NewGuid():N}";
        var exportedAt = DateTimeOffset.UtcNow;
        var isPartial = run.Status != RunStatuses.Completed;

        var warnings = new List<string>();
        if (isPartial)
        {
            warnings.Add($"Chưa hoàn tất: run is currently {run.Status}.");
        }
        if (run.EvidenceIncomplete)
        {
            warnings.Add("Bằng chứng không còn đầy đủ: some evidence files were deleted or are missing.");
        }

        var excludedSensitive = new List<object>();
        var missingArtifacts = new List<object>();
        var inlineScreenshots = new Dictionary<string, (string MimeType, string Base64, byte[] MaskedBytes)>(StringComparer.Ordinal);
        var zipArtifacts = new List<ZipArtifactEntry>();

        foreach (var testCase in scopedCases)
        {
            foreach (var attempt in testCase.Attempts.OrderBy(a => a.AttemptNumber))
            {
                foreach (var art in attempt.Artifacts)
                {
                    if (art.IsDeleted)
                    {
                        missingArtifacts.Add(new
                        {
                            artifactId = art.ArtifactId,
                            caseId = testCase.CaseId,
                            attemptId = attempt.AttemptId,
                            attemptNumber = attempt.AttemptNumber,
                            kind = art.Kind,
                            fileName = art.FileName,
                            reason = "deleted",
                            deletedAt = art.DeletedAt
                        });
                        continue;
                    }

                    var isSensitive = art.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(art.Kind);
                    if (isSensitive && !includeSensitive)
                    {
                        excludedSensitive.Add(new
                        {
                            artifactId = art.ArtifactId,
                            caseId = testCase.CaseId,
                            attemptId = attempt.AttemptId,
                            attemptNumber = attempt.AttemptNumber,
                            kind = art.Kind,
                            fileName = art.FileName,
                            reason = "sensitive_excluded_by_default"
                        });
                        continue;
                    }

                    var fullPath = s.ResolveDataFile(art.RelativePath);
                    if (!File.Exists(fullPath))
                    {
                        missingArtifacts.Add(new
                        {
                            artifactId = art.ArtifactId,
                            caseId = testCase.CaseId,
                            attemptId = attempt.AttemptId,
                            attemptNumber = attempt.AttemptNumber,
                            kind = art.Kind,
                            fileName = art.FileName,
                            reason = "missing_on_disk"
                        });
                        warnings.Add($"Artifact '{art.FileName}' ({art.ArtifactId}) was missing on disk.");
                        continue;
                    }

                    var rawBytes = await File.ReadAllBytesAsync(fullPath);
                    byte[] exportBytes;
                    var wasRedacted = art.Redacted;

                    if (EvidenceRedactor.IsTextArtifact(art))
                    {
                        var (redacted, changed) = EvidenceRedactor.RedactText(Encoding.UTF8.GetString(rawBytes));
                        exportBytes = Encoding.UTF8.GetBytes(redacted);
                        wasRedacted = wasRedacted || changed;
                    }
                    else if (EvidenceRedactor.IsImageArtifact(art))
                    {
                        if (EvidenceRedactor.TryMaskScreenshotForExport(rawBytes, out var maskedBytes, out var mime))
                        {
                            exportBytes = maskedBytes;
                            wasRedacted = true;
                            inlineScreenshots[art.ArtifactId] = (mime, Convert.ToBase64String(maskedBytes), maskedBytes);
                        }
                        else if (!includeSensitive)
                        {
                            excludedSensitive.Add(new
                            {
                                artifactId = art.ArtifactId,
                                caseId = testCase.CaseId,
                                attemptId = attempt.AttemptId,
                                attemptNumber = attempt.AttemptNumber,
                                kind = art.Kind,
                                fileName = art.FileName,
                                reason = "unredactable_image_excluded"
                            });
                            warnings.Add($"Screenshot '{art.FileName}' could not be safely masked and was excluded.");
                            continue;
                        }
                        else
                        {
                            exportBytes = rawBytes;
                        }
                    }
                    else
                    {
                        if (!includeSensitive)
                        {
                            excludedSensitive.Add(new
                            {
                                artifactId = art.ArtifactId,
                                caseId = testCase.CaseId,
                                attemptId = attempt.AttemptId,
                                attemptNumber = attempt.AttemptNumber,
                                kind = art.Kind,
                                fileName = art.FileName,
                                reason = "unredactable_binary_excluded"
                            });
                            continue;
                        }

                        exportBytes = rawBytes;
                    }

                    var safeCase = PathSafety.ValidateSafeId(testCase.CaseId, "caseId");
                    var safeArt = PathSafety.ValidateSafeId(art.ArtifactId, "artifactId");
                    var safeName = PathSafety.ValidateSafeFileName(art.FileName);
                    var zipPath = $"artifacts/{safeCase}/attempt-{attempt.AttemptNumber}/{safeArt}-{safeName}";

                    zipArtifacts.Add(new ZipArtifactEntry(
                        zipPath,
                        exportBytes,
                        art.ArtifactId,
                        testCase.CaseId,
                        attempt.AttemptId,
                        attempt.AttemptNumber,
                        art.Kind,
                        wasRedacted));
                }
            }
        }

        if (excludedSensitive.Count > 0)
        {
            warnings.Add($"Excluded {excludedSensitive.Count} sensitive or unredactable artifact(s).");
        }

        if (includeSensitive && zipArtifacts.Any(z =>
            scopedCases.SelectMany(c => c.Attempts).SelectMany(a => a.Artifacts)
                .Any(a => a.ArtifactId == z.ArtifactId && (a.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(a.Kind)))))
        {
            warnings.Add("Sensitive artifacts were included by local web user request.");
        }

        var html = BuildOfflineHtmlReport(
            run,
            scopedCases,
            scope,
            exportedAt,
            isPartial,
            warnings,
            inlineScreenshots,
            excludedSensitive.Count,
            missingArtifacts.Count);
        var htmlBytes = Encoding.UTF8.GetBytes(html);

        byte[] outputBytes;
        string exportFileName;
        int fileCount;
        var safeTicket = PathSafety.ValidateSafeId(run.TicketId, "ticketId");

        if (fmt == "html")
        {
            outputBytes = htmlBytes;
            exportFileName = $"{safeTicket}-{run.RunId}-{exportId}.html";
            fileCount = 1;
        }
        else
        {
            var resultsPayload = BuildRedactedResultsSnapshot(run, scopedCases, scope, isPartial, exportedAt, warnings);
            var resultsBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(resultsPayload, CamelJson));

            var manifestFiles = new List<object>
            {
                new
                {
                    path = "index.html",
                    sizeBytes = htmlBytes.LongLength,
                    sha256 = PathSafety.ComputeSha256Hex(htmlBytes),
                    kind = "report-html"
                },
                new
                {
                    path = "results.json",
                    sizeBytes = resultsBytes.LongLength,
                    sha256 = PathSafety.ComputeSha256Hex(resultsBytes),
                    kind = "results-json"
                }
            };

            foreach (var entry in zipArtifacts)
            {
                manifestFiles.Add(new
                {
                    path = entry.ZipPath,
                    sizeBytes = entry.Bytes.LongLength,
                    sha256 = PathSafety.ComputeSha256Hex(entry.Bytes),
                    kind = entry.Kind,
                    caseId = entry.CaseId,
                    attemptId = entry.AttemptId,
                    attemptNumber = entry.AttemptNumber,
                    artifactId = entry.ArtifactId,
                    redacted = entry.Redacted
                });
            }

            // Total entries in ZIP = all payload entries + manifest.json itself
            fileCount = manifestFiles.Count + 1;

            var manifestObj = new
            {
                exportId,
                runId = run.RunId,
                projectId = run.ProjectId,
                ticketId = run.TicketId,
                revision = run.Revision,
                environment = run.Environment,
                format = fmt,
                scope,
                runStatus = run.Status,
                verdict = run.Verdict,
                isPartial,
                evidenceIncomplete = run.EvidenceIncomplete,
                includeSensitive,
                exportedAt,
                totalRunCases = run.Cases.Count,
                scopedCaseCount = scopedCases.Count,
                scopedCaseIds = scopedCases.Select(c => c.CaseId).ToList(),
                artifactCount = zipArtifacts.Count,
                fileCount,
                files = manifestFiles,
                excludedSensitiveArtifacts = excludedSensitive,
                missingArtifacts,
                warnings
            };

            var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifestObj, CamelJson));

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipEntry(zip, "index.html", htmlBytes);
                WriteZipEntry(zip, "results.json", resultsBytes);
                foreach (var entry in zipArtifacts)
                {
                    WriteZipEntry(zip, entry.ZipPath, entry.Bytes);
                }
                WriteZipEntry(zip, "manifest.json", manifestBytes);
            }

            outputBytes = ms.ToArray();
            exportFileName = $"{safeTicket}-{run.RunId}-{exportId}.zip";
        }

        var saved = await s.WriteExportFileAtomicAsync(exportFileName, outputBytes);
        var sha256 = PathSafety.ComputeSha256Hex(outputBytes);

        var record = new ExportRecord
        {
            ExportId = exportId,
            RunId = run.RunId,
            TicketId = run.TicketId,
            Format = fmt,
            Scope = scope,
            FileName = exportFileName,
            RelativePath = saved.RelativePath,
            FileCount = fileCount,
            SizeBytes = outputBytes.LongLength,
            Sha256 = sha256,
            IsPartial = isPartial,
            EvidenceIncomplete = run.EvidenceIncomplete,
            Warnings = warnings,
            CreatedAt = exportedAt
        };

        await s.WriteAsync(x =>
        {
            x.Exports[exportId] = record;
            return true;
        });

        return new ExportReportResponse(
            exportId,
            run.RunId,
            run.TicketId,
            fmt,
            scope,
            record.FileCount,
            record.SizeBytes,
            record.Sha256,
            record.IsPartial,
            record.EvidenceIncomplete,
            record.Warnings,
            $"/api/exports/{exportId}",
            saved.FullPath);
    }

    public static EvidenceViewResponse EvidenceView(TestRun r) =>
        EvidenceView(r, caseId: null, attemptId: null, attemptNumber: null, artifactId: null);

    public static EvidenceViewResponse EvidenceView(
        TestRun r,
        string? caseId,
        string? attemptId = null,
        int? attemptNumber = null,
        string? artifactId = null)
    {
        var caseViews = new List<EvidenceCaseView>();

        foreach (var c in r.Cases)
        {
            if (!string.IsNullOrWhiteSpace(caseId) &&
                !c.CaseId.Equals(caseId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var defaultSource = c.Type.Equals("browser", StringComparison.OrdinalIgnoreCase)
                ? "casesnap-mcp"
                : "Agent reported";

            var attemptViews = new List<EvidenceAttemptView>();
            foreach (var a in c.Attempts.OrderBy(at => at.AttemptNumber))
            {
                if (!string.IsNullOrWhiteSpace(attemptId) &&
                    !a.AttemptId.Equals(attemptId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (attemptNumber.HasValue && a.AttemptNumber != attemptNumber.Value)
                {
                    continue;
                }

                var artViews = a.Artifacts
                    .Where(z => string.IsNullOrWhiteSpace(artifactId) ||
                                z.ArtifactId.Equals(artifactId.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(z => ToArtifactView(r.RunId, z))
                    .ToList();

                if (!string.IsNullOrWhiteSpace(artifactId) && artViews.Count == 0)
                {
                    continue;
                }

                var attemptSource = c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase)
                    ? "Agent reported"
                    : (string.IsNullOrWhiteSpace(a.Source) ? defaultSource : a.Source);

                attemptViews.Add(new EvidenceAttemptView(
                    a.AttemptId,
                    a.AttemptNumber,
                    a.Status,
                    attemptSource,
                    ComputeAttemptEvidenceState(c, a),
                    EvidenceRedactor.RedactOrNull(a.Summary),
                    EvidenceRedactor.RedactOrNull(a.Expected ?? c.Expected),
                    EvidenceRedactor.RedactOrNull(a.Actual),
                    EvidenceRedactor.RedactOrNull(a.FailedStep),
                    EvidenceRedactor.RedactOrNull(a.Reproduction),
                    a.Diagnostics.Select(EvidenceRedactor.Redact).ToList(),
                    a.DurationMs,
                    a.CreatedAt,
                    a.CompletedAt,
                    artViews));
            }

            if ((!string.IsNullOrWhiteSpace(attemptId) || attemptNumber.HasValue || !string.IsNullOrWhiteSpace(artifactId)) &&
                attemptViews.Count == 0)
            {
                continue;
            }

            var caseSource = c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase)
                ? "Agent reported"
                : (string.IsNullOrWhiteSpace(c.Source) ? defaultSource : c.Source);

            caseViews.Add(new EvidenceCaseView(
                c.CaseId,
                c.Type,
                c.AcIds,
                EvidenceRedactor.Redact(c.Title),
                EvidenceRedactor.Redact(c.Expected),
                caseSource,
                c.Status,
                ComputeCaseEvidenceState(c),
                attemptViews));
        }

        var defaultCaseId = caseViews.FirstOrDefault(c => c.Status == AttemptStatuses.Failed)?.CaseId
            ?? caseViews.FirstOrDefault()?.CaseId;

        var activeArtifacts = caseViews
            .SelectMany(c => c.Attempts)
            .SelectMany(a => a.Artifacts)
            .Where(a => !a.IsDeleted)
            .ToList();

        var warning = r.EvidenceIncomplete
            ? "Bằng chứng không còn đầy đủ: some evidence files were deleted or are missing."
            : null;

        return new EvidenceViewResponse(
            r.RunId,
            r.ProjectId,
            r.TicketId,
            r.Status,
            r.Verdict,
            r.EvidenceIncomplete,
            warning,
            defaultCaseId,
            caseViews,
            activeArtifacts);
    }

    private static EvidenceArtifactView ToArtifactView(string runId, EvidenceArtifact z) =>
        new(
            z.ArtifactId,
            z.Kind,
            z.FileName,
            z.ContentType,
            z.SizeBytes,
            z.Sha256,
            z.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(z.Kind),
            z.Redacted,
            z.IsDeleted,
            z.CreatedAt,
            z.DeletedAt,
            z.IsDeleted ? string.Empty : EvidenceRedactor.Redact(z.Preview),
            $"/api/runs/{runId}/evidence/artifacts/{z.ArtifactId}/content");

    private static string ComputeAttemptEvidenceState(RunCase c, TestAttempt a)
    {
        if (a.Artifacts.Count == 0)
        {
            if (c.Type.Equals("browser", StringComparison.OrdinalIgnoreCase) &&
                a.Status is AttemptStatuses.Passed or AttemptStatuses.Failed)
            {
                return EvidenceStates.Missing;
            }

            return EvidenceStates.None;
        }

        var deletedCount = a.Artifacts.Count(z => z.IsDeleted);
        if (deletedCount == a.Artifacts.Count)
        {
            return EvidenceStates.Deleted;
        }

        if (deletedCount > 0)
        {
            return EvidenceStates.Partial;
        }

        if (c.Type.Equals("browser", StringComparison.OrdinalIgnoreCase) && a.Status == AttemptStatuses.Failed)
        {
            var hasScreenshot = a.Artifacts.Any(z => z.Kind.Equals("screenshot", StringComparison.OrdinalIgnoreCase));
            var hasDiagOrMedia = a.Artifacts.Any(z =>
                z.Kind.Equals("trace", StringComparison.OrdinalIgnoreCase) ||
                z.Kind.Equals("video", StringComparison.OrdinalIgnoreCase) ||
                z.Kind.Equals("diagnostics", StringComparison.OrdinalIgnoreCase));
            return hasScreenshot && hasDiagOrMedia ? EvidenceStates.Complete : EvidenceStates.Partial;
        }

        return EvidenceStates.Complete;
    }

    private static string ComputeCaseEvidenceState(RunCase c)
    {
        if (c.Attempts.Count == 0)
        {
            return EvidenceStates.None;
        }

        var allArts = c.Attempts.SelectMany(a => a.Artifacts).ToList();
        if (allArts.Count > 0 && allArts.All(z => z.IsDeleted))
        {
            return EvidenceStates.Deleted;
        }

        if (allArts.Any(z => z.IsDeleted))
        {
            return EvidenceStates.Partial;
        }

        return ComputeAttemptEvidenceState(c, c.Attempts.OrderBy(a => a.AttemptNumber).Last());
    }

    private static List<RunCase> SelectScopedCases(TestRun run, string scope, List<string>? caseIds)
    {
        var requestedIds = caseIds?
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (scope == "case")
        {
            if (requestedIds.Count != 1)
            {
                throw new DomainValidationException("scope 'case' requires exactly one caseId.");
            }

            var match = run.Cases.FirstOrDefault(c => c.CaseId.Equals(requestedIds[0], StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainValidationException($"Case '{requestedIds[0]}' not found in run '{run.RunId}'.", 404);
            return [match];
        }

        if (scope == "filtered")
        {
            if (requestedIds.Count == 0)
            {
                throw new DomainValidationException("scope 'filtered' requires at least one caseId.");
            }

            var set = new HashSet<string>(requestedIds, StringComparer.OrdinalIgnoreCase);
            var matched = run.Cases.Where(c => set.Contains(c.CaseId)).ToList();
            if (matched.Count != set.Count)
            {
                throw new DomainValidationException("One or more requested caseIds were not found in this run.", 404);
            }

            return matched;
        }

        if (scope == "failed")
        {
            var failed = run.Cases.Where(c => c.Status == AttemptStatuses.Failed).ToList();
            if (requestedIds.Count > 0)
            {
                var set = new HashSet<string>(requestedIds, StringComparer.OrdinalIgnoreCase);
                failed = failed.Where(c => set.Contains(c.CaseId)).ToList();
            }

            return failed;
        }

        // scope == "run"
        if (requestedIds.Count > 0)
        {
            var set = new HashSet<string>(requestedIds, StringComparer.OrdinalIgnoreCase);
            return run.Cases.Where(c => set.Contains(c.CaseId)).ToList();
        }

        return run.Cases.ToList();
    }

    private static object BuildRedactedResultsSnapshot(
        TestRun run,
        List<RunCase> scopedCases,
        string scope,
        bool isPartial,
        DateTimeOffset exportedAt,
        List<string> warnings)
    {
        return new
        {
            runId = run.RunId,
            projectId = run.ProjectId,
            ticketId = run.TicketId,
            title = EvidenceRedactor.Redact(run.Title),
            environment = run.Environment,
            revision = run.Revision,
            status = run.Status,
            verdict = run.Verdict,
            scope,
            isPartial,
            evidenceIncomplete = run.EvidenceIncomplete,
            exportedAt,
            totalRunCases = run.Cases.Count,
            scopedCaseCount = scopedCases.Count,
            warnings,
            acceptanceCriteria = run.AcceptanceCriteria.Select(ac => new
            {
                id = ac.Id,
                description = EvidenceRedactor.Redact(ac.Description)
            }).ToList(),
            cases = scopedCases.Select(c => new
            {
                caseId = c.CaseId,
                type = c.Type,
                acIds = c.AcIds,
                title = EvidenceRedactor.Redact(c.Title),
                expected = EvidenceRedactor.Redact(c.Expected),
                expectedSource = c.ExpectedSource,
                source = c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase) ? "Agent reported" : c.Source,
                status = c.Status,
                evidenceState = ComputeCaseEvidenceState(c),
                attempts = c.Attempts.OrderBy(a => a.AttemptNumber).Select(a => new
                {
                    attemptId = a.AttemptId,
                    attemptNumber = a.AttemptNumber,
                    status = a.Status,
                    source = c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase) ? "Agent reported" : a.Source,
                    evidenceState = ComputeAttemptEvidenceState(c, a),
                    summary = EvidenceRedactor.RedactOrNull(a.Summary),
                    expected = EvidenceRedactor.RedactOrNull(a.Expected ?? c.Expected),
                    actual = EvidenceRedactor.RedactOrNull(a.Actual),
                    failedStep = EvidenceRedactor.RedactOrNull(a.FailedStep),
                    reproduction = EvidenceRedactor.RedactOrNull(a.Reproduction),
                    diagnostics = a.Diagnostics.Select(EvidenceRedactor.Redact).ToList(),
                    durationMs = a.DurationMs,
                    createdAt = a.CreatedAt,
                    completedAt = a.CompletedAt,
                    artifacts = a.Artifacts.Select(z => new
                    {
                        artifactId = z.ArtifactId,
                        kind = z.Kind,
                        fileName = z.FileName,
                        contentType = z.ContentType,
                        sizeBytes = z.SizeBytes,
                        sha256 = z.Sha256,
                        isSensitive = z.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(z.Kind),
                        redacted = z.Redacted,
                        isDeleted = z.IsDeleted,
                        deletedAt = z.DeletedAt
                    }).ToList()
                }).ToList()
            }).ToList()
        };
    }

    private static string BuildOfflineHtmlReport(
        TestRun run,
        List<RunCase> scopedCases,
        string scope,
        DateTimeOffset exportedAt,
        bool isPartial,
        List<string> warnings,
        Dictionary<string, (string MimeType, string Base64, byte[] MaskedBytes)> inlineScreenshots,
        int excludedSensitiveCount,
        int missingCount)
    {
        static string H(string? text) => WebUtility.HtmlEncode(EvidenceRedactor.Redact(text));

        var sb = new StringBuilder(8192);
        sb.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.Append($"<title>{H(run.TicketId)} · {H(run.RunId)} Evidence Report</title>");
        sb.Append("<style>");
        sb.Append("body{font-family:system-ui,-apple-system,sans-serif;max-width:1080px;margin:24px auto;padding:0 16px;color:#0f172a;background:#f8fafc;}");
        sb.Append("h1,h2,h3{margin:0 0 8px;} .meta{display:flex;flex-wrap:wrap;gap:12px;font-size:14px;color:#334155;margin:8px 0 16px;}");
        sb.Append(".banner{padding:10px 14px;border-radius:8px;margin:10px 0;font-weight:600;}");
        sb.Append(".warn{background:#fef3c7;border:1px solid #f59e0b;color:#92400e;}");
        sb.Append(".card{background:#fff;border:1px solid #e2e8f0;border-radius:10px;padding:16px;margin:14px 0;}");
        sb.Append(".badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;font-weight:600;background:#e2e8f0;}");
        sb.Append("pre{background:#0f172a;color:#e2e8f0;padding:10px;border-radius:6px;overflow:auto;font-size:12px;white-space:pre-wrap;}");
        sb.Append("figure.screenshot-masked{margin:10px 0;padding:8px;border:1px solid #cbd5e1;border-radius:8px;background:#f1f5f9;}");
        sb.Append("figure.screenshot-masked img{max-width:100%;height:auto;border-radius:4px;display:block;}");
        sb.Append("table{width:100%;border-collapse:collapse;margin:8px 0;} th,td{text-align:left;padding:6px 8px;border-bottom:1px solid #e2e8f0;font-size:13px;}");
        sb.Append("</style></head><body>");

        sb.Append($"<h1>{H(run.TicketId)} · {H(run.Title)}</h1>");
        sb.Append("<div class=\"meta\">");
        sb.Append($"<span><strong>Run:</strong> {H(run.RunId)}</span>");
        sb.Append($"<span><strong>Status:</strong> {H(run.Status)}</span>");
        sb.Append($"<span><strong>Ticket Verdict:</strong> {H(run.Verdict)}</span>");
        sb.Append($"<span><strong>Environment:</strong> {H(run.Environment)}</span>");
        if (!string.IsNullOrWhiteSpace(run.Revision))
        {
            sb.Append($"<span><strong>Revision:</strong> {H(run.Revision)}</span>");
        }
        sb.Append($"<span><strong>Scope:</strong> {H(scope)} ({scopedCases.Count}/{run.Cases.Count} cases)</span>");
        sb.Append($"<span><strong>Exported:</strong> {H(exportedAt.ToString("O"))}</span>");
        sb.Append("</div>");

        if (isPartial)
        {
            sb.Append($"<div class=\"banner warn\">Chưa hoàn tất · Run status is {H(run.Status)} at export time.</div>");
        }
        if (run.EvidenceIncomplete)
        {
            sb.Append("<div class=\"banner warn\">Bằng chứng không còn đầy đủ · Historical verdict preserved, some evidence files were deleted or are missing.</div>");
        }
        if (warnings.Count > 0)
        {
            sb.Append("<div class=\"card\"><h2>Warnings</h2><ul>");
            foreach (var w in warnings)
            {
                sb.Append($"<li>{H(w)}</li>");
            }
            sb.Append("</ul></div>");
        }

        if (run.AcceptanceCriteria.Count > 0)
        {
            sb.Append("<div class=\"card\"><h2>Acceptance Criteria</h2><table><thead><tr><th>ID</th><th>Description</th></tr></thead><tbody>");
            foreach (var ac in run.AcceptanceCriteria)
            {
                sb.Append($"<tr><td>{H(ac.Id)}</td><td>{H(ac.Description)}</td></tr>");
            }
            sb.Append("</tbody></table></div>");
        }

        sb.Append("<h2>Cases</h2>");
        foreach (var c in scopedCases)
        {
            var source = c.Type.Equals("unit", StringComparison.OrdinalIgnoreCase) ? "Agent reported" : c.Source;
            sb.Append("<div class=\"card\">");
            sb.Append($"<h3>{H(c.CaseId)} · {H(c.Title)} <span class=\"badge\">{H(c.Status)}</span> <span class=\"badge\">{H(c.Type)}</span> <span class=\"badge\">{H(source)}</span></h3>");
            sb.Append($"<p><strong>AC:</strong> {H(string.Join(", ", c.AcIds))} · <strong>Expected:</strong> {H(c.Expected)} ({H(c.ExpectedSource)})</p>");

            foreach (var a in c.Attempts.OrderBy(at => at.AttemptNumber))
            {
                sb.Append($"<div style=\"margin-top:10px;padding-top:10px;border-top:1px solid #e2e8f0;\">");
                sb.Append($"<p><strong>Attempt #{a.AttemptNumber}</strong> ({H(a.AttemptId)}) · Status: {H(a.Status)} · Evidence: {H(ComputeAttemptEvidenceState(c, a))} · Duration: {a.DurationMs}ms</p>");
                if (!string.IsNullOrWhiteSpace(a.Summary))
                {
                    sb.Append($"<p><strong>Summary:</strong> {H(a.Summary)}</p>");
                }
                if (!string.IsNullOrWhiteSpace(a.Actual))
                {
                    sb.Append($"<p><strong>Actual:</strong> {H(a.Actual)}</p>");
                }
                if (!string.IsNullOrWhiteSpace(a.FailedStep))
                {
                    sb.Append($"<p><strong>Failed Step:</strong> {H(a.FailedStep)}</p>");
                }
                if (!string.IsNullOrWhiteSpace(a.Reproduction))
                {
                    sb.Append($"<p><strong>Reproduction:</strong> {H(a.Reproduction)}</p>");
                }
                if (a.Diagnostics.Count > 0)
                {
                    sb.Append($"<pre>{H(string.Join("\n", a.Diagnostics))}</pre>");
                }

                foreach (var art in a.Artifacts)
                {
                    if (art.IsDeleted)
                    {
                        sb.Append($"<p><em>Artifact deleted:</em> {H(art.FileName)} ({H(art.Kind)}) at {H(art.DeletedAt?.ToString("O"))}</p>");
                    }
                    else if (inlineScreenshots.TryGetValue(art.ArtifactId, out var img))
                    {
                        sb.Append($"<figure class=\"screenshot-masked\"><img src=\"data:{img.MimeType};base64,{img.Base64}\" alt=\"Masked screenshot {H(art.FileName)}\" />");
                        sb.Append($"<figcaption>{H(c.CaseId)} attempt #{a.AttemptNumber} · {H(art.FileName)} (masked thumbnail, metadata stripped)</figcaption></figure>");
                    }
                    else if (art.IsSensitive || EvidenceRedactor.IsInherentlySensitiveKind(art.Kind))
                    {
                        sb.Append($"<p><em>Sensitive artifact:</em> {H(art.FileName)} ({H(art.Kind)}, {art.SizeBytes} bytes)</p>");
                    }
                    else if (!string.IsNullOrWhiteSpace(art.Preview))
                    {
                        sb.Append($"<p><strong>{H(art.FileName)}</strong> ({H(art.Kind)}, {art.SizeBytes} bytes)</p>");
                        sb.Append($"<pre>{H(art.Preview)}</pre>");
                    }
                }

                sb.Append("</div>");
            }

            sb.Append("</div>");
        }

        sb.Append($"<div class=\"card\"><h2>Evidence Summary</h2><p>Missing/deleted artifacts: {missingCount} · Excluded sensitive artifacts: {excludedSensitiveCount}</p></div>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static string ComputeEvidencePayloadHash(string runId, string caseId, string attemptId, AddEvidenceRequest q) =>
        PathSafety.ComputeSha256Hex(JsonSerializer.Serialize(new
        {
            op = "add_evidence",
            runId,
            caseId,
            attemptId,
            q.Kind,
            q.FileName,
            q.ContentType,
            q.ContentBase64,
            q.ContentText,
            q.IsSensitive
        }, CompactCamelJson));

    private static bool IsLocalWebUserRequest(HttpContext ctx)
    {
        if (ctx.Request.Headers.TryGetValue("X-CaseSnap-Caller", out var caller) &&
            caller.ToString().Equals("agent", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var host = ctx.Request.Host.Host;
        var hostIsLocal = string.IsNullOrEmpty(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("127.0.0.1", StringComparison.Ordinal) ||
            host.Equals("::1", StringComparison.Ordinal) ||
            host.Equals("[::1]", StringComparison.Ordinal);

        var remoteIp = ctx.Connection.RemoteIpAddress;
        var remoteIsLocal = remoteIp is null || IPAddress.IsLoopback(remoteIp);

        return hostIsLocal && remoteIsLocal;
    }

    private static TestRun NeedRun(CaseSnapStoreState state, string id) =>
        state.Runs.GetValueOrDefault(id) ?? throw new DomainValidationException("Run not found.", 404);

    private static void Touch(TestRun r, string type, string message, string? caseId = null, string? attemptId = null)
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

    private static void WriteZipEntry(ZipArchive zip, string entryName, byte[] data)
    {
        using var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        stream.Write(data);
    }

    private static async Task<IResult> SafeAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (DomainValidationException e)
        {
            return Results.Json(new { error = e.Message }, statusCode: e.StatusCode);
        }
        catch (FormatException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    private sealed record ZipArtifactEntry(
        string ZipPath,
        byte[] Bytes,
        string ArtifactId,
        string CaseId,
        string AttemptId,
        int AttemptNumber,
        string Kind,
        bool Redacted);
}
