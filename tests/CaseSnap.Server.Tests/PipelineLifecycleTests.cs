using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class PipelineLifecycleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly JsonDataStore _store;

    public PipelineLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "casesnap-pipeline-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var opts = Microsoft.Extensions.Options.Options.Create(new CaseSnapOptions
        {
            DataDirectory = _tempDir,
            BaseUrl = "http://localhost:5278",
            MaxArtifactSizeBytes = 65536
        });
        _store = new JsonDataStore(opts, new TempHostEnvironment(_tempDir));
    }

    private sealed class TempHostEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "CaseSnap.Server.Tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static BrowserStep Step(string action, string? locator = null, string? value = null, string? pageId = null, string? role = null, string? secretRef = null, int? count = null) =>
        new(action, locator, value, pageId, role, secretRef, count);

    [Fact]
    public async Task InputValidation_RejectsUnsafeOriginsCrossProjectPagesDuplicateIdsAndBadSteps()
    {
        // Unsafe origin on create_run
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Create(
                new CreateRunRequest("req-bad-origin", "proj-a", "AUTH-1", "Bad origin", "javascript:alert(1)"),
                _store,
                "http://localhost:5278"));

        // Unsafe credentials in URL
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Create(
                new CreateRunRequest("req-bad-creds", "proj-a", "AUTH-1", "Creds", "http://user:pass@localhost:5173"),
                _store,
                "http://localhost:5278"));

        // Cross-origin page rejected
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Pages(
                new RegisterPagesRequest(
                    "proj-a",
                    "http://localhost:5173",
                    [new PageInput("login", "http://evil.local:9999/login", "Login", Role: "guest")],
                    "req-page-bad"),
                _store));

        // Register valid page under proj-a (guest)
        await PipelineService.Pages(
            new RegisterPagesRequest(
                "proj-a",
                "http://localhost:5173",
                [new PageInput("login", "http://localhost:5173/login", "Login", Role: "guest")],
                "req-page-ok"),
            _store);

        // Create run under proj-b -> cannot use proj-a's page (cross-project rejected)
        var runB = await PipelineService.Create(
            new CreateRunRequest("req-run-b", "proj-b", "AUTH-2", "Cross project", "http://localhost:5173"),
            _store,
            "http://localhost:5278");

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Tests(
                runB.RunId,
                new RegisterTestsRequest(
                    "req-tests-cross",
                    "1",
                    [new RegisterCaseInput("E01", "browser", null, "Login", "Logs in", PageId: "login", Role: "guest",
                        Steps: [Step("open", pageId: "login")],
                        Assertions: [Step("url", value: "/login")])]),
                _store));

        // Create run under proj-a
        var runA = await PipelineService.Create(
            new CreateRunRequest("req-run-a", "proj-a", "AUTH-3", "Validation", "http://localhost:5173"),
            _store,
            "http://localhost:5278");

        // Duplicate caseId rejected
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Tests(
                runA.RunId,
                new RegisterTestsRequest(
                    "req-dup",
                    "1",
                    [
                        new RegisterCaseInput("U01", "unit", null, "One", "Exp"),
                        new RegisterCaseInput("u01", "unit", null, "Two", "Exp")
                    ]),
                _store));

        // Unknown browser action rejected
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Tests(
                runA.RunId,
                new RegisterTestsRequest(
                    "req-bad-action",
                    "1",
                    [new RegisterCaseInput("E01", "browser", null, "Eval", "Should fail", PageId: "login", Role: "guest",
                        Steps: [Step("eval", value: "window.hack()")],
                        Assertions: [Step("url", value: "/login")])]),
                _store));

        // Invalid locator prefix rejected
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Tests(
                runA.RunId,
                new RegisterTestsRequest(
                    "req-bad-locator",
                    "1",
                    [new RegisterCaseInput("E01", "browser", null, "Bad locator", "Should fail", PageId: "login", Role: "guest",
                        Steps: [Step("click", locator: "xpath://button")],
                        Assertions: [Step("visible", locator: "testid:ok")])]),
                _store));

        // Missing assertions rejected
        await Assert.ThrowsAsync<DomainValidationException>(() =>
            PipelineService.Tests(
                runA.RunId,
                new RegisterTestsRequest(
                    "req-no-assert",
                    "1",
                    [new RegisterCaseInput("E01", "browser", null, "No assert", "Should fail", PageId: "login", Role: "guest",
                        Steps: [Step("open", pageId: "login")],
                        Assertions: [])]),
                _store));

        // Valid all 13 actions & 5 locator syntaxes accepted
        var registered = await PipelineService.Tests(
            runA.RunId,
            new RegisterTestsRequest(
                "req-valid-all",
                "1",
                [new RegisterCaseInput(
                    "E01", "browser", null, "All valid", "All steps valid",
                    PageId: "login", Role: "guest",
                    Steps:
                    [
                        Step("open", pageId: "login"),
                        Step("fill", locator: "label:Username", value: "alice"),
                        Step("fill", locator: "testid:password", secretRef: "demo_pass"),
                        Step("select", locator: "css:#role", value: "user"),
                        Step("press", locator: "css:#form", value: "Enter"),
                        Step("click", locator: "role:button:Sign in")
                    ],
                    Assertions:
                    [
                        Step("url", value: "/dashboard"),
                        Step("text", locator: "text:Welcome", value: "Welcome"),
                        Step("visible", locator: "testid:banner"),
                        Step("hidden", locator: "testid:spinner"),
                        Step("count", locator: "css:.item", count: 2),
                        Step("enabled", locator: "role:button:Submit"),
                        Step("disabled", locator: "testid:locked-btn"),
                        Step("checked", locator: "label:Remember me")
                    ])]),
            _store);
        Assert.Equal(1, registered.BrowserCaseCount);
        Assert.Equal(RunStatuses.WaitingForAgent, registered.Status);
    }

    [Fact]
    public async Task EvidenceRequiredBeforePassed_AndHistoricalVerdictPreservedAfterDeletion()
    {
        var run = await PipelineService.Create(
            new CreateRunRequest(
                "req-ev-verdict",
                "proj-ev",
                "AUTH-10",
                "Evidence required for pass",
                "http://localhost:5173",
                "rev-10",
                [new AcceptanceCriterion { Id = "AC-01", Description = "Verified with log" }]),
            _store,
            "http://localhost:5278");

        var reg = await PipelineService.Tests(
            run.RunId,
            new RegisterTestsRequest(
                "req-ev-tests",
                "1",
                [new RegisterCaseInput("U01", "unit", ["AC-01"], "Unit pass", "Passes with evidence")]),
            _store);
        var attemptId = reg.Cases[0].Attempts[0].AttemptId;

        // Unit marked Passed WITHOUT any evidence -> run completes as Blocked (NEVER Passed)
        var afterUnit = await _store.WriteAsync(x => PipelineService.Unit(
            run.RunId,
            new UpdateUnitResultRequest("req-u1-pass", "U01", attemptId, AttemptStatuses.Passed, "Passed"),
            x));
        Assert.Equal(RunStatuses.Completed, afterUnit.RunStatus);
        Assert.Equal(RunVerdicts.Blocked, afterUnit.RunVerdict);

        // Attach evidence and recalculate -> now upgrades to Passed
        var afterEvidence = await _store.WriteAsync(x =>
        {
            var r = PipelineService.Need(x, run.RunId);
            r.Cases[0].Attempts[0].Artifacts.Add(new EvidenceArtifact
            {
                ArtifactId = "art-1",
                RunId = run.RunId,
                CaseId = "U01",
                AttemptId = attemptId,
                Kind = "log",
                FileName = "test.log",
                ContentType = "text/plain",
                RelativePath = "projects/proj-ev/runs/R001/unit/U01/1/art-1-test.log",
                SizeBytes = 10,
                Sha256 = "abc"
            });
            PipelineService.Recalc(r);
            return r.Verdict;
        });
        Assert.Equal(RunVerdicts.Passed, afterEvidence);

        // Delete evidence AFTER completion -> EvidenceIncomplete = true, historical Verdict MUST remain Passed!
        var afterDelete = await _store.WriteAsync(x =>
        {
            var r = PipelineService.Need(x, run.RunId);
            var art = r.Cases[0].Attempts[0].Artifacts[0];
            art.IsDeleted = true;
            art.DeletedAt = DateTimeOffset.UtcNow;
            r.EvidenceIncomplete = true;
            PipelineService.Recalc(r);
            return (r.Status, r.Verdict, r.EvidenceIncomplete);
        });
        Assert.Equal(RunStatuses.Completed, afterDelete.Status);
        Assert.Equal(RunVerdicts.Passed, afterDelete.Verdict);
        Assert.True(afterDelete.EvidenceIncomplete);
    }

    [Fact]
    public async Task FlakyAndNeedsVerification_AndNonMaskingAcCoverage()
    {
        // 1. Fail then Pass WITH revision -> Flaky (never Passed)
        var flakyRun = await PipelineService.Create(
            new CreateRunRequest(
                "req-flaky",
                "proj-v",
                "AUTH-20",
                "Flaky check",
                "http://localhost:5173",
                "sha-abc",
                [new AcceptanceCriterion { Id = "AC-01", Description = "Must pass consistently" }]),
            _store,
            "http://localhost:5278");

        var flakyReg = await PipelineService.Tests(
            flakyRun.RunId,
            new RegisterTestsRequest("req-flaky-t", "1", [new RegisterCaseInput("U01", "unit", ["AC-01"], "Flaky case", "Pass")]),
            _store);
        var att1 = flakyReg.Cases[0].Attempts[0].AttemptId;

        await _store.WriteAsync(x => PipelineService.Unit(
            flakyRun.RunId,
            new UpdateUnitResultRequest("req-f1", "U01", att1, AttemptStatuses.Failed, "Failed first"),
            x));

        // Late callback on closed attempt must throw 409
        var closedEx = await Assert.ThrowsAsync<DomainValidationException>(() =>
            _store.WriteAsync(x => PipelineService.Unit(
                flakyRun.RunId,
                new UpdateUnitResultRequest("req-f1-late", "U01", att1, AttemptStatuses.Passed, "Late pass"),
                x)));
        Assert.Equal(409, closedEx.StatusCode);

        // Retry unit with createNewAttempt=true and attach evidence -> Flaky
        var att2Resp = await _store.WriteAsync(x => PipelineService.Unit(
            flakyRun.RunId,
            new UpdateUnitResultRequest("req-f2", "U01", null, AttemptStatuses.Passed, "Passed second", CreateNewAttempt: true),
            x));
        var flakyVerdict = await _store.WriteAsync(x =>
        {
            var r = PipelineService.Need(x, flakyRun.RunId);
            r.Cases[0].Attempts.Last().Artifacts.Add(new EvidenceArtifact
            {
                ArtifactId = "art-f2",
                RunId = flakyRun.RunId,
                CaseId = "U01",
                AttemptId = att2Resp.Attempt.AttemptId,
                Kind = "log",
                FileName = "ok.log",
                ContentType = "text/plain",
                RelativePath = "x",
                SizeBytes = 5,
                Sha256 = "abc"
            });
            PipelineService.Recalc(r);
            return r.Verdict;
        });
        Assert.Equal(RunVerdicts.Flaky, flakyVerdict);

        // 2. Fail then Pass WITHOUT revision -> NeedsVerification (never Flaky, never Passed)
        var unknownRevRun = await PipelineService.Create(
            new CreateRunRequest(
                "req-nv",
                "proj-v",
                "AUTH-21",
                "No revision",
                "http://localhost:5173",
                Revision: null,
                AcceptanceCriteria: [new AcceptanceCriterion { Id = "AC-01", Description = "AC" }]),
            _store,
            "http://localhost:5278");

        var nvReg = await PipelineService.Tests(
            unknownRevRun.RunId,
            new RegisterTestsRequest("req-nv-t", "1", [new RegisterCaseInput("U01", "unit", ["AC-01"], "Case", "Pass")]),
            _store);
        await _store.WriteAsync(x => PipelineService.Unit(
            unknownRevRun.RunId,
            new UpdateUnitResultRequest("req-nv-1", "U01", nvReg.Cases[0].Attempts[0].AttemptId, AttemptStatuses.Failed, "Fail"),
            x));
        var nvAtt2 = await _store.WriteAsync(x => PipelineService.Unit(
            unknownRevRun.RunId,
            new UpdateUnitResultRequest("req-nv-2", "U01", null, AttemptStatuses.Passed, "Pass", CreateNewAttempt: true),
            x));
        var nvVerdict = await _store.WriteAsync(x =>
        {
            var r = PipelineService.Need(x, unknownRevRun.RunId);
            r.Cases[0].Attempts.Last().Artifacts.Add(new EvidenceArtifact
            {
                ArtifactId = "art-nv2",
                RunId = unknownRevRun.RunId,
                CaseId = "U01",
                AttemptId = nvAtt2.Attempt.AttemptId,
                Kind = "log",
                FileName = "ok.log",
                ContentType = "text/plain",
                RelativePath = "x",
                SizeBytes = 5,
                Sha256 = "abc"
            });
            PipelineService.Recalc(r);
            return r.Verdict;
        });
        Assert.Equal(RunVerdicts.NeedsVerification, nvVerdict);

        // 3. Unit pass + another case fail on SAME AC must NOT count AC as passed
        var maskRun = await PipelineService.Create(
            new CreateRunRequest(
                "req-mask",
                "proj-v",
                "AUTH-22",
                "Non masking",
                "http://localhost:5173",
                "rev-1",
                [
                    new AcceptanceCriterion { Id = "AC-01", Description = "Shared AC" },
                    new AcceptanceCriterion { Id = "AC-02", Description = "Uncovered AC" }
                ]),
            _store,
            "http://localhost:5278");

        var maskReg = await PipelineService.Tests(
            maskRun.RunId,
            new RegisterTestsRequest(
                "req-mask-t",
                "1",
                [
                    new RegisterCaseInput("U01", "unit", ["AC-01"], "Unit passes", "Pass"),
                    new RegisterCaseInput("U02", "unit", ["AC-01"], "Unit fails", "Pass")
                ]),
            _store);
        await _store.WriteAsync(x => PipelineService.Unit(
            maskRun.RunId,
            new UpdateUnitResultRequest("req-m1", "U01", maskReg.Cases[0].Attempts[0].AttemptId, AttemptStatuses.Passed, "Pass"),
            x));
        await _store.WriteAsync(x => PipelineService.Unit(
            maskRun.RunId,
            new UpdateUnitResultRequest("req-m2", "U02", maskReg.Cases[1].Attempts[0].AttemptId, AttemptStatuses.Failed, "Fail"),
            x));

        var view = await _store.ReadAsync(x => PipelineService.Pipeline(PipelineService.Need(x, maskRun.RunId)));
        Assert.Equal(RunVerdicts.Failed, view.Verdict);
        Assert.Equal(0, view.Progress.AcPassed);
        Assert.Contains("AC-02", view.Progress.UncoveredAcIds);
    }

    [Fact]
    public async Task InterruptRecovery_MarksActiveRunsInterruptedWithoutReplaying()
    {
        await PipelineService.Pages(
            new RegisterPagesRequest(
                "proj-int",
                "http://localhost:5173",
                [new PageInput("login", "http://localhost:5173/login", "Login", Role: "guest")],
                "req-int-pages"),
            _store);

        var activeRun = await PipelineService.Create(
            new CreateRunRequest("req-int-1", "proj-int", "INT-1", "Active crash", "http://localhost:5173"),
            _store,
            "http://localhost:5278");

        await PipelineService.Tests(
            activeRun.RunId,
            new RegisterTestsRequest(
                "req-int-t1",
                "1",
                [new RegisterCaseInput("E01", "browser", null, "Browser case", "Stays on login", PageId: "login", Role: "guest",
                    Steps: [Step("open", pageId: "login")],
                    Assertions: [Step("url", value: "/login")])]),
            _store);

        // Simulate run left in Running with an active browser attempt when server crashed
        await _store.WriteAsync(x =>
        {
            var r = PipelineService.Need(x, activeRun.RunId);
            r.Status = RunStatuses.Running;
            r.Cases[0].Status = AttemptStatuses.Running;
            r.Cases[0].Attempts[0].Status = AttemptStatuses.Running;
            return true;
        });

        // Also create a WaitingForAgent run that should stay WaitingForAgent across restart
        var waitingRun = await PipelineService.Create(
            new CreateRunRequest("req-int-2", "proj-int", "INT-2", "Waiting agent", "http://localhost:5173"),
            _store,
            "http://localhost:5278");
        await PipelineService.Tests(
            waitingRun.RunId,
            new RegisterTestsRequest(
                "req-int-t2",
                "1",
                [new RegisterCaseInput("U01", "unit", null, "Unit case", "Passes")]),
            _store);

        var recoveredCount = await PipelineService.RecoverInterruptedRunsAsync(_store);
        Assert.Equal(1, recoveredCount);

        var activeView = await _store.ReadAsync(x => PipelineService.Pipeline(PipelineService.Need(x, activeRun.RunId)));
        Assert.Equal(RunStatuses.Interrupted, activeView.Status);
        Assert.Equal(RunVerdicts.Blocked, activeView.Verdict);
        Assert.Equal(AttemptStatuses.Blocked, activeView.Cases[0].Status);
        Assert.True(activeView.Cases[0].Attempts[0].IsClosed);

        var waitingView = await _store.ReadAsync(x => PipelineService.Pipeline(PipelineService.Need(x, waitingRun.RunId)));
        Assert.Equal(RunStatuses.WaitingForAgent, waitingView.Status);
    }

    [Fact]
    public async Task SeqDeltas_ReturnsOnlyNewEventsAndFullSnapshotOnSkew()
    {
        var run = await PipelineService.Create(
            new CreateRunRequest("req-seq", "proj-seq", "SEQ-1", "Seq test", "http://localhost:5173"),
            _store,
            "http://localhost:5278");

        var reg = await PipelineService.Tests(
            run.RunId,
            new RegisterTestsRequest("req-seq-t", "1", [new RegisterCaseInput("U01", "unit", null, "Unit", "Pass")]),
            _store);
        var seqAfterReg = await _store.ReadAsync(x => PipelineService.Need(x, run.RunId).Seq);

        await _store.WriteAsync(x => PipelineService.Unit(
            run.RunId,
            new UpdateUnitResultRequest("req-seq-u", "U01", reg.Cases[0].Attempts[0].AttemptId, AttemptStatuses.Running, "Running"),
            x));

        var delta = await _store.ReadAsync(x => PipelineService.Pipeline(PipelineService.Need(x, run.RunId), seqAfterReg));
        Assert.Single(delta.Events);
        Assert.True(delta.Events[0].Seq > seqAfterReg);

        // Seq skew (client ahead of server) returns full snapshot
        var skew = await _store.ReadAsync(x => PipelineService.Pipeline(PipelineService.Need(x, run.RunId), 999));
        Assert.True(skew.Events.Count >= 3);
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
            // Ignore temp cleanup locks
        }
    }
}
