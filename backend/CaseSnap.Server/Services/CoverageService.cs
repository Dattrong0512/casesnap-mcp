using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

internal static class CoverageService
{
    public static CoveragePreferenceRequest SetPreference(CaseSnapStoreState state, TestRun run, string preference)
    {
        if (preference is not ("ask" or "skip" or "isolated" or "dependency"))
            throw new DomainValidationException("Invalid coverage preference.");
        if (!state.Projects.TryGetValue(run.ProjectId, out var profile))
            throw new DomainValidationException("Project not found.", 404);
        profile.CoveragePreference = preference;
        return new(preference);
    }

    public static CoverageReceipt Update(CaseSnapStoreState state, CoverageUpdate request)
    {
        const string operation = "update_coverage";
        CheckLabel(request.RequestId);
        var hash = PipelineService.ComputePayloadHash(operation, request);
        if (PipelineService.TryGetIdempotent<CoverageReceipt>(state, request.RequestId, operation, hash, out var cached))
            return cached!;
        var run = PipelineService.Need(state, PathSafety.ValidateSafeId(request.RunId, "runId"));
        if (!run.ProjectId.Equals(request.ProjectId, StringComparison.OrdinalIgnoreCase))
            throw new DomainValidationException("Project does not match the run.");
        var preference = request.CoveragePreference ?? state.Projects[run.ProjectId].CoveragePreference;
        if (request.Lines is not null)
        {
            if (preference == "skip")
                throw new DomainValidationException("Coverage disabled for this project.", 409);
            if (string.IsNullOrWhiteSpace(request.Revision) || request.Revision != run.Revision)
                throw new DomainValidationException("Coverage revision must match the run revision.", 409);
            if (request.MeasuredAt is null || request.MeasurementScope is not ("project" or "changed_files" or "changed_lines"))
                throw new DomainValidationException("Measurement time and scope required.");
            if (request.MeasurementScope == "changed_lines" && string.IsNullOrWhiteSpace(request.BaseRevision))
                throw new DomainValidationException("A baseRevision is required for changed_lines coverage.");
            if (request.MeasuredAt < run.Coverage?.MeasuredAt)
                throw new DomainValidationException("An updated measurement already exists.", 409);
            CheckLabel(request.SourceTool);
            CheckLabel(request.Revision);
            if (request.BaseRevision != null) CheckLabel(request.BaseRevision);
            if (request.ReportArtifactRef != null) CheckPath(request.ReportArtifactRef);
            CheckCounts(request.Lines, request.Branches, request.Functions);
            ValidateFiles(request.Files, run);
            run.Coverage = request with { CoveragePreference = null };
        }
        else if (request.CoveragePreference is null || request.Files != null || request.Branches != null ||
            request.Functions != null || request.MeasuredAt != null || request.SourceTool != null ||
            request.MeasurementScope != null || request.ReportArtifactRef != null)
            throw new DomainValidationException("Submit a preference or measured line counts.");
        if (request.CoveragePreference != null) SetPreference(state, run, preference);
        PipelineService.Touch(run, "coverage_updated", request.Lines == null ? "Coverage preference saved." : "Coverage measured.");
        var result = new CoverageReceipt(run.RunId, run.ProjectId, preference, run.Revision, request.Lines, run.Seq);
        PipelineService.SaveIdempotent(state, request.RequestId, operation, hash, result);
        return result;
    }

    private static void CheckLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 || value.Any(char.IsControl) ||
            value.Contains('\\') || value.StartsWith('/') || value.Contains(":/") || PathSafety.RedactSensitiveText(value).Item2)
            throw new DomainValidationException("Invalid coverage metadata.");
    }

    private static void CheckPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || path.Any(char.IsControl) ||
            path.IndexOfAny([':', '\\', '#', '?']) >= 0 || path.Split('/').Any(s => s is "" or "." or ".." or "~"))
            throw new DomainValidationException("Coverage paths must be relative and use forward slashes.");
    }

    private static void CheckCounts(CoverageMetric lines, CoverageMetric? branches, CoverageMetric? functions)
    {
        static bool Invalid(CoverageMetric? m) => m != null && (m.Covered < 0 || m.Total < m.Covered);
        if (lines == null || Invalid(lines) || Invalid(branches) || Invalid(functions))
            throw new DomainValidationException("Coverage counts must satisfy 0 <= covered <= total.");
    }

    private static void ValidateFiles(CoverageFile[]? files, TestRun run)
    {
        if (files == null) return;
        if (files.Length > 500) throw new DomainValidationException("Too many coverage files.");
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var ids = run.Cases.SelectMany(c => new[] { c.CaseId, c.ExternalTestId }).OfType<string>().ToHashSet();
        foreach (var file in files)
        {
            if (file == null || !paths.Add(file.Path))
                throw new DomainValidationException("Missing or duplicate coverage file.");
            CheckPath(file.Path);
            CheckCounts(file.Lines, file.Branches, file.Functions);
            var missed = (file.UncoveredLines ?? []).ToHashSet();
            if (missed.Any(i => i < 1) || missed.Count != (file.UncoveredLines?.Length ?? 0) ||
                missed.Count > file.Lines.Total - file.Lines.Covered)
                throw new DomainValidationException("Invalid uncovered line numbers.");
            if (file.Diff == null) continue;
            if (file.Diff.Length > 1000) throw new DomainValidationException("Too many diff lines.");
            var seen = new HashSet<int>();
            for (int i = 0; i < file.Diff.Length; i++)
            {
                var row = file.Diff[i];
                if (row == null || row.Text is null or { Length: > 1024 } || row.Text.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
                    row.Kind is not ("added" or "removed" or "context") || row.NewLine < 1 || row.OldLine < 1 ||
                    (row.Kind == "removed" ? row.OldLine == null || row.NewLine != null || row.Covered != null : row.NewLine == null) ||
                    (row.NewLine is int n && (!seen.Add(n) || (row.Covered == true && missed.Contains(n)))))
                    throw new DomainValidationException("Invalid coverage diff line.");
                if (row.TestIds is { Length: > 0 } tests &&
                    (row.Covered != true || tests.Length > 64 || tests.Any(t => !ids.Contains(t))))
                    throw new DomainValidationException("Only measured hits from registered tests may be attributed.");
                file.Diff[i] = row with { Text = PathSafety.RedactSensitiveText(row.Text).Item1 };
            }
        }
    }
}
