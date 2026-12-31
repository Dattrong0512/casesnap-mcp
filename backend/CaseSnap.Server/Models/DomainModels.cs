namespace CaseSnap.Server.Models;

public sealed class CaseSnapStoreState
{
    public int NextRunNumber { get; set; } = 1;
    public int NextJobNumber { get; set; } = 1;
    public int ContextVersion { get; set; } = 1;
    public Dictionary<string, ProjectProfile> Projects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, PageDefinition> Pages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DomComponent> Components { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SyncJob> SyncJobs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TestRun> Runs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ExportRecord> Exports { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, IdempotencyRecord> IdempotencyRecords { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ProjectProfile
{
    public string CoveragePreference { get; set; } = "ask";
    public required string ProjectId { get; set; }
    public string Environment { get; set; } = string.Empty;
    public List<string> AllowedOrigins { get; set; } = [];
    public List<string>? Urls { get; set; }
    public string? ActiveUrl { get; set; }
    public bool IsSelected { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PageDefinition
{
    public required string Key { get; set; }
    public required string ProjectId { get; set; }
    public required string Environment { get; set; }
    public required string PageId { get; set; }
    public required string Url { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string Role { get; set; } = "default";
    public string? ProfileName { get; set; }
    public string? ReadyCondition { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSyncedAt { get; set; }
}

public sealed class DomComponent
{
    public required string ComponentId { get; set; }
    public required string ProjectId { get; set; }
    public required string Environment { get; set; }
    public required string PageId { get; set; }
    public required string Role { get; set; }
    public required string Name { get; set; }
    public required string UiRole { get; set; }
    public required string Locator { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public bool IsStale { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SyncJob
{
    public required string JobId { get; set; }
    public required string ProjectId { get; set; }
    public string Status { get; set; } = "Completed";
    public List<string> PageIds { get; set; } = [];
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Deleted { get; set; }
    public int Reused { get; set; }
    public List<string> Errors { get; set; } = [];
    public int ContextVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class AcceptanceCriterion
{
    public required string Id { get; set; }
    public required string Description { get; set; }
}

public sealed class TestRun
{
    public CoverageUpdate? Coverage { get; set; }
    public required string RunId { get; set; }
    public required string ProjectId { get; set; }
    public required string TicketId { get; set; }
    public required string Title { get; set; }
    public required string Environment { get; set; }
    public string? Revision { get; set; }
    public string Status { get; set; } = RunStatuses.Planning;
    public string Verdict { get; set; } = RunVerdicts.Pending;
    public int Seq { get; set; } = 1;
    public bool PlanLocked { get; set; }
    public bool EvidenceIncomplete { get; set; }
    public string? ContextVersion { get; set; }
    public List<AcceptanceCriterion> AcceptanceCriteria { get; set; } = [];
    public List<RunCase> Cases { get; set; } = [];
    public List<RunEvent> Events { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class RunCase
{
    public required string CaseId { get; set; }
    public required string Type { get; set; } // "browser" | "unit"
    public List<string> AcIds { get; set; } = [];
    public required string Title { get; set; }
    public string? Preconditions { get; set; }
    public string? Input { get; set; }
    public required string Expected { get; set; }
    public string ExpectedSource { get; set; } = "Ticket AC";
    public string? PageId { get; set; }
    public string Role { get; set; } = "default";
    public List<BrowserStep> Steps { get; set; } = [];
    public List<BrowserStep> Assertions { get; set; } = [];
    public string? ExternalTestId { get; set; }
    public string Source { get; set; } = "Agent reported";
    public string Status { get; set; } = AttemptStatuses.Pending;
    public bool Required { get; set; } = true;
    public List<TestAttempt> Attempts { get; set; } = [];
    // Replays belong to the original case and never enter its verdict calculation.
    public List<TestAttempt> DiagnosticReplays { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LoginAccountName { get; set; }
    public string? LoginAccountId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LoginUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class TestAttempt
{
    public required string AttemptId { get; set; }
    public int AttemptNumber { get; set; } = 1;
    public string Status { get; set; } = AttemptStatuses.Pending;
    public string Source { get; set; } = "Agent reported";
    public string? Summary { get; set; }
    public string? Expected { get; set; }
    public string? Actual { get; set; }
    public string? FailedStep { get; set; }
    public string? Reproduction { get; set; }
    public List<string> Diagnostics { get; set; } = [];
    public long DurationMs { get; set; }
    public bool IsClosed { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public List<EvidenceArtifact> Artifacts { get; set; } = [];
}

public sealed class EvidenceArtifact
{
    public required string ArtifactId { get; set; }
    public required string RunId { get; set; }
    public required string CaseId { get; set; }
    public required string AttemptId { get; set; }
    public required string Kind { get; set; } // screenshot | trace | video | log | report | diagnostics
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public required string RelativePath { get; set; }
    public long SizeBytes { get; set; }
    public required string Sha256 { get; set; }
    public bool IsSensitive { get; set; }
    public bool Redacted { get; set; }
    public string Preview { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class RunEvent
{
    public int Seq { get; set; }
    public required string Type { get; set; }
    public required string Message { get; set; }
    public string? CaseId { get; set; }
    public string? AttemptId { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ExportRecord
{
    public required string ExportId { get; set; }
    public required string RunId { get; set; }
    public required string TicketId { get; set; }
    public required string Format { get; set; } // html | zip
    public required string Scope { get; set; } // run | case | failed | filtered
    public required string FileName { get; set; }
    public required string RelativePath { get; set; }
    public int FileCount { get; set; }
    public long SizeBytes { get; set; }
    public required string Sha256 { get; set; }
    public bool IsPartial { get; set; }
    public bool EvidenceIncomplete { get; set; }
    public List<string> Warnings { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class IdempotencyRecord
{
    public required string RequestId { get; set; }
    public required string Operation { get; set; }
    public required string PayloadHash { get; set; }
    public required string ResponseJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class RunStatuses
{
    public const string Planning = "Planning";
    public const string Running = "Running";
    public const string WaitingForAgent = "WaitingForAgent";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string Interrupted = "Interrupted";
}

public static class RunVerdicts
{
    public const string Pending = "Pending";
    public const string Passed = "Passed";
    public const string Failed = "Failed";
    public const string Blocked = "Blocked";
    public const string Flaky = "Flaky";
    public const string NeedsVerification = "NeedsVerification";
}

public static class AttemptStatuses
{
    public const string Pending = "Pending";
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Passed = "Passed";
    public const string Failed = "Failed";
    public const string Blocked = "Blocked";
    public const string Cancelled = "Cancelled";

    public static bool IsTerminal(string status) =>
        status is Passed or Failed or Blocked or Cancelled;
}

public static class EvidenceStates
{
    public const string None = "None";
    public const string Complete = "Complete";
    public const string Partial = "Partial";
    public const string Deleted = "Deleted";
    public const string Missing = "Missing";
}
