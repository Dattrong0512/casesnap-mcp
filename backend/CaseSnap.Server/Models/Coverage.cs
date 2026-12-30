using System.Text.Json.Serialization;

namespace CaseSnap.Server.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CoverageMetric([property: JsonRequired] int Covered, [property: JsonRequired] int Total)
{
    public double? Pct => Total == 0 ? null : Math.Round(100d * Covered / Total, 2);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CoverageLine(
    string Kind, string Text, int? OldLine, int? NewLine, bool? Covered, string[]? TestIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CoverageFile(
    string Path, CoverageMetric Lines, CoverageMetric? Branches, CoverageMetric? Functions,
    int[]? UncoveredLines, CoverageLine[]? Diff);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CoverageUpdate(
    string RequestId, string RunId, string ProjectId, string? CoveragePreference,
    string? Revision, string? BaseRevision, string? SourceTool, string? MeasurementScope,
    CoverageMetric? Lines, CoverageMetric? Branches, CoverageMetric? Functions,
    CoverageFile[]? Files, DateTimeOffset? MeasuredAt, string? ReportArtifactRef);

public sealed record CoverageReceipt(string RunId, string ProjectId, string CoveragePreference,
    string? Revision, CoverageMetric? Lines, int Seq);

public sealed record CoveragePreferenceRequest(string CoveragePreference);
