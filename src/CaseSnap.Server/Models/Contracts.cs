namespace CaseSnap.Server.Models;

public sealed record BrowserStep(
    string Action,
    string? Locator = null,
    string? Value = null,
    string? PageId = null,
    string? Role = null,
    string? SecretRef = null,
    int? Count = null);

public sealed record RegisterPagesRequest(
    string ProjectId,
    string Environment,
    List<PageInput> Pages,
    string? RequestId = null);

public sealed record PageInput(
    string PageId,
    string Url,
    string? Description = null,
    string? Note = null,
    string? Role = null,
    string? ProfileName = null,
    string? ReadyCondition = null);

public sealed record RegisterPagesResponse(
    string ProjectId,
    string Environment,
    int SavedCount,
    int ContextVersion,
    List<PageDefinition> Pages,
    List<string> Errors);

public sealed record SyncPagesRequest(
    string ProjectId,
    List<string>? PageIds = null);

public sealed record SyncPagesResponse(
    string JobId,
    string ProjectId,
    string Status,
    int Added,
    int Updated,
    int Deleted,
    int Reused,
    int ContextVersion,
    List<string> Errors);

public sealed record SearchContextRequest(
    string ProjectId,
    string Query,
    string? Role = null,
    int TopK = 5);

public sealed record ContextPageMatch(
    string PageId,
    string Url,
    string Role,
    string Description,
    double Score,
    string Reason,
    DateTimeOffset? LastSyncedAt);

public sealed record ContextComponentMatch(
    string ComponentId,
    string PageId,
    string Role,
    string Name,
    string UiRole,
    string Locator,
    double Score,
    string Reason,
    int Version);

public sealed record ContextHistoricalCaseMatch(
    string RunId,
    string CaseId,
    string Type,
    string Title,
    string Expected,
    string Status,
    double Score,
    string Reason);

public sealed record SearchContextResponse(
    string ProjectId,
    string Query,
    string SearchMode,
    int ContextVersion,
    List<ContextPageMatch> Pages,
    List<ContextComponentMatch> Components,
    List<ContextHistoricalCaseMatch> HistoricalCases);

public sealed record CreateRunRequest(
    string? RequestId,
    string? ProjectId,
    string TicketId,
    string Title,
    string Environment,
    string? Revision = null,
    List<AcceptanceCriterion>? AcceptanceCriteria = null);

public sealed record CreateRunResponse(
    string RunId,
    string ProjectId,
    string TicketId,
    string Title,
    string Environment,
    string? Revision,
    string Status,
    string Verdict,
    int Seq,
    string Url,
    string ShortUrl,
    string EvidenceUrl,
    DateTimeOffset CreatedAt);

public sealed record UpdateRunRequest(
    string? Title = null,
    string? Environment = null,
    string? Revision = null,
    string? Status = null);

public sealed record RegisterTestsRequest(
    string? RequestId,
    string? ContextVersion,
    List<RegisterCaseInput> Cases);

public sealed record RegisterCaseInput(
    string CaseId,
    string Type,
    List<string>? AcIds,
    string Title,
    string Expected,
    string? Preconditions = null,
    string? Input = null,
    string? ExpectedSource = null,
    string? PageId = null,
    string? Role = null,
    List<BrowserStep>? Steps = null,
    List<BrowserStep>? Assertions = null,
    string? ExternalTestId = null,
    bool Required = true);

public sealed record RegisterTestsResponse(
    string RunId,
    string Status,
    bool PlanLocked,
    int BrowserCaseCount,
    int UnitCaseCount,
    List<string> UncoveredAcIds,
    List<string> Warnings,
    List<RunCase> Cases);

public sealed record RunBrowserTestRequest(
    string? RequestId,
    string? CaseId = null,
    List<string>? CaseIds = null);

public sealed record QueuedBrowserAttempt(
    string CaseId,
    string AttemptId,
    int AttemptNumber,
    string Status,
    string? Summary);

public sealed record RunBrowserTestResponse(
    string RunId,
    string Status,
    string Verdict,
    int QueuedCount,
    List<QueuedBrowserAttempt> Attempts);

public sealed record UpdateUnitResultRequest(
    string? RequestId,
    string CaseId,
    string? AttemptId,
    string Status,
    string Summary,
    long DurationMs = 0,
    string? Actual = null,
    string? FailedStep = null,
    List<string>? Diagnostics = null,
    bool CreateNewAttempt = false);

public sealed record UpdateUnitResultResponse(
    string RunId,
    string CaseId,
    string RunStatus,
    string RunVerdict,
    TestAttempt Attempt);

