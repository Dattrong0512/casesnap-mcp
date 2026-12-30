using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class UpdateWorkflowAndEndpointsTests : IAsyncDisposable
{
    private readonly List<string> _tempDirs = [];
    private readonly List<IAsyncDisposable> _disposables = [];

    [Fact]
    public async Task MissingSigningKey_DisablesManualAndAutomaticUpdatesWithoutContactingFeed()
    {
        using var rsa = RSA.Create(2048);
        await using var feed = await LocalReleaseFeedServer.StartAsync(rsa, []);
        await using var host = await StartUpdateHostAsync(
            CreateTempDir("unconfigured"), CreateTempDir("install"), feed, "", new TestClock(DateTimeOffset.UtcNow));
        var response = await host.Client.PostAsync("/api/update/check", null);
        response.EnsureSuccessStatusCode();
        var status = await response.Content.ReadFromJsonAsync<UpdateStatusResponse>();
        Assert.NotNull(status);
        Assert.False(status.Available);
        Assert.False(status.ShowPopup);
        Assert.Contains("not configured", status.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, feed.ReleasesRequestCount);
    }

    [Fact]
    public async Task BackgroundCheck_AfterReady_SelectsStableCompatibleRelease_AndThrottlesTo24Hours()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("bg-data");
        var installDir = CreateTempDir("bg-install");
        var assetBytes = CreateZipPayload("1.1.0");

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [
                ReleaseFixture.CreateDraft("2.0.0", assetBytes),
                ReleaseFixture.CreatePrerelease("1.2.0-rc.1", assetBytes),
                ReleaseFixture.CreateStable("1.1.5", "linux", "arm64", "casesnap-mcp-linux-arm64.tar.gz", assetBytes, "Wrong arch"),
                ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Faster DOM search")
            ]);

        await using (var host1 = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock, currentVersion: "1.0.0"))
        {
            var status = await WaitForAsync(
                async () => await host1.Client.GetFromJsonAsync<JsonElement>("/api/update"),
                json => json.GetProperty("available").GetBoolean(),
                TimeSpan.FromSeconds(5));

            Assert.Equal("1.0.0", status.GetProperty("currentVersion").GetString());
            Assert.Equal("1.1.0", status.GetProperty("version").GetString());
            Assert.True(status.GetProperty("available").GetBoolean());
            Assert.False(status.GetProperty("busy").GetBoolean());
            Assert.False(status.GetProperty("scheduled").GetBoolean());
            Assert.Contains("Faster DOM search", status.GetProperty("notes").GetString());
            Assert.Contains("/releases/tag/v1.1.0", status.GetProperty("url").GetString());
            Assert.True(status.GetProperty("showPopup").GetBoolean());
            Assert.Equal(1, feed.ReleasesRequestCount);
        }

        // Restart within 24h: background check MUST NOT re-query GitHub Releases
        clock.Advance(TimeSpan.FromHours(6));
        await using (var host2 = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock, currentVersion: "1.0.0"))
        {
            await Task.Delay(250);
            Assert.Equal(1, feed.ReleasesRequestCount);

            // Manual check bypasses 24h throttle
            var manualResp = await host2.Client.PostAsync("/api/update/check", null);
            Assert.Equal(HttpStatusCode.OK, manualResp.StatusCode);
            Assert.Equal(2, feed.ReleasesRequestCount);
        }

        // Restart after >24h: background check runs again
        clock.Advance(TimeSpan.FromHours(25));
        await using (var host3 = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock, currentVersion: "1.0.0"))
        {
            await WaitForAsync(
                () => Task.FromResult(feed.ReleasesRequestCount),
                count => count >= 3,
                TimeSpan.FromSeconds(5));
            Assert.Equal(3, feed.ReleasesRequestCount);
        }
    }

    [Fact]
    public async Task SingleTabPopupClaim_And_PersistentCrossTabSnooze24Hours()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("snooze-data");
        var installDir = CreateTempDir("snooze-install");
        var assetBytes = CreateZipPayload("1.1.0");

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Bug fixes")]);

        await using (var host = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock))
        {
            await host.Client.PostAsync("/api/update/check", null);

            // Tab 1 claims popup -> gets showPopup=true
            var claim1 = await host.Client.PostAsJsonAsync("/api/update/claim", new { tabId = "tab-1" });
            Assert.Equal(HttpStatusCode.OK, claim1.StatusCode);
            var json1 = await claim1.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json1.GetProperty("showPopup").GetBoolean());

            // Tab 2 tries to claim popup or polls GET /api/update -> showPopup=false (no duplicate popup)
            var claim2 = await host.Client.PostAsJsonAsync("/api/update/claim", new { tabId = "tab-2" });
            var json2 = await claim2.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(json2.GetProperty("showPopup").GetBoolean());

            var getStatus = await host.Client.GetFromJsonAsync<JsonElement>("/api/update");
            Assert.False(getStatus.GetProperty("showPopup").GetBoolean());
            Assert.True(getStatus.GetProperty("available").GetBoolean());

            // Snooze 24h via POST /api/update/defer
            var deferResp = await host.Client.PostAsJsonAsync("/api/update/defer", new { version = "1.1.0" });
            Assert.Equal(HttpStatusCode.OK, deferResp.StatusCode);
            var deferJson = await deferResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(deferJson.GetProperty("showPopup").GetBoolean());
            Assert.True(deferJson.GetProperty("available").GetBoolean());
        }

        // Restart server within 24h -> snooze persists across sessions and tabs
        clock.Advance(TimeSpan.FromHours(12));
        await using (var hostAfterRestart = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock))
        {
            var status = await hostAfterRestart.Client.GetFromJsonAsync<JsonElement>("/api/update");
            Assert.True(status.GetProperty("available").GetBoolean());
            Assert.False(status.GetProperty("showPopup").GetBoolean());

            var claimDuringSnooze = await hostAfterRestart.Client.PostAsJsonAsync("/api/update/claim", new { tabId = "tab-3" });
            var claimJson = await claimDuringSnooze.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(claimJson.GetProperty("showPopup").GetBoolean());
        }

        // After 24h snooze expires -> popup can show again
        clock.Advance(TimeSpan.FromHours(13));
        await using (var hostAfterExpiry = await StartUpdateHostAsync(dataDir, installDir, feed, rsa.ExportSubjectPublicKeyInfoPem(), clock))
        {
            var status = await hostAfterExpiry.Client.GetFromJsonAsync<JsonElement>("/api/update");
            Assert.True(status.GetProperty("available").GetBoolean());
            Assert.True(status.GetProperty("showPopup").GetBoolean());
        }
    }

    [Fact]
    public async Task NotificationFallback_ShowsPopupOnFirstUiOpen_WhenNotifierUnavailable_AndNeverOpensBrowser()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("notify-data");
        var installDir = CreateTempDir("notify-install");
        var assetBytes = CreateZipPayload("1.1.0");
        var notifier = new RecordingNotifier(succeed: false);

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Notes")]);

        await using var host = await StartUpdateHostAsync(
            dataDir,
            installDir,
            feed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            notifier: notifier);

        await WaitForAsync(
            () => Task.FromResult(notifier.Attempts),
            n => n >= 1,
            TimeSpan.FromSeconds(5));

        Assert.Equal(1, notifier.Attempts);
        Assert.False(notifier.OpenedBrowser);

        // First UI open gets fallback popup once
        var firstGet = await host.Client.GetFromJsonAsync<JsonElement>("/api/update");
        Assert.True(firstGet.GetProperty("showPopup").GetBoolean());

        var claim = await host.Client.PostAsJsonAsync("/api/update/claim", new { tabId = "first-ui-tab" });
        var claimJson = await claim.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(claimJson.GetProperty("showPopup").GetBoolean());

        // Subsequent open does not re-pop
        var secondGet = await host.Client.GetFromJsonAsync<JsonElement>("/api/update");
        Assert.False(secondGet.GetProperty("showPopup").GetBoolean());
    }

    [Fact]
    public async Task ManualCheck_HandlesUpToDateAndOfflineErrors_Gracefully()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("offline-data");
        var installDir = CreateTempDir("offline-install");
        var assetBytes = CreateZipPayload("1.0.0");

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.0.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Current")]);

        await using var host = await StartUpdateHostAsync(
            dataDir,
            installDir,
            feed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            currentVersion: "1.0.0");

        var upToDateResp = await host.Client.PostAsync("/api/update/check", null);
        Assert.Equal(HttpStatusCode.OK, upToDateResp.StatusCode);
        var upToDate = await upToDateResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(upToDate.GetProperty("available").GetBoolean());
        Assert.False(upToDate.GetProperty("showPopup").GetBoolean());
        Assert.Contains("latest", upToDate.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);

        // Simulate offline / network failure
        feed.FailAllRequests = true;
        var offlineResp = await host.Client.PostAsync("/api/update/check", null);
        Assert.Equal(HttpStatusCode.OK, offlineResp.StatusCode);
        var offline = await offlineResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(offline.GetProperty("available").GetBoolean());
        Assert.Contains("retry", offline.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyEndpoint_RequiresAuthenticatedLocalSession_ExplicitConfirmation_AndRejectsCrossOriginOrMcp()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("auth-data");
        var installDir = CreateTempDir("auth-install");
        var assetBytes = CreateZipPayload("1.1.0");
        await File.WriteAllTextAsync(Path.Combine(installDir, "version.txt"), "1.0.0");

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Notes")]);

        await using var host = await StartUpdateHostAsync(
            dataDir,
            installDir,
            feed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            sessionToken: "local-session-secret-123");

        await host.Client.PostAsync("/api/update/check", null);

        // 1. Unauthenticated request rejected with 401
        var unauth = await host.Client.PostAsJsonAsync("/api/update/apply", new { confirm = true });
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 2. Authenticated but missing explicit confirm=true rejected with 400
        using var noConfirmReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = false });
        var noConfirm = await host.Client.SendAsync(noConfirmReq);
        Assert.Equal(HttpStatusCode.BadRequest, noConfirm.StatusCode);

        // 3. Cross-origin request rejected with 403
        using var crossOriginReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
        crossOriginReq.Headers.Add("Origin", "https://attacker.example");
        var crossOrigin = await host.Client.SendAsync(crossOriginReq);
        Assert.Equal(HttpStatusCode.Forbidden, crossOrigin.StatusCode);

        // 4. Embedded MCP App / MCP agent header rejected with 403
        using var embeddedReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
        embeddedReq.Headers.Add("X-CaseSnap-Embedded", "true");
        var embedded = await host.Client.SendAsync(embeddedReq);
        Assert.Equal(HttpStatusCode.Forbidden, embedded.StatusCode);

        using var mcpReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
        mcpReq.Headers.Add("X-CaseSnap-Mcp-Token", "mcp-agent-token");
        var mcpResp = await host.Client.SendAsync(mcpReq);
        Assert.Equal(HttpStatusCode.Forbidden, mcpResp.StatusCode);

        // Install dir still untouched at 1.0.0
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")));
    }

    [Fact]
    public async Task DeferredInstall_WaitsForActiveRunToComplete_AndSupportsCancellation()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("defer-data");
        var installDir = CreateTempDir("defer-install");
        var assetBytes = CreateZipPayload("1.1.0");
        await File.WriteAllTextAsync(Path.Combine(installDir, "version.txt"), "1.0.0");

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Notes")]);

        await using var host = await StartUpdateHostAsync(
            dataDir,
            installDir,
            feed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            sessionToken: "local-session-secret-456");

        // Create an active Running run in JsonDataStore
        await host.Store.WriteAsync(state =>
        {
            state.Runs["R001"] = new TestRun
            {
                RunId = "R001",
                ProjectId = "p1",
                TicketId = "AUTH-123",
                Title = "Active run",
                Environment = "http://localhost:5173",
                Status = RunStatuses.Running
            };
            return true;
        });

        await host.Client.PostAsync("/api/update/check", null);
        var busyStatus = await host.Client.GetFromJsonAsync<JsonElement>("/api/update");
        Assert.True(busyStatus.GetProperty("busy").GetBoolean());

        // Apply while busy -> schedules deferred install instead of applying immediately
        using (var applyReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true }))
        {
            var applyResp = await host.Client.SendAsync(applyReq);
            Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);
            var applyJson = await applyResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(applyJson.GetProperty("scheduled").GetBoolean());
            Assert.True(applyJson.GetProperty("busy").GetBoolean());
        }
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")));

        // Cancel scheduled install
        using (var cancelReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/cancel"))
        {
            var cancelResp = await host.Client.SendAsync(cancelReq);
            Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
            var cancelJson = await cancelResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(cancelJson.GetProperty("scheduled").GetBoolean());
        }

        // Complete run -> cancelled update must NOT run
        await host.Store.WriteAsync(state => { state.Runs["R001"].Status = RunStatuses.Completed; return true; });
        await Task.Delay(300);
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")));

        // Now mark run busy again, schedule deferred install, then complete run -> auto-applies!
        await host.Store.WriteAsync(state => { state.Runs["R001"].Status = RunStatuses.Running; return true; });
        using (var scheduleReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true }))
        {
            var scheduleResp = await host.Client.SendAsync(scheduleReq);
            Assert.Equal(HttpStatusCode.OK, scheduleResp.StatusCode);
            var scheduleJson = await scheduleResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(scheduleJson.GetProperty("scheduled").GetBoolean());
        }

        await host.Store.WriteAsync(state => { state.Runs["R001"].Status = RunStatuses.Completed; return true; });

        var installedVersion = await WaitForAsync(
            async () => await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")),
            v => v.Trim() == "1.1.0",
            TimeSpan.FromSeconds(5));
        Assert.Equal("1.1.0", installedVersion.Trim());
    }

    [Fact]
    public async Task SafeUpgrade_VerifiesSignatureAndSha_BacksUpStore_PassesHealthCheck_AndPreservesEvidence()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("upgrade-data");
        var installDir = CreateTempDir("upgrade-install");
        await File.WriteAllTextAsync(Path.Combine(installDir, "version.txt"), "1.0.0");

        var evidencePath = Path.Combine(dataDir, "projects", "p1", "runs", "R001", "browser", "E01", "1", "shot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
        var evidenceBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        await File.WriteAllBytesAsync(evidencePath, evidenceBytes);

        var assetBytes = CreateZipPayload("1.1.0");
        var healthChecksRun = 0;

        await using var feed = await LocalReleaseFeedServer.StartAsync(
            rsa,
            [ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", assetBytes, "Safe release")]);

        await using var host = await StartUpdateHostAsync(
            dataDir,
            installDir,
            feed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            sessionToken: "local-session-secret-789",
            healthProbe: (_, _) =>
            {
                healthChecksRun++;
                return Task.FromResult(new UpdateHealthCheckResult(true, "Health, SQLite, and MCP OK"));
            });

        await host.Store.WriteAsync(s =>
        {
            s.Runs["R001"] = new TestRun
            {
                RunId = "R001",
                ProjectId = "p1",
                TicketId = "AUTH-123",
                Title = "Preserved run",
                Environment = "http://localhost:5173",
                Status = RunStatuses.Completed
            };
            return true;
        });

        await host.Client.PostAsync("/api/update/check", null);

        using var applyReq = host.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
        var applyResp = await host.Client.SendAsync(applyReq);
        Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);

        var applyJson = await applyResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1.1.0", applyJson.GetProperty("currentVersion").GetString());
        Assert.False(applyJson.GetProperty("available").GetBoolean());
        Assert.Equal(1, healthChecksRun);

        // Installed files updated, DB history preserved, evidence preserved, backup created
        Assert.Equal("1.1.0", (await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt"))).Trim());
        Assert.Equal(evidenceBytes, await File.ReadAllBytesAsync(evidencePath));
        Assert.True(await host.Store.ReadAsync(s => s.Runs.ContainsKey("R001")));
        Assert.True(Directory.Exists(Path.Combine(dataDir, "updates", "backups")));
    }

    [Fact]
    public async Task SafeUpgrade_FailsClosedOnBadAssetSha_AndRollsBackInstallAndDatabaseOnFailedHealthCheck()
    {
        using var rsa = RSA.Create(2048);
        var clock = new TestClock(new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero));
        var dataDir = CreateTempDir("rollback-data");
        var installDir = CreateTempDir("rollback-install");
        await File.WriteAllTextAsync(Path.Combine(installDir, "version.txt"), "1.0.0");

        var evidencePath = Path.Combine(dataDir, "projects", "p1", "runs", "R001", "browser", "E03", "1", "fail.png");
        Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
        await File.WriteAllTextAsync(evidencePath, "keep-my-evidence");

        // Case 1: Tampered asset bytes fail SHA-256 verification before touching installDir
        var goodZip = CreateZipPayload("1.1.0");
        var tamperedRelease = ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", goodZip, "Release");
        tamperedRelease.OverrideDownloadBytes = Encoding.UTF8.GetBytes("corrupted-download-bytes");

        await using (var badShaFeed = await LocalReleaseFeedServer.StartAsync(rsa, [tamperedRelease]))
        await using (var host1 = await StartUpdateHostAsync(
            dataDir,
            installDir,
            badShaFeed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            sessionToken: "sess-1"))
        {
            await host1.Store.WriteAsync(s =>
            {
                s.Runs["R001"] = new TestRun
                {
                    RunId = "R001",
                    ProjectId = "p1",
                    TicketId = "AUTH-123",
                    Title = "Original v1 run",
                    Environment = "http://localhost:5173",
                    Status = RunStatuses.Completed
                };
                return true;
            });

            await host1.Client.PostAsync("/api/update/check", null);
            using var req = host1.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
            var resp = await host1.Client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);

            Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")));
            Assert.Equal("Original v1 run", await host1.Store.ReadAsync(s => s.Runs["R001"].Title));
            Assert.Equal("keep-my-evidence", await File.ReadAllTextAsync(evidencePath));
        }

        // Case 2: Valid signed asset installs and mutates SQLite DB during migration, then health check fails -> full rollback!
        var dbPath = Path.Combine(dataDir, "casesnap-mcp.db");
        var validRelease = ReleaseFixture.CreateStable("1.1.0", "windows", "x64", "casesnap-mcp-setup.exe", goodZip, "Release");
        await using var goodFeed = await LocalReleaseFeedServer.StartAsync(rsa, [validRelease]);
        await using var host2 = await StartUpdateHostAsync(
            dataDir,
            installDir,
            goodFeed,
            rsa.ExportSubjectPublicKeyInfoPem(),
            clock,
            sessionToken: "sess-2",
            healthProbe: async (dir, _) =>
            {
                // Simulate failed migration corrupting DB before health check detects failure
                await File.WriteAllBytesAsync(dbPath, Encoding.UTF8.GetBytes("corrupted-migration-v2"));
                Assert.Equal("1.1.0", (await File.ReadAllTextAsync(Path.Combine(dir, "version.txt"))).Trim());
                return new UpdateHealthCheckResult(false, "Simulated post-upgrade health/migration failure");
            });

        await host2.Client.PostAsync("/api/update/check", null);
        using var req2 = host2.CreateAuthenticatedRequest(HttpMethod.Post, "/api/update/apply", new { confirm = true });
        var resp2 = await host2.Client.SendAsync(req2);
        Assert.Equal(HttpStatusCode.InternalServerError, resp2.StatusCode);
        var errJson = await resp2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("rolled back", errJson.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);

        // Both install dir AND real SQLite database were restored to v1; evidence untouched!
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(installDir, "version.txt")));
        Assert.Equal("Original v1 run", await host2.Store.ReadAsync(s => s.Runs["R001"].Title));
        Assert.Equal("keep-my-evidence", await File.ReadAllTextAsync(evidencePath));
    }

    private string CreateTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"casesnap-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        _tempDirs.Add(path);
        return path;
    }

    private static byte[] CreateZipPayload(string version)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("version.txt");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(version);
        }
        return ms.ToArray();
    }

    private static async Task<T> WaitForAsync<T>(Func<Task<T>> probe, Func<T, bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        T last = default!;
        while (DateTimeOffset.UtcNow < deadline)
        {
            last = await probe();
            if (predicate(last))
            {
                return last;
            }
            await Task.Delay(50);
        }
        return last;
    }

    private async Task<UpdateTestHost> StartUpdateHostAsync(
        string dataDir,
        string installDir,
        LocalReleaseFeedServer feed,
        string publicKeyPem,
        TestClock clock,
        string currentVersion = "1.0.0",
        string? sessionToken = "default-test-session",
        IUpdateNotifier? notifier = null,
        Func<string, CancellationToken, Task<UpdateHealthCheckResult>>? healthProbe = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing",
            ContentRootPath = dataDir
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = dataDir,
            ["CaseSnap:Version"] = currentVersion,
            ["CaseSnap:WebSessionToken"] = sessionToken
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection("CaseSnap"));
        builder.Services.AddSingleton<JsonDataStore>();
        builder.Services.AddSingleton(new UpdateOptions
        {
            Repository = "casesnap-mcp/casesnap-mcp",
            PublicKeyPem = publicKeyPem,
            CurrentVersion = currentVersion,
            Os = "windows",
            Arch = "x64",
            InstallRoot = installDir,
            GitHubApiBaseUrl = feed.BaseUrl,
            AllowInsecureLocalFeedForTesting = true,
            ActivityPollInterval = TimeSpan.FromMilliseconds(50),
            Clock = () => clock.UtcNow,
            SessionToken = sessionToken,
            PostUpgradeHealthCheck = healthProbe ?? ((_, _) => Task.FromResult(new UpdateHealthCheckResult(true, "OK")))
        });
        if (notifier is not null)
        {
            builder.Services.AddSingleton(notifier);
        }

        var app = builder.Build();
        app.MapCaseSnapUpdates();
        await app.StartAsync();

        var address = app.Urls.First();
        var client = new HttpClient { BaseAddress = new Uri(address) };
        var store = app.Services.GetRequiredService<JsonDataStore>();
        var host = new UpdateTestHost(app, client, store, sessionToken);
        _disposables.Add(host);
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var d in _disposables)
        {
            try { await d.DisposeAsync(); } catch { }
        }
        foreach (var dir in _tempDirs)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class TestClock(DateTimeOffset start)
    {
        public DateTimeOffset UtcNow { get; private set; } = start;
        public void Advance(TimeSpan delta) => UtcNow += delta;
    }

    private sealed class RecordingNotifier(bool succeed) : IUpdateNotifier
    {
        public int Attempts { get; private set; }
        public bool OpenedBrowser { get; private set; }

        public Task<bool> NotifyUpdateAvailableAsync(string version, string notes, string localUrl, CancellationToken ct)
        {
            Attempts++;
            return Task.FromResult(succeed);
        }
    }

    private sealed class UpdateTestHost(WebApplication app, HttpClient client, JsonDataStore store, string? sessionToken) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public JsonDataStore Store { get; } = store;

        public HttpRequestMessage CreateAuthenticatedRequest(HttpMethod method, string path, object? body = null)
        {
            var req = new HttpRequestMessage(method, path);
            if (!string.IsNullOrEmpty(sessionToken))
            {
                req.Headers.Add("Cookie", $"casesnap_session={sessionToken}");
            }
            if (body is not null)
            {
                req.Content = JsonContent.Create(body);
            }
            return req;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class ReleaseFixture
    {
        public required string Version { get; init; }
        public bool IsDraft { get; init; }
        public bool IsPrerelease { get; init; }
        public required string Notes { get; init; }
        public required string Os { get; init; }
        public required string Arch { get; init; }
        public required string AssetName { get; init; }
        public required byte[] AssetBytes { get; init; }
        public byte[]? OverrideDownloadBytes { get; set; }

        public static ReleaseFixture CreateStable(string version, string os, string arch, string name, byte[] bytes, string notes) =>
            new() { Version = version, Os = os, Arch = arch, AssetName = name, AssetBytes = bytes, Notes = notes };

        public static ReleaseFixture CreatePrerelease(string version, byte[] bytes) =>
            new() { Version = version, IsPrerelease = true, Os = "windows", Arch = "x64", AssetName = "casesnap-mcp-setup.exe", AssetBytes = bytes, Notes = "Prerelease" };

        public static ReleaseFixture CreateDraft(string version, byte[] bytes) =>
            new() { Version = version, IsDraft = true, Os = "windows", Arch = "x64", AssetName = "casesnap-mcp-setup.exe", AssetBytes = bytes, Notes = "Draft" };
    }

    private sealed class LocalReleaseFeedServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public string BaseUrl { get; }
        public int ReleasesRequestCount { get; private set; }
        public bool FailAllRequests { get; set; }

        private LocalReleaseFeedServer(WebApplication app, string baseUrl)
        {
            _app = app;
            BaseUrl = baseUrl;
        }

        public static async Task<LocalReleaseFeedServer> StartAsync(RSA signingKey, List<ReleaseFixture> releases)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            LocalReleaseFeedServer? server = null;

            var byTag = new Dictionary<string, (byte[] Manifest, string Sig, ReleaseFixture Fixture)>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in releases)
            {
                var sha = PathSafety.ComputeSha256Hex(r.AssetBytes);
                var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    version = r.Version,
                    assets = new[] { new { os = r.Os, arch = r.Arch, name = r.AssetName, sha256 = sha } }
                }));
                var sig = Convert.ToBase64String(
                    signingKey.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                byTag[$"v{r.Version}"] = (manifestBytes, sig, r);
            }

            app.MapGet("/repos/casesnap-mcp/casesnap-mcp/releases", (HttpContext ctx) =>
            {
                server!.ReleasesRequestCount++;
                if (server.FailAllRequests)
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }

                var payload = releases.Select(r => new
                {
                    tag_name = $"v{r.Version}",
                    draft = r.IsDraft,
                    prerelease = r.IsPrerelease,
                    body = r.Notes,
                    html_url = $"{server.BaseUrl}/casesnap-mcp/casesnap-mcp/releases/tag/v{r.Version}",
                    assets = new object[]
                    {
                        new { name = "update-manifest.json", browser_download_url = $"{server.BaseUrl}/download/v{r.Version}/update-manifest.json" },
                        new { name = "update-manifest.sig", browser_download_url = $"{server.BaseUrl}/download/v{r.Version}/update-manifest.sig" },
                        new { name = r.AssetName, browser_download_url = $"{server.BaseUrl}/download/v{r.Version}/{r.AssetName}" }
                    }
                });
                return Results.Ok(payload);
            });

            app.MapGet("/download/{tag}/{file}", (string tag, string file) =>
            {
                if (server!.FailAllRequests)
                {
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
                if (!byTag.TryGetValue(tag, out var item))
                {
                    return Results.NotFound();
                }
                if (file == "update-manifest.json")
                {
                    return Results.Bytes(item.Manifest, "application/json");
                }
                if (file == "update-manifest.sig")
                {
                    return Results.Text(item.Sig, "text/plain");
                }
                if (file == item.Fixture.AssetName)
                {
                    return Results.Bytes(item.Fixture.OverrideDownloadBytes ?? item.Fixture.AssetBytes, "application/octet-stream");
                }
                return Results.NotFound();
            });

            await app.StartAsync();
            server = new LocalReleaseFeedServer(app, app.Urls.First());
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
