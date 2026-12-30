using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class ContextServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly JsonDataStore _store;

    public ContextServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "casesnap-context-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var opts = Microsoft.Extensions.Options.Options.Create(new CaseSnapOptions
        {
            DataDirectory = _tempDir,
            BaseUrl = "http://127.0.0.1:5278"
        });
        _store = new JsonDataStore(opts, new TestHostEnvironment(_tempDir));
    }

    [Fact]
    public async Task RegisterAsync_ValidatesOrigin_Idempotency_AndOnlyBumpsVersionOnChange()
    {
        using var svc = new ContextService(_store);

        var req1 = new RegisterPagesRequest(
            "proj-alpha",
            "http://127.0.0.1:5173",
            [
                new PageInput("login", "http://127.0.0.1:5173/login", "Login screen", "Guest auth", "guest"),
                new PageInput("evil", "http://evil.example.com/steal", "Out of origin", null, "guest")
            ]);

        var res1 = await svc.RegisterAsync(req1);
        Assert.Equal("proj-alpha", res1.ProjectId);
        Assert.Equal(1, res1.SavedCount);
        Assert.Single(res1.Pages);
        Assert.Equal("login", res1.Pages[0].PageId);
        Assert.NotEmpty(res1.Errors);
        var versionAfterFirst = res1.ContextVersion;

        // Re-registering identical valid page does NOT bump context version
        var reqSame = new RegisterPagesRequest(
            "proj-alpha",
            "http://127.0.0.1:5173",
            [
                new PageInput("login", "http://127.0.0.1:5173/login", "Login screen", "Guest auth", "guest")
            ]);
        var resSame = await svc.RegisterAsync(reqSame);
        Assert.Equal(versionAfterFirst, resSame.ContextVersion);

        // Changing description bumps context version
        var reqChanged = new RegisterPagesRequest(
            "proj-alpha",
            "http://127.0.0.1:5173",
            [
                new PageInput("login", "http://127.0.0.1:5173/login", "Login screen with lockout", "Guest auth", "guest")
            ],
            RequestId: "reg-idem-1");
        var resChanged = await svc.RegisterAsync(reqChanged);
        Assert.True(resChanged.ContextVersion > versionAfterFirst);

        // Direct service idempotency: same RequestId + same payload returns cached result; different payload -> 409
        var resReplay = await svc.RegisterAsync(reqChanged);
        Assert.Equal(resChanged.ContextVersion, resReplay.ContextVersion);
        var conflictEx = await Assert.ThrowsAsync<DomainValidationException>(() => svc.RegisterAsync(
            reqChanged with { Pages = [new PageInput("other", "http://127.0.0.1:5173/other", "Other", null, "guest")] }));
        Assert.Equal(409, conflictEx.StatusCode);

        // Path traversal projectId rejected
        await Assert.ThrowsAsync<DomainValidationException>(() => svc.RegisterAsync(
            new RegisterPagesRequest("../escape", "http://127.0.0.1:5173", [])));
    }

    [Fact]
    public async Task SyncAsync_RealPlaywright_DiffsDom_IgnoresTimestamps_UpdatesLocatorWithoutReEmbed()
    {
        var htmlMode = "v1";
        await using var target = await StartLocalHtmlServerAsync(ctx =>
        {
            if (ctx.Request.Path == "/login")
            {
                ctx.Response.ContentType = "text/html; charset=utf-8";
                var ts = htmlMode == "v1" ? "2026-12-30T08:00:01Z" : "2026-12-30T09:59:59Z";
                var submitTestId = htmlMode == "locator-only" ? "btn-login-submit-v2" : "btn-login-submit";
                var userLabel = htmlMode == "label-and-delete" ? "Account Email" : "Username";
                var extraField = htmlMode == "label-and-delete"
                    ? ""
                    : "<label for=\"remember\">Remember Me</label><input id=\"remember\" type=\"checkbox\" data-testid=\"chk-remember\" />";
                return ctx.Response.WriteAsync($"""
                    <!doctype html>
                    <html><body>
                    <main>
                      <form aria-label="Login Form">
                        <span data-testid="clock">Updated at {ts}</span>
                        <label for="u">{userLabel}</label>
                        <input id="u" name="username" type="text" required minlength="3" value="secret-input-val" data-testid="input-user" />
                        <label for="p">Password</label>
                        <input id="p" name="password" type="password" required value="SuperSecretPass123" data-testid="input-pass" />
                        {extraField}
                        <button type="submit" data-testid="{submitTestId}">Sign In</button>
                      </form>
                    </main>
                    </body></html>
                    """);
            }
            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        });

        var embedCalls = 0;
        using var svc = new ContextService(_store, new FakeTestEmbedder("e5-test-v1", () => Interlocked.Increment(ref embedCalls)));

        await svc.RegisterAsync(new RegisterPagesRequest(
            "auth-demo",
            target.BaseUrl,
            [new PageInput("login", $"{target.BaseUrl}/login", "Login page", null, "guest", ReadyCondition: "testid:input-user")]));

        var embedsAfterRegister = Volatile.Read(ref embedCalls);
        Assert.True(embedsAfterRegister >= 1);

        // 1. Initial sync (async job)
        var sync1 = await svc.SyncAsync(new SyncPagesRequest("auth-demo", ["login"]));
        Assert.False(string.IsNullOrWhiteSpace(sync1.JobId));
        var job1 = await WaitForJobAsync(svc, sync1.JobId);
        Assert.Equal("Completed", job1.Status);
        Assert.True(job1.Added >= 3);
        Assert.Equal(0, job1.Updated);
        Assert.Equal(0, job1.Deleted);
        Assert.Empty(job1.Errors);

        var comps1 = await _store.ReadAsync(s => s.Components.Values.Where(c => c.PageId == "login").ToList());
        Assert.Contains(comps1, c => c.Locator == "testid:input-user");
        Assert.Contains(comps1, c => c.Locator == "testid:btn-login-submit");
        Assert.DoesNotContain(comps1, c => c.Name.Contains("SuperSecretPass123", StringComparison.Ordinal));
        Assert.DoesNotContain(comps1, c => c.Name.Contains("secret-input-val", StringComparison.Ordinal));
        var embedsAfterSync1 = Volatile.Read(ref embedCalls);

        // 2. Only timestamp changes -> 0 added/updated/deleted, 0 new embeddings!
        htmlMode = "v2-timestamp";
        var sync2 = await svc.SyncAsync(new SyncPagesRequest("auth-demo", ["login"]));
        var job2 = await WaitForJobAsync(svc, sync2.JobId);
        Assert.Equal("Completed", job2.Status);
        Assert.Equal(0, job2.Added);
        Assert.Equal(0, job2.Updated);
        Assert.Equal(0, job2.Deleted);
        Assert.Equal(comps1.Count, job2.Reused);
        Assert.Equal(embedsAfterSync1, Volatile.Read(ref embedCalls));

        // 3. Only locator changes -> metadata updated, 0 new embeddings!
        htmlMode = "locator-only";
        var sync3 = await svc.SyncAsync(new SyncPagesRequest("auth-demo", ["login"]));
        var job3 = await WaitForJobAsync(svc, sync3.JobId);
        Assert.Equal("Completed", job3.Status);
        Assert.Equal(0, job3.Added);
        Assert.Equal(0, job3.Deleted);
        var comps3 = await _store.ReadAsync(s => s.Components.Values.Where(c => c.PageId == "login").ToList());
        Assert.Contains(comps3, c => c.Locator == "testid:btn-login-submit-v2");
        Assert.Equal(embedsAfterSync1, Volatile.Read(ref embedCalls));

        // 4. Label changes + checkbox removed -> 1 updated, 1 deleted
        htmlMode = "label-and-delete";
        var sync4 = await svc.SyncAsync(new SyncPagesRequest("auth-demo", ["login"]));
        var job4 = await WaitForJobAsync(svc, sync4.JobId);
        Assert.Equal("Completed", job4.Status);
        Assert.Equal(1, job4.Updated);
        Assert.Equal(1, job4.Deleted);
        Assert.True(Volatile.Read(ref embedCalls) > embedsAfterSync1);
    }

    [Fact]
    public async Task SyncAsync_StaleSafety_PreservesSnapshotOnErrorAndOutOfOriginRedirect()
    {
        var mode = "ok";
        await using var target = await StartLocalHtmlServerAsync(ctx =>
        {
            if (ctx.Request.Path == "/dashboard")
            {
                if (mode == "ok")
                {
                    ctx.Response.ContentType = "text/html";
                    return ctx.Response.WriteAsync("<html><body><button data-testid=\"btn-export\">Export</button></body></html>");
                }
                if (mode == "redirect-external")
                {
                    ctx.Response.Redirect("http://example.com/phishing");
                    return Task.CompletedTask;
                }
                if (mode == "server-error")
                {
                    ctx.Response.StatusCode = 500;
                    return ctx.Response.WriteAsync("Internal error");
                }
            }
            ctx.Response.StatusCode = 404;
            return Task.CompletedTask;
        });

        using var svc = new ContextService(_store);
        await svc.RegisterAsync(new RegisterPagesRequest(
            "stale-proj",
            target.BaseUrl,
            [new PageInput("dash", $"{target.BaseUrl}/dashboard", "Dashboard", null, "admin", ReadyCondition: "testid:btn-export")]));

        var j1 = await WaitForJobAsync(svc, (await svc.SyncAsync(new SyncPagesRequest("stale-proj"))).JobId);
        Assert.Equal("Completed", j1.Status);
        Assert.True(j1.Added >= 1);
        var goodSyncTime = await _store.ReadAsync(s => s.Pages.Values.Single().LastSyncedAt);
        Assert.NotNull(goodSyncTime);

        // Out-of-origin redirect MUST be blocked and MUST NOT delete existing components
        mode = "redirect-external";
        var j2 = await WaitForJobAsync(svc, (await svc.SyncAsync(new SyncPagesRequest("stale-proj"))).JobId);
        Assert.Equal(0, j2.Deleted);
        Assert.NotEmpty(j2.Errors);
        var compsAfterRedirect = await _store.ReadAsync(s => s.Components.Values.Where(c => c.PageId == "dash").ToList());
        Assert.NotEmpty(compsAfterRedirect);
        Assert.All(compsAfterRedirect, c => Assert.True(c.IsStale));
        Assert.Equal(goodSyncTime, await _store.ReadAsync(s => s.Pages.Values.Single().LastSyncedAt));

        // HTTP 500 MUST also preserve snapshot and keep stale flag
        mode = "server-error";
        var j3 = await WaitForJobAsync(svc, (await svc.SyncAsync(new SyncPagesRequest("stale-proj"))).JobId);
        Assert.Equal(0, j3.Deleted);
        Assert.NotEmpty(j3.Errors);
        var compsAfter500 = await _store.ReadAsync(s => s.Components.Values.Where(c => c.PageId == "dash").ToList());
        Assert.Equal(compsAfterRedirect.Count, compsAfter500.Count);
        Assert.All(compsAfter500, c => Assert.True(c.IsStale));
    }

    [Fact]
    public async Task SyncAsync_ProtectedRoleProfiles_IsolatesSameUrlByRole()
    {
        await using var target = await StartLocalHtmlServerAsync(ctx =>
        {
            ctx.Response.ContentType = "text/html";
            if (ctx.Request.Cookies.TryGetValue("session", out var cookie) && cookie == "admin-secret-cookie-999")
            {
                return ctx.Response.WriteAsync("<html><body><main><h1>Admin Panel</h1><button data-testid=\"btn-unlock-user\">Unlock Account</button></main></body></html>");
            }
            return ctx.Response.WriteAsync("<html><body><main><h1>Guest Gate</h1><button data-testid=\"btn-guest-login\">Guest Login</button></main></body></html>");
        });

        using var svc = new ContextService(_store);
        var storageStateJson = JsonSerializer.Serialize(new
        {
            cookies = new[]
            {
                new
                {
                    name = "session",
                    value = "admin-secret-cookie-999",
                    domain = "127.0.0.1",
                    path = "/",
                    expires = -1,
                    httpOnly = true,
                    secure = false,
                    sameSite = "Lax"
                }
            },
            origins = Array.Empty<object>()
        });

        var profilePath = await svc.SaveProtectedProfileAsync("role-proj", "admin", "admin-prof", storageStateJson);
        Assert.True(File.Exists(profilePath));
        // On-disk profile must be protected (no raw cookie secret in plaintext)
        var rawDiskText = await File.ReadAllTextAsync(profilePath);
        Assert.DoesNotContain("admin-secret-cookie-999", rawDiskText, StringComparison.Ordinal);

        // Register SAME URL for guest and admin roles
        await svc.RegisterAsync(new RegisterPagesRequest(
            "role-proj",
            target.BaseUrl,
            [
                new PageInput("portal", $"{target.BaseUrl}/portal", "Portal guest view", null, "guest"),
                new PageInput("portal", $"{target.BaseUrl}/portal", "Portal admin view", null, "admin", ProfileName: "admin-prof")
            ]));

        var job = await WaitForJobAsync(svc, (await svc.SyncAsync(new SyncPagesRequest("role-proj"))).JobId);
        Assert.Equal("Completed", job.Status);
        Assert.Empty(job.Errors);

        var guestSearch = await svc.SearchAsync(new SearchContextRequest("role-proj", "Unlock Account", Role: "guest"));
        Assert.DoesNotContain(guestSearch.Components, c => c.Locator == "testid:btn-unlock-user");

        var adminSearch = await svc.SearchAsync(new SearchContextRequest("role-proj", "Unlock Account", Role: "admin"));
        Assert.Contains(adminSearch.Components, c => c.Locator == "testid:btn-unlock-user" && c.Role == "admin");
        Assert.DoesNotContain(adminSearch.Components, c => c.Role == "guest");

        // Secret cookie must never leak into SQLite database
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_store.DatabasePath};Mode=ReadOnly;Pooling=false");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM context_items WHERE text_content LIKE '%admin-secret-cookie-999%' OR metadata_json LIKE '%admin-secret-cookie-999%';";
        Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public async Task SearchAsync_KeywordFallback_HybridCosine_VersionInvalidation_AndHistoricalCases()
    {
        // Seed a historical run with a past test case
        await _store.WriteAsync(s =>
        {
            s.Runs["R001"] = new TestRun
            {
                RunId = "R001",
                ProjectId = "search-proj",
                TicketId = "AUTH-100",
                Title = "Account lockout",
                Environment = "http://127.0.0.1:5173",
                Status = RunStatuses.Completed,
                Verdict = RunVerdicts.Passed,
                Cases =
                [
                    new RunCase
                    {
                        CaseId = "E01",
                        Type = "browser",
                        Title = "Lock account after 5 invalid logins",
                        Expected = "Lockout alert appears on login page",
                        PageId = "login",
                        Role = "guest",
                        Status = AttemptStatuses.Passed
                    },
                    new RunCase
                    {
                        CaseId = "E99",
                        Type = "browser",
                        Title = "Admin unlock user account",
                        Expected = "User unlocked",
                        PageId = "users",
                        Role = "admin",
                        Status = AttemptStatuses.Passed
                    }
                ]
            };
            return true;
        });

        // 1. Keyword-only fallback when no ONNX model exists in temp dataRoot
        using (var keywordSvc = new ContextService(_store))
        {
            await keywordSvc.RegisterAsync(new RegisterPagesRequest(
                "search-proj",
                "http://127.0.0.1:5173",
                [
                    new PageInput("login", "http://127.0.0.1:5173/login", "User authentication login page", "Lockout banner", "guest"),
                    new PageInput("users", "http://127.0.0.1:5173/users", "Admin user management unlock page", null, "admin")
                ]));

            await keywordSvc.RegisterAsync(new RegisterPagesRequest(
                "other-proj",
                "http://127.0.0.1:5173",
                [new PageInput("login", "http://127.0.0.1:5173/login", "Other project login", null, "guest")]));

            var kwRes = await keywordSvc.SearchAsync(new SearchContextRequest("search-proj", "login lockout", Role: "guest", TopK: 5));
            Assert.Equal("keyword", kwRes.SearchMode);
            Assert.Single(kwRes.Pages);
            Assert.Equal("login", kwRes.Pages[0].PageId);
            Assert.Equal("guest", kwRes.Pages[0].Role);
            Assert.Contains("keyword", kwRes.Pages[0].Reason, StringComparison.OrdinalIgnoreCase);
            Assert.Single(kwRes.HistoricalCases);
            Assert.Equal("E01", kwRes.HistoricalCases[0].CaseId);
        }

        // 2. Hybrid cosine search finds cross-lingual query (Vietnamese query -> English page/test)
        var v1Embeds = 0;
        using (var hybridV1 = new ContextService(_store, new FakeTestEmbedder("e5-v1", () => Interlocked.Increment(ref v1Embeds))))
        {
            var crossLingual = await hybridV1.SearchAsync(new SearchContextRequest("search-proj", "khoa tai khoan dang nhap", Role: "guest", TopK: 5));
            Assert.Equal("hybrid", crossLingual.SearchMode);
            Assert.NotEmpty(crossLingual.Pages);
            Assert.Equal("login", crossLingual.Pages[0].PageId);
            Assert.NotEmpty(crossLingual.HistoricalCases);
            Assert.Equal("E01", crossLingual.HistoricalCases[0].CaseId);
        }

        // 3. Changing model version invalidates cached vectors and re-embeds affected rows
        var v2Embeds = 0;
        using (var hybridV2 = new ContextService(_store, new FakeTestEmbedder("e5-v2", () => Interlocked.Increment(ref v2Embeds))))
        {
            var res = await hybridV2.SearchAsync(new SearchContextRequest("search-proj", "khoa tai khoan dang nhap", Role: "guest", TopK: 5));
            Assert.Equal("hybrid", res.SearchMode);
            Assert.True(v2Embeds >= 3); // re-embedded url + test_case + query

            // Repeat search with same model version only embeds the query (0 cached item re-embeds)
            var beforeRepeat = Volatile.Read(ref v2Embeds);
            var res2 = await hybridV2.SearchAsync(new SearchContextRequest("search-proj", "khoa tai khoan dang nhap", Role: "guest", TopK: 5));
            Assert.Equal(beforeRepeat + 1, Volatile.Read(ref v2Embeds));
            Assert.Equal("login", res2.Pages[0].PageId);

            // Verify only url, component, test_case durable kinds exist in SQLite (no persisted query/AC vectors)
            using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_store.DatabasePath};Mode=ReadOnly;Pooling=false");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT kind FROM context_items;";
            var kinds = new List<string>();
            using var rdr = cmd.ExecuteReader();
            while (rdr.Read()) kinds.Add(rdr.GetString(0));
            Assert.All(kinds, k => Assert.Contains(k, new[] { "url", "component", "test_case" }));
        }

        // 4. Environment filter isolates same project across environments
        using (var envSvc = new ContextService(_store))
        {
            await envSvc.RegisterAsync(new RegisterPagesRequest(
                "search-proj",
                "http://127.0.0.1:9999",
                [new PageInput("staging-login", "http://127.0.0.1:9999/login", "Staging login page", null, "guest")]));

            var envFiltered = await envSvc.SearchAsync(new SearchContextRequest("search-proj", "login", Role: "guest", TopK: 5), "http://127.0.0.1:5173");
            Assert.All(envFiltered.Pages, p => Assert.StartsWith("http://127.0.0.1:5173", p.Url, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(envFiltered.Pages, p => p.PageId == "staging-login");
        }
    }

    [Fact]
    public async Task MapCaseSnapContext_MapsPagesSyncSearchAndJobEndpointsWithIdempotency()
    {
        await using var target = await StartLocalHtmlServerAsync(ctx =>
        {
            ctx.Response.ContentType = "text/html";
            return ctx.Response.WriteAsync("<html><body><button data-testid=\"btn-go\">Go</button></body></html>");
        });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.Configure<CaseSnapOptions>(o => o.DataDirectory = _tempDir);
        builder.Services.AddSingleton<JsonDataStore>();
        builder.Services.AddSingleton<ContextService>();
        await using var app = builder.Build();
        app.MapCaseSnapContext();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var client = new HttpClient { BaseAddress = new Uri(address) };

        var regPayload = new
        {
            requestId = "req-pages-1",
            projectId = "http-proj",
            environment = target.BaseUrl,
            pages = new[]
            {
                new { pageId = "home", url = $"{target.BaseUrl}/", description = "Home page", role = "guest" }
            }
        };

        var r1 = await client.PostAsJsonAsync("/api/pages", regPayload);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);

        // Idempotent replay succeeds
        var r2 = await client.PostAsJsonAsync("/api/pages", regPayload);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);

        // Same requestId with different payload -> 409 Conflict
        var rConflict = await client.PostAsJsonAsync("/api/pages", new
        {
            requestId = "req-pages-1",
            projectId = "http-proj",
            environment = target.BaseUrl,
            pages = new[]
            {
                new { pageId = "other", url = $"{target.BaseUrl}/other", description = "Different", role = "guest" }
            }
        });
        Assert.Equal(HttpStatusCode.Conflict, rConflict.StatusCode);

        // Trigger sync
        var syncResp = await client.PostAsJsonAsync("/api/pages/sync", new { projectId = "http-proj" });
        Assert.Equal(HttpStatusCode.OK, syncResp.StatusCode);
        using var syncDoc = JsonDocument.Parse(await syncResp.Content.ReadAsStringAsync());
        var jobId = syncDoc.RootElement.GetProperty("jobId").GetString()!;

        // Poll job endpoint
        string status = "Queued";
        for (var i = 0; i < 60 && status is "Queued" or "Running"; i++)
        {
            await Task.Delay(100);
            var jobResp = await client.GetAsync($"/api/pages/jobs/{jobId}");
            Assert.Equal(HttpStatusCode.OK, jobResp.StatusCode);
            using var jDoc = JsonDocument.Parse(await jobResp.Content.ReadAsStringAsync());
            status = jDoc.RootElement.GetProperty("status").GetString()!;
        }
        Assert.Equal("Completed", status);

        // Search endpoint
        var searchResp = await client.PostAsJsonAsync("/api/pages/search", new
        {
            projectId = "http-proj",
            query = "Go",
            role = "guest",
            topK = 5
        });
        Assert.Equal(HttpStatusCode.OK, searchResp.StatusCode);
        using var sDoc = JsonDocument.Parse(await searchResp.Content.ReadAsStringAsync());
        Assert.True(sDoc.RootElement.GetProperty("components").GetArrayLength() >= 1);
    }

    private static async Task<SyncJob> WaitForJobAsync(ContextService svc, string jobId)
    {
        for (var i = 0; i < 100; i++)
        {
            var job = await svc.GetJobAsync(jobId);
            if (job.Status is not ("Queued" or "Running"))
            {
                return job;
            }
            await Task.Delay(100);
        }
        return await svc.GetJobAsync(jobId);
    }

    private static async Task<LocalHtmlServer> StartLocalHtmlServerAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new LocalHtmlServer(app, address.TrimEnd('/'));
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
        catch { }
    }

    private sealed class LocalHtmlServer(WebApplication app, string baseUrl) : IAsyncDisposable
    {
        public string BaseUrl { get; } = baseUrl;
        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private sealed class TestHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "CaseSnap.Server.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeTestEmbedder(string version, Action onEmbed) : IContextEmbedder
    {
        public bool Available => true;
        public string Version => version;

        public float[] Embed(string text, bool query)
        {
            onEmbed();
            var v = new float[384];
            var lower = text.ToLowerInvariant();
            // Map Vietnamese + English auth/login/lockout semantics to shared dimensions
            if (lower.Contains("login") || lower.Contains("dang nhap") || lower.Contains("sign in") || lower.Contains("username") || lower.Contains("password"))
                v[0] += 1.0f;
            if (lower.Contains("lock") || lower.Contains("khoa") || lower.Contains("tai khoan") || lower.Contains("account"))
                v[1] += 1.0f;
            if (lower.Contains("admin") || lower.Contains("unlock") || lower.Contains("mo khoa"))
                v[2] += 1.0f;
            if (lower.Contains("export") || lower.Contains("dashboard"))
                v[3] += 1.0f;
            v[4] = 0.05f;
            var norm = MathF.Sqrt(v.Sum(x => x * x));
            if (norm > 0)
            {
                for (var i = 0; i < v.Length; i++) v[i] /= norm;
            }
            return v;
        }

        public void Dispose() { }
    }
}