public sealed record AddEvidenceRequest(
    string? RequestId,
    string Kind,
    string FileName,
    string? ContentType = null,
    string? ContentBase64 = null,
    string? ContentText = null,
    bool IsSensitive = false);

public sealed record AddEvidenceResponse(
    string ArtifactId,
    string RunId,
    string CaseId,
    string AttemptId,
    string Kind,
    string FileName,
    long SizeBytes,
    string Sha256,
    bool IsSensitive,
    string EvidenceState,
    string ContentUrl);

public sealed record ExportReportRequest(
    string Format = "html",
    string Scope = "run",
    List<string>? CaseIds = null,
    bool IncludeSensitive = false);

public sealed record ExportReportResponse(
    string ExportId,
    string RunId,
    string TicketId,
    string Format,
    string Scope,
    int FileCount,
    long SizeBytes,
    string Sha256,
    bool IsPartial,
    bool EvidenceIncomplete,
    List<string> Warnings,
    string DownloadUrl,
    string LocalPath);

public sealed record DeleteEvidenceResponse(
    string RunId,
    bool Deleted,
    int FileCount,
    long TotalBytes,
    bool EvidenceIncomplete,
    DateTimeOffset? DeletedAt,
    string Message);

public sealed record PipelineStepSummary(
    string Key,
    string Label,
    string Status,
    string Summary);

public sealed record PipelineProgress(
    int TotalCases,
    int CompletedCases,
    int PassedCases,
    int FailedCases,
    int BlockedCases,
    int PendingCases,
    int BrowserCases,
    int UnitCases,
    int AcTotal,
    int AcPassed,
    List<string> UncoveredAcIds);

public sealed record PipelineViewResponse(
    string RunId,
    string ProjectId,
    string TicketId,
    string Title,
    string Environment,
    string? Revision,
    string Status,
    string Verdict,
    int Seq,
    bool PlanLocked,
    bool EvidenceIncomplete,
    long DurationMs,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    PipelineProgress Progress,
    List<PipelineStepSummary> Steps,
    List<AcceptanceCriterion> AcceptanceCriteria,
    List<RunCase> Cases,
    List<RunEvent> Events)
{
    public string? TargetUrl { get; init; }
    public string CoveragePreference { get; init; } = "ask";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CoverageUpdate? Coverage { get; init; }
}

public sealed record EvidenceArtifactView(
    string ArtifactId,
    string Kind,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Sha256,
    bool IsSensitive,
    bool Redacted,
    bool IsDeleted,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeletedAt,
    string Preview,
    string ContentUrl);

public sealed record EvidenceAttemptView(
    string AttemptId,
    int AttemptNumber,
    string Status,
    string Source,
    string EvidenceState,
    string? Summary,
    string? Expected,
    string? Actual,
    string? FailedStep,
    string? Reproduction,
    List<string> Diagnostics,
    long DurationMs,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    List<EvidenceArtifactView> Artifacts);

public sealed record EvidenceCaseView(
    string CaseId,
    string Type,
    List<string> AcIds,
    string Title,
    string Expected,
    string Source,
    string Status,
    string EvidenceState,
    List<EvidenceAttemptView> Attempts);

public sealed record EvidenceViewResponse(
    string RunId,
    string ProjectId,
    string TicketId,
    string Status,
    string Verdict,
    bool EvidenceIncomplete,
    string? Warning,
    string? DefaultCaseId,
    List<EvidenceCaseView> Cases,
    List<EvidenceArtifactView> Artifacts);

public sealed record RunSummaryItem(
    string RunId,
    string ProjectId,
    string TicketId,
    string Title,
    string Environment,
    string? Revision,
    string Status,
    string Verdict,
    int TotalCases,
    int CompletedCases,
    int PassedCases,
    int FailedCases,
    bool EvidenceIncomplete,
    int Seq,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Url);

public sealed record CancelRunResponse(
    string RunId,
    string Status,
    string Verdict,
    int CancelledBrowserCases,
    List<string> UnitCasesRequiringAgentStop,
    string Message);

public sealed record RetryRunRequest(
    string? RequestId = null,
    List<string>? CaseIds = null);

public sealed record RetryRunResponse(
    string RunId,
    string Status,
    List<QueuedBrowserAttempt> RetriedBrowserAttempts,
    List<string> UnitCasesRequiringAgentRetry,
    string Message);

public sealed record FinishRunRequest(
    string? RequestId = null,
    string? Reason = null);

public sealed record FinishRunResponse(
    string RunId,
    string Status,
    string Verdict,
    List<string> BlockedCaseIds,
    string Message);
