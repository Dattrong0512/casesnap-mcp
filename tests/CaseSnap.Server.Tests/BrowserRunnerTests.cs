using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using System.Text.Json;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class BrowserRunnerTests
{
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] ZipMagic = [0x50, 0x4B];
    private static readonly byte[] WebmMagic = [0x1A, 0x45, 0xDF, 0xA3];

    [Fact]
    public void IsLocalhostDevelopmentUrlOnlyAllowsHttpsLocalhostTest()
    {
        Assert.True(BrowserSafety.IsLocalhostDevelopmentUrl("https://localhost:44333/announcement"));
        Assert.False(BrowserSafety.IsLocalhostDevelopmentUrl("https://127.0.0.1:44333/announcement"));
        Assert.False(BrowserSafety.IsLocalhostDevelopmentUrl("http://localhost:44333/announcement"));
        Assert.False(BrowserSafety.IsLocalhostDevelopmentUrl("https://example.test/announcement"));
    }

    [Fact]
    public void Validate_RejectsUnsafeInvalidAndUnregisteredPlans()
    {
        var pages = new List<PageDefinition>
        {
            MakePage("login", "http://127.0.0.1:5100/login", "guest"),
            MakePage("users", "http://127.0.0.1:5100/users", "admin", profileName: "admin-session")
        };

        // Non-browser type
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("U01", type: "unit", pageId: "login", role: "guest", assertions: [new BrowserStep("url", Value: "/login")]),
            pages));

        // Unregistered pageId/role combination
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "admin", assertions: [new BrowserStep("url", Value: "/login")]),
            pages));

        // Unsafe registered URL schemes and userinfo
        foreach (var badUrl in new[] { "file:///etc/passwd", "javascript:alert(1)", "data:text/html,hi", "http://user:pass@127.0.0.1:5100/login", "/relative-only" })
        {
            var badPages = new List<PageDefinition> { MakePage("bad", badUrl, "guest") };
            Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
                MakeCase("E01", pageId: "bad", role: "guest", assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
                badPages));
        }

        // Unsafe profile name
        var badProfilePages = new List<PageDefinition> { MakePage("users", "http://127.0.0.1:5100/users", "admin", profileName: "../escape") };
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "users", role: "admin", assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
            badProfilePages));

        // Empty assertions
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", assertions: []),
            pages));

        // Interaction action inside Assertions
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", assertions: [new BrowserStep("click", Locator: "testid:submit")]),
            pages));

        // Unknown action
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", steps: [new BrowserStep("eval", Value: "window.x=1")], assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
            pages));

        // Invalid locators
        foreach (var badLocator in new[] { "#raw", "xpath://button", "testid:", "label:", "role:notarole:Ok", "role:button:", "css:div >> text=hi", "text:" })
        {
            Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
                MakeCase("E01", pageId: "login", role: "guest", assertions: [new BrowserStep("visible", Locator: badLocator)]),
                pages));
        }

        // fill requires exactly one of Value or SecretRef, and SecretRef must be a safe ID
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", steps: [new BrowserStep("fill", Locator: "testid:pw")], assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
            pages));
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", steps: [new BrowserStep("fill", Locator: "testid:pw", Value: "abc", SecretRef: "pw_ref")], assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
            pages));
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", steps: [new BrowserStep("fill", Locator: "testid:pw", SecretRef: "../secret")], assertions: [new BrowserStep("visible", Locator: "testid:ok")]),
            pages));

        // open referencing unregistered role/page
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", steps: [new BrowserStep("open", PageId: "users", Role: "guest")], assertions: [new BrowserStep("url", Value: "/users")]),
            pages));

        // count negative or missing, url unsafe scheme, checked invalid value
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", assertions: [new BrowserStep("count", Locator: "css:.row", Count: -1)]),
            pages));
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", assertions: [new BrowserStep("url", Value: "javascript:alert(1)")]),
            pages));
        Assert.Throws<DomainValidationException>(() => BrowserRunner.Validate(
            MakeCase("E01", pageId: "login", role: "guest", assertions: [new BrowserStep("checked", Locator: "testid:agree", Value: "maybe")]),
            pages));
    }

    [Fact]
    public void Validate_AcceptsAllSupportedActionsAndLocatorSyntaxes()
    {
        var pages = new List<PageDefinition>
        {
            MakePage("users", "http://127.0.0.1:5100/users", "admin", profileName: "admin-session"),
            MakePage("login", "http://127.0.0.1:5100/login", "guest")
        };

        var testCase = MakeCase(
            "E10",
            pageId: "users",
            role: "admin",
            steps:
            [
                new BrowserStep("click", Locator: "role:button:Unlock User"),
                new BrowserStep("open", PageId: "login", Role: "guest"),
                new BrowserStep("fill", Locator: "label:Username", Value: "alice"),
                new BrowserStep("fill", Locator: "testid:password-input", SecretRef: "alice_password"),
                new BrowserStep("select", Locator: "css:#region-select", Value: "us"),
                new BrowserStep("press", Locator: "testid:password-input", Value: "Enter")
            ],
            assertions:
            [
                new BrowserStep("url", Value: "/dashboard"),
                new BrowserStep("text", Locator: "testid:welcome-msg", Value: "Welcome"),
                new BrowserStep("visible", Locator: "text:Signed in"),
                new BrowserStep("hidden", Locator: "testid:error-banner"),
                new BrowserStep("count", Locator: "css:.item-row", Count: 2),
                new BrowserStep("enabled", Locator: "role:button:Logout"),
                new BrowserStep("disabled", Locator: "testid:locked-btn"),
                new BrowserStep("checked", Locator: "testid:remember-me")
            ]);

        BrowserRunner.Validate(testCase, pages);
    }

    [Fact]
    public async Task RunAsync_PassFlow_ExecutesAllActions_CapturesRedactedPng_RedactsSecrets_AndNeverSavesState()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        using var env = new TempDataEnv();
        const string secretPassword = "SuperSecret!Password999";
        await env.WriteSecretAsync("alice_pw", secretPassword);

        var pages = new List<PageDefinition>
        {
            MakePage("login", $"{fixture.BaseUrl}/login", "guest", readyCondition: "testid:login-form")
        };

        var run = MakeRun(fixture.BaseUrl);
        var testCase = MakeCase(
            "E01",
            pageId: "login",
            role: "guest",
            steps:
            [
                new BrowserStep("fill", Locator: "label:Username", Value: "alice"),
                new BrowserStep("fill", Locator: "testid:password", SecretRef: "alice_pw"),
                new BrowserStep("select", Locator: "testid:region", Value: "eu"),
                new BrowserStep("click", Locator: "testid:remember"),
                new BrowserStep("press", Locator: "testid:password", Value: "Enter")
            ],
            assertions:
            [
                new BrowserStep("url", Value: "/dashboard"),
                new BrowserStep("text", Locator: "testid:greeting", Value: "Welcome alice (eu)"),
                new BrowserStep("visible", Locator: "text:Session Active"),
                new BrowserStep("hidden", Locator: "testid:hidden-note"),
                new BrowserStep("count", Locator: "css:.metric-card", Count: 3),
                new BrowserStep("enabled", Locator: "role:button:Sign out"),
                new BrowserStep("disabled", Locator: "testid:readonly-action"),
                new BrowserStep("checked", Locator: "testid:remember-state")
            ]);
        var attempt = MakeAttempt(testCase);

        await using var runner = new BrowserRunner(env.Store);
        await runner.RunAsync(run, testCase, attempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Passed, attempt.Status);
        Assert.Equal("casesnap-mcp", attempt.Source);
        Assert.True(attempt.IsClosed);
        Assert.NotNull(attempt.StartedAt);
        Assert.NotNull(attempt.CompletedAt);
        Assert.True(attempt.DurationMs >= 0);
        Assert.Null(attempt.FailedStep);
        Assert.False(string.IsNullOrWhiteSpace(attempt.Actual));

        // Must NOT save state or mutate run/case
        Assert.False(File.Exists(Path.Combine(env.DataRoot, "state.json")));
        Assert.Empty(await env.Store.ReadAsync(s => s.Runs));
        Assert.Equal(AttemptStatuses.Pending, testCase.Status);
        Assert.Equal(1, run.Seq);

        // Every completed browser case includes a redacted PNG and private WebM.
        var png = Assert.Single(attempt.Artifacts, a => a.Kind == "screenshot");
        var video = Assert.Single(attempt.Artifacts, a => a.Kind == "video");
        Assert.True(video.IsSensitive);
        Assert.False(video.Redacted);
        var videoBytes = await File.ReadAllBytesAsync(env.Store.ResolveDataFile(video.RelativePath));
        Assert.True(videoBytes.Length > 100 && videoBytes.Take(WebmMagic.Length).SequenceEqual(WebmMagic));
        Assert.DoesNotContain(attempt.Artifacts, a => a.Kind == "trace");
        Assert.Equal("screenshot", png.Kind);
        Assert.Equal("image/png", png.ContentType);
        Assert.True(png.Redacted);
        Assert.False(png.IsSensitive);
        var pngPath = env.Store.ResolveDataFile(png.RelativePath);
        Assert.True(File.Exists(pngPath));
        var pngBytes = await File.ReadAllBytesAsync(pngPath);
        Assert.True(pngBytes.Take(PngMagic.Length).SequenceEqual(PngMagic));
        Assert.Equal(PathSafety.ComputeSha256Hex(pngBytes), png.Sha256);

        // Secret must never leak into any attempt field or artifact preview
        var serialized = JsonSerializer.Serialize(attempt);
        Assert.DoesNotContain(secretPassword, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_FailureFlow_EnforcesRelativeExactUrl_AndPersistsRedactedPngPlusSensitiveTraceAndVideo()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        using var env = new TempDataEnv();
        await env.WriteSecretAsync("alice_pw", "SuperSecret!Password999");

        var pages = new List<PageDefinition>
        {
            MakePage("login", $"{fixture.BaseUrl}/login", "guest")
        };

        var run = MakeRun(fixture.BaseUrl);
        // Logs in -> lands on /dashboard, but assertion expects exact /dash (not prefix!)
        var testCase = MakeCase(
            "E03",
            pageId: "login",
            role: "guest",
            steps:
            [
                new BrowserStep("fill", Locator: "label:Username", Value: "alice"),
                new BrowserStep("fill", Locator: "testid:password", SecretRef: "alice_pw"),
                new BrowserStep("click", Locator: "role:button:Sign in")
            ],
            assertions:
            [
                new BrowserStep("url", Value: "/dash")
            ]);
        var attempt = MakeAttempt(testCase);

        await using var runner = new BrowserRunner(env.Store);
        await runner.RunAsync(run, testCase, attempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Failed, attempt.Status);
        Assert.Equal("casesnap-mcp", attempt.Source);
        Assert.True(attempt.IsClosed);
        Assert.False(string.IsNullOrWhiteSpace(attempt.FailedStep));
        Assert.Contains("/dashboard", attempt.Actual ?? string.Empty, StringComparison.Ordinal);

        // Redacted PNG + sensitive trace.zip + sensitive video.webm
        var png = Assert.Single(attempt.Artifacts, a => a.Kind == "screenshot");
        var trace = Assert.Single(attempt.Artifacts, a => a.Kind == "trace");
        var video = Assert.Single(attempt.Artifacts, a => a.Kind == "video");

        Assert.True(png.Redacted);
        Assert.False(png.IsSensitive);
        Assert.Equal("trace.zip", trace.FileName);
        Assert.True(trace.IsSensitive);
        Assert.False(trace.Redacted);
        Assert.Equal("video.webm", video.FileName);
        Assert.True(video.IsSensitive);
        Assert.False(video.Redacted);

        var pngBytes = await File.ReadAllBytesAsync(env.Store.ResolveDataFile(png.RelativePath));
        var traceBytes = await File.ReadAllBytesAsync(env.Store.ResolveDataFile(trace.RelativePath));
        var videoBytes = await File.ReadAllBytesAsync(env.Store.ResolveDataFile(video.RelativePath));

        Assert.True(pngBytes.Take(PngMagic.Length).SequenceEqual(PngMagic));
        Assert.True(traceBytes.Take(ZipMagic.Length).SequenceEqual(ZipMagic));
        Assert.True(videoBytes.Length > 100);
        Assert.True(videoBytes.Take(WebmMagic.Length).SequenceEqual(WebmMagic));
    }

    [Fact]
    public async Task RunAsync_MultiRoleOpenAndProfiles_IsolatesRoleContextsAndCases()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync(initiallyLocked: true);
        using var env = new TempDataEnv();
        await env.WriteSecretAsync("alice_pw", "SuperSecret!Password999");

        // Write admin profile storageState with admin_session cookie
        var origin = new Uri(fixture.BaseUrl);
        await env.WriteProfileCookieAsync("admin-profile", origin.Host, "admin_session", "valid-admin-token");

        var pages = new List<PageDefinition>
        {
            MakePage("users", $"{fixture.BaseUrl}/users", "admin", profileName: "admin-profile"),
            MakePage("login", $"{fixture.BaseUrl}/login", "guest")
        };

        var run = MakeRun(fixture.BaseUrl);
        var testCase = MakeCase(
            "E04",
            pageId: "users",
            role: "admin",
            steps:
            [
                new BrowserStep("click", Locator: "role:button:Unlock alice"),
                new BrowserStep("open", PageId: "login", Role: "guest"),
                new BrowserStep("fill", Locator: "label:Username", Value: "alice"),
                new BrowserStep("fill", Locator: "testid:password", SecretRef: "alice_pw"),
                new BrowserStep("click", Locator: "role:button:Sign in")
            ],
            assertions:
            [
                new BrowserStep("url", Value: "/dashboard"),
                new BrowserStep("text", Locator: "testid:admin-cookie-leak", Value: "admin_cookie=none")
            ]);
        var attempt = MakeAttempt(testCase);

        await using var runner = new BrowserRunner(env.Store);
        await runner.RunAsync(run, testCase, attempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Passed, attempt.Status);
        Assert.True(attempt.IsClosed);

        // Second independent guest case must start with a clean context (no login cookie from E04)
        var case2 = MakeCase(
            "E05",
            pageId: "login",
            role: "guest",
            assertions:
            [
                new BrowserStep("text", Locator: "testid:session-status", Value: "anonymous")
            ]);
        var attempt2 = MakeAttempt(case2);
        await runner.RunAsync(run, case2, attempt2, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Passed, attempt2.Status);
    }

    [Fact]
    public async Task RunAsync_AmbiguousLocator_FailsWithDiagnosticAndFailureArtifacts()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        using var env = new TempDataEnv();
        var pages = new List<PageDefinition>
        {
            MakePage("ambiguous", $"{fixture.BaseUrl}/ambiguous", "guest")
        };

        var run = MakeRun(fixture.BaseUrl);
        var testCase = MakeCase(
            "E06",
            pageId: "ambiguous",
            role: "guest",
            steps: [new BrowserStep("click", Locator: "testid:dup-btn")],
            assertions: [new BrowserStep("visible", Locator: "testid:dup-btn")]);
        var attempt = MakeAttempt(testCase);

        await using var runner = new BrowserRunner(env.Store);
        await runner.RunAsync(run, testCase, attempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Failed, attempt.Status);
        Assert.True(attempt.IsClosed);
        Assert.Contains("Ambiguous", attempt.Actual ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(attempt.Artifacts, a => a.Kind == "screenshot" && a.Redacted);
        Assert.Contains(attempt.Artifacts, a => a.Kind == "trace" && a.IsSensitive);
        Assert.Contains(attempt.Artifacts, a => a.Kind == "video" && a.IsSensitive);
    }

    [Fact]
    public async Task RunAsync_RejectsUnsafeRedirectSubrequestsAndServiceWorkers()
    {
        await using var externalFixture = await ExternalOriginFixture.StartAsync();
        await using var fixture = await DynamicAuthFixture.StartAsync(externalBaseUrl: externalFixture.BaseUrl);
        using var env = new TempDataEnv();
        var pages = new List<PageDefinition>
        {
            MakePage("unsafe-redirect", $"{fixture.BaseUrl}/redirect-external", "guest"),
            MakePage("unsafe-subreq", $"{fixture.BaseUrl}/unsafe-subrequests", "guest"),
            MakePage("sw-page", $"{fixture.BaseUrl}/sw-test", "guest")
        };

        var run = MakeRun(fixture.BaseUrl);
        await using var runner = new BrowserRunner(env.Store);

        // 1. Cross-origin 302 redirect must be blocked before contacting external server
        var redirectCase = MakeCase(
            "E07",
            pageId: "unsafe-redirect",
            role: "guest",
            assertions: [new BrowserStep("url", Value: "/redirect-external")]);
        var redirectAttempt = MakeAttempt(redirectCase);
        await runner.RunAsync(run, redirectCase, redirectAttempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Failed, redirectAttempt.Status);
        Assert.Equal(0, externalFixture.HitCount);
        Assert.Contains(redirectAttempt.Diagnostics, d => d.Contains("Blocked", StringComparison.OrdinalIgnoreCase));

        // 2. Cross-origin subrequests (fetch + img) must be aborted without hitting external server
        var subreqCase = MakeCase(
            "E08",
            pageId: "unsafe-subreq",
            role: "guest",
            assertions: [new BrowserStep("text", Locator: "testid:fetch-result", Value: "blocked")]);
        var subreqAttempt = MakeAttempt(subreqCase);
        await runner.RunAsync(run, subreqCase, subreqAttempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Passed, subreqAttempt.Status);
        Assert.Equal(0, externalFixture.HitCount);
        Assert.Contains(subreqAttempt.Diagnostics, d => d.Contains("Blocked", StringComparison.OrdinalIgnoreCase));

        // 3. Service worker registration must be blocked
        var swCase = MakeCase(
            "E09",
            pageId: "sw-page",
            role: "guest",
            assertions: [new BrowserStep("text", Locator: "testid:sw-status", Value: "sw-blocked")]);
        var swAttempt = MakeAttempt(swCase);
        await runner.RunAsync(run, swCase, swAttempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Passed, swAttempt.Status);
        Assert.Equal(0, fixture.ServiceWorkerScriptHits);
    }

    [Fact]
    public async Task RunAsync_MissingSecretOrProfile_MarksAttemptBlocked()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        using var env = new TempDataEnv();
        var pages = new List<PageDefinition>
        {
            MakePage("login", $"{fixture.BaseUrl}/login", "guest"),
            MakePage("admin", $"{fixture.BaseUrl}/users", "admin", profileName: "missing-profile")
        };

        var run = MakeRun(fixture.BaseUrl);
        await using var runner = new BrowserRunner(env.Store);

        var missingSecretCase = MakeCase(
            "E11",
            pageId: "login",
            role: "guest",
            steps: [new BrowserStep("fill", Locator: "testid:password", SecretRef: "no_such_secret")],
            assertions: [new BrowserStep("visible", Locator: "testid:login-form")]);
        var secretAttempt = MakeAttempt(missingSecretCase);
        await runner.RunAsync(run, missingSecretCase, secretAttempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Blocked, secretAttempt.Status);
        Assert.True(secretAttempt.IsClosed);

        var missingProfileCase = MakeCase(
            "E12",
            pageId: "admin",
            role: "admin",
            assertions: [new BrowserStep("visible", Locator: "testid:users-page")]);
        var profileAttempt = MakeAttempt(missingProfileCase);
        await runner.RunAsync(run, missingProfileCase, profileAttempt, pages, CancellationToken.None);

        Assert.Equal(AttemptStatuses.Blocked, profileAttempt.Status);
        Assert.True(profileAttempt.IsClosed);
    }

    [Fact]
    public async Task RunAsync_Cancellation_ClosesAttemptCleanlyAsCancelled()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        using var env = new TempDataEnv();
        var pages = new List<PageDefinition>
        {
            MakePage("slow", $"{fixture.BaseUrl}/slow", "guest")
        };

        var run = MakeRun(fixture.BaseUrl);
        var testCase = MakeCase(
            "E13",
            pageId: "slow",
            role: "guest",
            assertions: [new BrowserStep("visible", Locator: "testid:done")]);
        var attempt = MakeAttempt(testCase);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        await using var runner = new BrowserRunner(env.Store);
        await runner.RunAsync(run, testCase, attempt, pages, cts.Token);

        Assert.Equal(AttemptStatuses.Cancelled, attempt.Status);
        Assert.True(attempt.IsClosed);
        Assert.NotNull(attempt.CompletedAt);
    }

    [Fact]
    public async Task Reproduce_UsesSavedCase_ControlsVisibleRun_AndPreservesOriginalVerdict()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        await using var app = new CaseSnapApiFactory();
        using var client = app.CreateClient();
        var store = app.Services.GetRequiredService<JsonDataStore>();
        var page = MakePage("login", $"{fixture.BaseUrl}/login", "guest");
        var run = MakeRun(fixture.BaseUrl);
        run.Status = RunStatuses.Completed;
        run.Verdict = RunVerdicts.Failed;
        run.PlanLocked = true;
        var test = MakeCase("E03", assertions: [new BrowserStep("visible", Locator: "testid:login-form")]);
        test.Status = AttemptStatuses.Failed;
        var original = MakeAttempt(test);
        original.IsClosed = true;
        original.Status = AttemptStatuses.Failed;
        original.Summary = "original failed";
        test.Attempts.Add(original);
        run.Cases.Add(test);
        run.Cases.Add(MakeCase("U01", type: "unit"));
        await store.WriteAsync(state =>
        {
            state.Projects["proj"] = new ProjectProfile { ProjectId = "proj", Environment = fixture.BaseUrl };
            state.Pages[page.Key] = page;
            state.Runs[run.RunId] = run;
            return true;
        });
        const string path = "/api/runs/R001/cases/E03/reproduce";
        Task<HttpResponseMessage> Act(string action) => client.PostAsJsonAsync(path, new { action });
        async Task<JsonElement> State() => await client.GetFromJsonAsync<JsonElement>(path);
        async Task<JsonElement> WaitFor(string target)
        {
            var until = DateTime.UtcNow.AddSeconds(25);
            while (true)
            {
                var state = await State();
                if (state.GetProperty("status").GetString() == target) return state;
                if (DateTime.UtcNow > until || state.GetProperty("status").GetString() is "Failed" or "Blocked")
                    Assert.Fail(state.ToString());
                await Task.Delay(70);
            }
        }

        Assert.Equal("Idle", (await State()).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Act("inject")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path.Replace("E03", "unknown"))).StatusCode);
        Assert.False((await client.PostAsJsonAsync(path.Replace("E03", "U01"), new { action = "start" })).IsSuccessStatusCode);
        (await Act("start")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Act("start")).StatusCode);
        (await Act("pause")).EnsureSuccessStatusCode();
        await WaitFor("Paused");
        (await Act("resume")).EnsureSuccessStatusCode();
        var result = await WaitFor("Passed");
        var history = Assert.Single(result.GetProperty("history").EnumerateArray());
        foreach (var kind in new[] { "screenshot", "video" })
        {
            var artifact = Assert.Single(history.GetProperty("artifacts").EnumerateArray(), a => a.GetProperty("kind").GetString() == kind);
            var bytes = await client.GetByteArrayAsync(artifact.GetProperty("url").GetString());
            Assert.True(bytes.Length > 100);
            Assert.True(bytes.AsSpan().StartsWith(kind == "screenshot" ? PngMagic : WebmMagic));
        }
        (await Act("start")).EnsureSuccessStatusCode();
        (await Act("stop")).EnsureSuccessStatusCode();
        Assert.Equal(2, (await WaitFor("Cancelled")).GetProperty("history").GetArrayLength());
        var saved = await store.ReadAsync(state => state.Runs["R001"]);
        Assert.Equal(RunVerdicts.Failed, saved.Verdict);
        var savedCase = Assert.Single(saved.Cases, c => c.CaseId == "E03");
        Assert.Equal(AttemptStatuses.Failed, savedCase.Status);
        Assert.Equal("original failed", Assert.Single(savedCase.Attempts).Summary);
    }

    [Fact]
    public async Task AccountSecret_UsesOnlyRegisteredPageOrigin_MasksMediaAndConfirmsHandoff()
    {
        await using var fixture = await DynamicAuthFixture.StartAsync();
        await using var app = new CaseSnapApiFactory();
        using var client = app.CreateClient();
        var store = app.Services.GetRequiredService<JsonDataStore>();
        var page = MakePage("login", $"{fixture.BaseUrl}/login", "guest");
        await store.WriteAsync(state => state.Projects["proj"] = new ProjectProfile
        {
            ProjectId = "proj", Environment = fixture.BaseUrl, AllowedOrigins = [fixture.BaseUrl]
        });
        var password = "SuperSecret!Password999";
        using var save = await client.PostAsJsonAsync("/api/profiles", new
        {
            projectId = "proj", url = page.Url, name = "Alice QA", username = "alice", password, note = "Continue"
        });
        Assert.DoesNotContain(password, await save.Content.ReadAsStringAsync());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(HttpStatusCode.NotImplemented, save.StatusCode);
            var profiles = await client.GetFromJsonAsync<JsonElement>($"/api/profiles?projectId=proj&url={Uri.EscapeDataString(page.Url)}");
            Assert.Empty(profiles.GetProperty("profiles").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, profiles.GetProperty("activeId").ValueKind);
            return;
        }
        save.EnsureSuccessStatusCode();
        var test = MakeCase("E03", steps: [
            new BrowserStep("fill", Locator:"label:Username", SecretRef:"account.username"),
            new BrowserStep("fill", Locator:"testid:password", SecretRef:"account.password"),
            new BrowserStep("press", Locator:"testid:password", Value:"Enter")],
            assertions: [new BrowserStep("url", Value:"/dashboard")]);
        var attempt = MakeAttempt(test);
        var runner = app.Services.GetRequiredService<BrowserRunner>();
        await runner.RunAsync(MakeRun(fixture.BaseUrl), test, attempt, [page], CancellationToken.None);
        Assert.Equal(AttemptStatuses.Passed, attempt.Status);
        Assert.Equal("Alice QA", test.LoginAccountName);
        Assert.Equal(page.Url, test.LoginUrl);
        Assert.DoesNotContain(password, JsonSerializer.Serialize(attempt));
        Assert.Contains(attempt.Artifacts, a => a.Kind == "video" && a.IsSensitive);
        test.Steps[1] = new BrowserStep("fill", Locator:"label:Username", SecretRef:"account.password");
        var blocked = MakeAttempt(test);
        await runner.RunAsync(MakeRun(fixture.BaseUrl), test, blocked, [page], CancellationToken.None);
        Assert.Equal(AttemptStatuses.Blocked, blocked.Status);
        Assert.Null(test.LoginAccountName);
        Assert.Null(test.LoginUrl);
        Assert.DoesNotContain(blocked.Artifacts, a => a.Kind == "trace");
    }

    [Fact]
    public async Task AccountSecret_ExplicitAccountRefsUseOneScopedAccount()
    {
        if (!OperatingSystem.IsWindows()) { return; }
        await using var fixture = await DynamicAuthFixture.StartAsync();
        await using var app = new CaseSnapApiFactory();
        using var client = app.CreateClient();
        var page = MakePage("login", $"{fixture.BaseUrl}/login", "guest");
        var account = new { projectId = "proj", url = page.Url, name = "Alice QA", role = "admin", username = "alice", password = "SuperSecret!Password999" };
        (await client.PostAsJsonAsync("/api/projects", new { projectId = "proj", urls = new[] { page.Url } })).EnsureSuccessStatusCode();
        var first = await client.PostAsJsonAsync("/api/profiles", account);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activeId").GetString();
        var second = await client.PostAsJsonAsync("/api/profiles", account with { username = "bob", name = "Bob", role = "guest" });
        var secondId = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activeId").GetString();
        var test = MakeCase("E04", steps: [
            new BrowserStep("fill", Locator:"label:Username", SecretRef:$"account.{firstId}.username"),
            new BrowserStep("fill", Locator:"testid:password", SecretRef:$"account.{firstId}.password"),
            new BrowserStep("press", Locator:"testid:password", Value:"Enter")],
            assertions: [new BrowserStep("url", Value:"/dashboard")]);
        var attempt = MakeAttempt(test);
        var runner = app.Services.GetRequiredService<BrowserRunner>();
        await runner.RunAsync(MakeRun(fixture.BaseUrl), test, attempt, [page], CancellationToken.None);
        Assert.Equal(AttemptStatuses.Passed, attempt.Status);
        Assert.Equal("Alice QA", test.LoginAccountName);
        test.Steps[1] = new BrowserStep("fill", Locator:"testid:password", SecretRef:$"account.{secondId}.password");
        var mismatch = MakeAttempt(test);
        await runner.RunAsync(MakeRun(fixture.BaseUrl), test, mismatch, [page], CancellationToken.None);
        Assert.Equal(AttemptStatuses.Blocked, mismatch.Status);
        Assert.Null(test.LoginAccountName);
    }

    private static PageDefinition MakePage(
        string pageId,
        string url,
        string role,
        string? profileName = null,
        string? readyCondition = null) => new()
    {
        Key = $"proj|{url}|{pageId}|{role}",
        ProjectId = "proj",
        Environment = "http://127.0.0.1",
        PageId = pageId,
        Url = url,
        Role = role,
        ProfileName = profileName,
        ReadyCondition = readyCondition
    };

    private static TestRun MakeRun(string environment) => new()
    {
        RunId = "R001",
        ProjectId = "proj",
        TicketId = "AUTH-123",
        Title = "Auth browser tests",
        Environment = environment
    };

    private static RunCase MakeCase(
        string caseId,
        string type = "browser",
        string? pageId = "login",
        string role = "guest",
        List<BrowserStep>? steps = null,
        List<BrowserStep>? assertions = null) => new()
    {
        CaseId = caseId,
        Type = type,
        Title = $"Case {caseId}",
        Expected = $"Expected outcome for {caseId}",
        PageId = pageId,
        Role = role,
        Steps = steps ?? [],
        Assertions = assertions ?? []
    };

    private static TestAttempt MakeAttempt(RunCase testCase) => new()
    {
        AttemptId = $"att-{testCase.CaseId.ToLowerInvariant()}-1",
        AttemptNumber = 1,
        Expected = testCase.Expected
    };

    private sealed class TempDataEnv : IDisposable
    {
        public string DataRoot { get; }
        public JsonDataStore Store { get; }

        public TempDataEnv()
        {
            DataRoot = Path.Combine(Path.GetTempPath(), "casesnap-browser-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataRoot);
            var options = Microsoft.Extensions.Options.Options.Create(new CaseSnapOptions { DataDirectory = DataRoot });
            Store = new JsonDataStore(options, new StubHostEnvironment(DataRoot));
        }

        public async Task WriteSecretAsync(string secretRef, string value)
        {
            var secretsPath = Path.Combine(DataRoot, "secrets.json");
            Dictionary<string, string> secrets = File.Exists(secretsPath)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(secretsPath)) ?? new()
                : new();
            secrets[secretRef] = value;
            await File.WriteAllTextAsync(secretsPath, JsonSerializer.Serialize(secrets));
        }

        public async Task WriteProfileCookieAsync(string profileName, string domain, string cookieName, string cookieValue)
        {
            var profilesDir = Path.Combine(DataRoot, "profiles");
            Directory.CreateDirectory(profilesDir);
            var storageState = new
            {
                cookies = new[]
                {
                    new
                    {
                        name = cookieName,
                        value = cookieValue,
                        domain,
                        path = "/",
                        expires = -1,
                        httpOnly = false,
                        secure = false,
                        sameSite = "Lax"
                    }
                },
                origins = Array.Empty<object>()
            };
            await File.WriteAllTextAsync(
                Path.Combine(profilesDir, $"{profileName}.json"),
                JsonSerializer.Serialize(storageState));
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(DataRoot))
                {
                    Directory.Delete(DataRoot, recursive: true);
                }
            }
            catch
            {
                // Ignore transient cleanup locks.
            }
        }
    }

    private sealed class StubHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "CaseSnap.Server.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class ExternalOriginFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Func<int> _getHits;
        public int HitCount => _getHits();
        public string BaseUrl { get; }

        private ExternalOriginFixture(WebApplication app, string baseUrl, Func<int> getHits)
        {
            _app = app;
            BaseUrl = baseUrl;
            _getHits = getHits;
        }

        public static async Task<ExternalOriginFixture> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var hits = 0;

            app.Map("/{**catchAll}", () =>
            {
                Interlocked.Increment(ref hits);
                return Results.Text("external-reached", "text/plain");
            });

            await app.StartAsync();
            return new ExternalOriginFixture(app, app.Urls.First(), () => Volatile.Read(ref hits));
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class DynamicAuthFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Func<int> _getSwHits;
        public string BaseUrl { get; }
        public int ServiceWorkerScriptHits => _getSwHits();

        private DynamicAuthFixture(WebApplication app, string baseUrl, Func<int> getSwHits)
        {
            _app = app;
            BaseUrl = baseUrl;
            _getSwHits = getSwHits;
        }

        public static async Task<DynamicAuthFixture> StartAsync(bool initiallyLocked = false, string? externalBaseUrl = null)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();

            var locked = initiallyLocked;
            var swHits = 0;

            app.MapGet("/login", (HttpContext ctx) =>
            {
                var sessionUser = ctx.Request.Cookies["user_session"];
                var status = string.IsNullOrEmpty(sessionUser) ? "anonymous" : $"logged-in:{sessionUser}";
                return Results.Content($$"""
                    <!doctype html>
                    <html><body>
                    <div data-testid="session-status">{{status}}</div>
                    <form data-testid="login-form" method="post" action="/login">
                      <label for="u">Username</label>
                      <input id="u" name="username" type="text" />
                      <label for="p">Password</label>
                      <input id="p" name="password" data-testid="password" type="password" />
                      <select data-testid="region" name="region">
                        <option value="us">US</option>
                        <option value="eu">EU</option>
                      </select>
                      <input id="rem" data-testid="remember" name="remember" type="checkbox" value="1" />
                      <button type="submit">Sign in</button>
                    </form>
                    </body></html>
                    """, "text/html");
            });

            app.MapPost("/login", async (HttpContext ctx) =>
            {
                var form = await ctx.Request.ReadFormAsync();
                var user = form["username"].ToString();
                var pw = form["password"].ToString();
                var region = form["region"].ToString();
                var remember = form["remember"].ToString();

                if (locked || user != "alice" || pw != "SuperSecret!Password999")
                {
                    return Results.Redirect("/login?error=denied");
                }

                ctx.Response.Cookies.Append("user_session", $"{user}|{region}|{remember}");
                return Results.Redirect("/dashboard");
            });

            app.MapGet("/dashboard", (HttpContext ctx) =>
            {
                var session = ctx.Request.Cookies["user_session"] ?? "guest|us|";
                var parts = session.Split('|');
                var user = parts.ElementAtOrDefault(0) ?? "guest";
                var region = parts.ElementAtOrDefault(1) ?? "us";
                var rememberChecked = parts.ElementAtOrDefault(2) == "1" ? "checked" : "";
                var adminCookie = ctx.Request.Cookies["admin_session"] ?? "none";

                return Results.Content($$"""
                    <!doctype html>
                    <html><body>
                    <h1 data-testid="greeting">Welcome {{user}} ({{region}})</h1>
                    <p>Session Active</p>
                    <div data-testid="admin-cookie-leak">admin_cookie={{adminCookie}}</div>
                    <div data-testid="hidden-note" style="display:none">secret hidden</div>
                    <div class="metric-card">A</div>
                    <div class="metric-card">B</div>
                    <div class="metric-card">C</div>
                    <button type="button">Sign out</button>
                    <button data-testid="readonly-action" type="button" disabled>Locked</button>
                    <input data-testid="remember-state" type="checkbox" {{rememberChecked}} />
                    </body></html>
                    """, "text/html");
            });

            app.MapGet("/users", (HttpContext ctx) =>
            {
                if (ctx.Request.Cookies["admin_session"] != "valid-admin-token")
                {
                    return Results.StatusCode((int)HttpStatusCode.Forbidden);
                }

                return Results.Content("""
                    <!doctype html>
                    <html><body>
                    <div data-testid="users-page">Admin Users</div>
                    <form method="post" action="/users/unlock">
                      <button type="submit">Unlock alice</button>
                    </form>
                    </body></html>
                    """, "text/html");
            });

            app.MapPost("/users/unlock", (HttpContext ctx) =>
            {
                if (ctx.Request.Cookies["admin_session"] != "valid-admin-token")
                {
                    return Results.StatusCode((int)HttpStatusCode.Forbidden);
                }

                locked = false;
                return Results.Redirect("/users?unlocked=1");
            });

            app.MapGet("/ambiguous", () => Results.Content("""
                <!doctype html>
                <html><body>
                <button data-testid="dup-btn">First</button>
                <button data-testid="dup-btn">Second</button>
                </body></html>
                """, "text/html"));

            app.MapGet("/redirect-external", () => Results.Redirect($"{externalBaseUrl}/evil"));

            app.MapGet("/unsafe-subrequests", () => Results.Content($$"""
                <!doctype html>
                <html><body>
                <img src="{{externalBaseUrl}}/pixel.png" />
                <div data-testid="fetch-result">pending</div>
                <script>
                  fetch("{{externalBaseUrl}}/exfil")
                    .then(() => { document.querySelector('[data-testid="fetch-result"]').textContent = "leaked"; })
                    .catch(() => { document.querySelector('[data-testid="fetch-result"]').textContent = "blocked"; });
                </script>
                </body></html>
                """, "text/html"));

            app.MapGet("/sw.js", () =>
            {
                Interlocked.Increment(ref swHits);
                return Results.Content("self.addEventListener('fetch', () => {});", "application/javascript");
            });

            app.MapGet("/sw-test", () => Results.Content("""
                <!doctype html>
                <html><body>
                <div data-testid="sw-status">pending</div>
                <script>
                  (async () => {
                    const el = document.querySelector('[data-testid="sw-status"]');
                    if (!('serviceWorker' in navigator)) {
                      el.textContent = 'sw-blocked';
                      return;
                    }
                    try {
                      await navigator.serviceWorker.register('/sw.js');
                      el.textContent = 'sw-registered';
                    } catch {
                      el.textContent = 'sw-blocked';
                    }
                  })();
                </script>
                </body></html>
                """, "text/html"));

            app.MapGet("/slow", async (CancellationToken ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
                return Results.Content("<div data-testid='done'>done</div>", "text/html");
            });

            await app.StartAsync();
            return new DynamicAuthFixture(app, app.Urls.First(), () => Volatile.Read(ref swHits));
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
