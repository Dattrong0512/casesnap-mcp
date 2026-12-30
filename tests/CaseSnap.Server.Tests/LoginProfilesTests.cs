using System.Net;
using System.Net.Http.Headers;

using System.Text;
using System.Text.Json;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CaseSnap.Server.Tests;

[CollectionDefinition(nameof(LoginProfilesCollection), DisableParallelization = true)]
public sealed class LoginProfilesCollection;

[Collection(nameof(LoginProfilesCollection))]
public sealed class LoginProfilesTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "casesnap-login-profiles-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static async Task<(WebApplication App, HostEndpointInfo Host, JsonDataStore Store, HostRuntimeState State)>
        StartHostAsync(string dataDir)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = dataDir
        });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = dataDir,
            ["CaseSnap:Port"] = "0"
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection(CaseSnapOptions.SectionName));
        builder.Services.AddSingleton<JsonDataStore>();
        Launcher.Configure(builder);

        var app = builder.Build();
        app.UseCaseSnapSecurity();
        app.MapLoginProfiles();

        await Launcher.ReadyAsync(app);
        await app.StartAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
            if (host is not null)
            {
                return (
                    app,
                    host,
                    app.Services.GetRequiredService<JsonDataStore>(),
                    app.Services.GetRequiredService<HostRuntimeState>());
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Host did not publish verified host.json in time.");
    }

    private static async Task SeedProjectAsync(JsonDataStore store, string projectId, string environment, params string[] allowedOrigins)
    {
        await store.WriteAsync(state =>
        {
            state.Projects[projectId] = new ProjectProfile
            {
                ProjectId = projectId,
                Environment = environment,
                AllowedOrigins = [.. allowedOrigins]
            };
            return true;
        });
    }

    private static async Task<HttpClient> CreateAuthedUiClientAsync(HostEndpointInfo host, HostRuntimeState state)
    {
        var (token, _) = await state.IssueSessionAsync();
        var cookies = new CookieContainer();
        cookies.Add(new Uri(host.BaseUrl), new Cookie(HostRuntimeState.SessionCookieName, token, "/"));
        return new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = true,
            CookieContainer = cookies
        });
    }

    private static StringContent JsonBody(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Endpoints_RequireUiSessionCookie_RejectUnauthenticatedAndBearerTokens()
    {
        var dataDir = CreateTempDir();
        var (app, host, store, state) = await StartHostAsync(dataDir);
        await using var runningApp = app;

        await SeedProjectAsync(store, "proj-auth", "https://app.example.com", "https://app.example.com");
        var getUrl = $"{host.BaseUrl}/api/profiles?projectId=proj-auth&url={Uri.EscapeDataString("https://app.example.com/login")}";

        using var anonClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        // Unauthenticated GET -> 401
        var unauthGet = await anonClient.GetAsync(getUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthGet.StatusCode);

        // MCP Bearer token without cookie -> 401
        using (var bearerReq = new HttpRequestMessage(HttpMethod.Get, getUrl))
        {
            bearerReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.McpToken);
            var resp = await anonClient.SendAsync(bearerReq);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // Valid UI cookie WITH Authorization header -> still rejected (UI-cookie only)
        using var uiClient = await CreateAuthedUiClientAsync(host, state);
        using (var cookieAndBearer = new HttpRequestMessage(HttpMethod.Get, getUrl))
        {
            cookieAndBearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.McpToken);
            var resp = await uiClient.SendAsync(cookieAndBearer);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // Valid UI cookie only -> 200 with Cache-Control: no-store
        var okResp = await uiClient.GetAsync(getUrl);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Contains("no-store", okResp.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        await app.StopAsync();
    }

    [Fact]
    public async Task ScopeValidation_RejectsUnregisteredProject_DisallowedOrigin_AndInvalidInputs()
    {
        var dataDir = CreateTempDir();
        var (app, host, store, state) = await StartHostAsync(dataDir);
        await using var runningApp = app;

        await SeedProjectAsync(store, "proj-scope", "https://app.example.com", "https://app.example.com");
        using var client = await CreateAuthedUiClientAsync(host, state);

        // Unregistered project -> 404
        var unknownProj = await client.GetAsync(
            $"{host.BaseUrl}/api/profiles?projectId=missing-proj&url={Uri.EscapeDataString("https://app.example.com/login")}");
        Assert.Equal(HttpStatusCode.NotFound, unknownProj.StatusCode);

        // Origin outside allowed origins -> 403
        var badOriginGet = await client.GetAsync(
            $"{host.BaseUrl}/api/profiles?projectId=proj-scope&url={Uri.EscapeDataString("https://evil.example.com/login")}");
        Assert.Equal(HttpStatusCode.Forbidden, badOriginGet.StatusCode);

        var badOriginPost = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId = "proj-scope",
            url = "https://evil.example.com/login",
            name = "Admin",
            username = "admin",
            password = "secret"
        }));
        Assert.Equal(HttpStatusCode.Forbidden, badOriginPost.StatusCode);

        // Path traversal projectId -> 400
        var badId = await client.GetAsync(
            $"{host.BaseUrl}/api/profiles?projectId=../escape&url={Uri.EscapeDataString("https://app.example.com/login")}");
        Assert.Equal(HttpStatusCode.BadRequest, badId.StatusCode);

        // Invalid / credentialed URL -> 400
        var credUrl = await client.GetAsync(
            $"{host.BaseUrl}/api/profiles?projectId=proj-scope&url={Uri.EscapeDataString("https://user:pass@app.example.com/login")}");
        Assert.Equal(HttpStatusCode.BadRequest, credUrl.StatusCode);

        await app.StopAsync();
    }

    [Fact]
    public async Task Crud_SaveSelectEditKeepBlankPasswordDelete_NeverReturnsPassword_EncryptsAtRest()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var dataDir = CreateTempDir();
        var (app, host, store, state) = await StartHostAsync(dataDir);
        await using var runningApp = app;

        const string projectId = "proj-crud";
        const string loginUrl = "https://app.example.com/login";
        const string initialSecret = "S3cr3t!Pass#1";
        const string rotatedSecret = "R0t@ted!Pass#2";

        await SeedProjectAsync(store, projectId, "https://app.example.com", "https://app.example.com");
        using var client = await CreateAuthedUiClientAsync(host, state);

        // Initial GET is empty
        var emptyGet = await client.GetAsync($"{host.BaseUrl}/api/profiles?projectId={projectId}&url={Uri.EscapeDataString(loginUrl)}");
        Assert.Equal(HttpStatusCode.OK, emptyGet.StatusCode);
        using (var doc = JsonDocument.Parse(await emptyGet.Content.ReadAsStringAsync()))
        {
            Assert.Empty(doc.RootElement.GetProperty("profiles").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("activeId").ValueKind);
        }

        // POST /api/profiles saves + auto-selects, never returns password
        var save1Resp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = loginUrl,
            name = "QA Admin",
            role = "admin",
            username = "qa.admin@example.com",
            password = initialSecret,
            note = "Primary admin"
        }));
        Assert.Equal(HttpStatusCode.OK, save1Resp.StatusCode);
        var save1Body = await save1Resp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(initialSecret, save1Body, StringComparison.Ordinal);

        string id1;
        using (var doc = JsonDocument.Parse(save1Body))
        {
            id1 = doc.RootElement.GetProperty("activeId").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(id1));
            var profiles = doc.RootElement.GetProperty("profiles");
            Assert.Equal(1, profiles.GetArrayLength());
            var p = profiles[0];
            Assert.Equal(id1, p.GetProperty("id").GetString());
            Assert.Equal(loginUrl, p.GetProperty("url").GetString());
            Assert.Equal("QA Admin", p.GetProperty("name").GetString());
            Assert.Equal("admin", p.GetProperty("role").GetString());
            Assert.Equal("qa.admin@example.com", p.GetProperty("username").GetString());
            Assert.Equal("Primary admin", p.GetProperty("note").GetString());
            Assert.True(p.GetProperty("hasPassword").GetBoolean());
            Assert.False(p.TryGetProperty("password", out _));
        }

        // Verify encrypted at rest and separate from runs/logs
        var storageDir = Path.Combine(dataDir, "login-profiles");
        Assert.True(Directory.Exists(storageDir));
        var storedFiles = Directory.GetFiles(storageDir);
        Assert.Single(storedFiles);
        var rawOnDisk = await File.ReadAllTextAsync(storedFiles[0]);
        Assert.DoesNotContain(initialSecret, rawOnDisk, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(dataDir, "projects")));

        // Resolve returns decrypted LoginAccount and ToString redacts password
        var resolved1 = LoginProfiles.Resolve(dataDir, projectId, loginUrl);
        Assert.NotNull(resolved1);
        Assert.Equal("QA Admin", resolved1.Name);
        Assert.Equal("admin", resolved1.Role);
        Assert.Equal("qa.admin@example.com", resolved1.Username);
        Assert.Equal(initialSecret, resolved1.Password);
        Assert.Equal("Primary admin", resolved1.Note);
        Assert.DoesNotContain(initialSecret, resolved1.ToString(), StringComparison.Ordinal);

        // Edit with blank password keeps existing encrypted password
        var editKeepResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = loginUrl,
            id = id1,
            name = "QA Admin Updated",
            role = "superadmin",
            username = "qa.admin@example.com",
            password = "",
            note = "Updated note"
        }));
        Assert.Equal(HttpStatusCode.OK, editKeepResp.StatusCode);
        var editKeepBody = await editKeepResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(initialSecret, editKeepBody, StringComparison.Ordinal);

        var resolvedAfterBlankEdit = LoginProfiles.Resolve(dataDir, projectId, loginUrl);
        Assert.NotNull(resolvedAfterBlankEdit);
        Assert.Equal("QA Admin Updated", resolvedAfterBlankEdit.Name);
        Assert.Equal("superadmin", resolvedAfterBlankEdit.Role);
        Assert.Equal("Updated note", resolvedAfterBlankEdit.Note);
        Assert.Equal(initialSecret, resolvedAfterBlankEdit.Password);

        // Edit with new password replaces encrypted password
        var editRotateResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = loginUrl,
            id = id1,
            name = "QA Admin Updated",
            role = "superadmin",
            username = "qa.admin@example.com",
            password = rotatedSecret,
            note = "Rotated"
        }));
        Assert.Equal(HttpStatusCode.OK, editRotateResp.StatusCode);
        Assert.Equal(rotatedSecret, LoginProfiles.Resolve(dataDir, projectId, loginUrl)?.Password);

        // Save second profile -> auto-selects second
        var save2Resp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = loginUrl,
            name = "Viewer",
            role = "viewer",
            username = "viewer@example.com",
            password = "ViewerPass!99",
            note = "Read-only"
        }));
        Assert.Equal(HttpStatusCode.OK, save2Resp.StatusCode);
        string id2;
        using (var doc = JsonDocument.Parse(await save2Resp.Content.ReadAsStringAsync()))
        {
            id2 = doc.RootElement.GetProperty("activeId").GetString()!;
            Assert.NotEqual(id1, id2);
            Assert.Equal(2, doc.RootElement.GetProperty("profiles").GetArrayLength());
        }
        Assert.Equal("viewer@example.com", LoginProfiles.Resolve(dataDir, projectId, loginUrl)?.Username);

        // POST /api/profiles/select switches active back to first
        var selectResp = await client.PostAsync($"{host.BaseUrl}/api/profiles/select", JsonBody(new
        {
            projectId,
            url = loginUrl,
            id = id1
        }));
        Assert.Equal(HttpStatusCode.OK, selectResp.StatusCode);
        var selectBody = await selectResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(rotatedSecret, selectBody, StringComparison.Ordinal);
        using (var doc = JsonDocument.Parse(selectBody))
        {
            Assert.Equal(id1, doc.RootElement.GetProperty("activeId").GetString());
        }
        Assert.Equal("qa.admin@example.com", LoginProfiles.Resolve(dataDir, projectId, loginUrl)?.Username);

        // POST /api/profiles/delete removes active profile and clears activeId
        var deleteResp = await client.PostAsync($"{host.BaseUrl}/api/profiles/delete", JsonBody(new
        {
            projectId,
            url = loginUrl,
            id = id1
        }));
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);
        using (var doc = JsonDocument.Parse(await deleteResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("activeId").ValueKind);
            Assert.Equal(1, doc.RootElement.GetProperty("profiles").GetArrayLength());
            Assert.Equal(id2, doc.RootElement.GetProperty("profiles")[0].GetProperty("id").GetString());
        }
        Assert.Null(LoginProfiles.Resolve(dataDir, projectId, loginUrl));

        await app.StopAsync();
    }

    [Fact]
    public async Task Resolve_EnforcesStrictExactOrigin_AndLongestMatchingPathPrefix()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var dataDir = CreateTempDir();
        var (app, host, store, state) = await StartHostAsync(dataDir);
        await using var runningApp = app;

        const string projectId = "proj-match";
        await SeedProjectAsync(store, projectId, "https://app.example.com", "https://app.example.com");
        using var client = await CreateAuthedUiClientAsync(host, state);

        // Save root profile and /admin profile
        var rootResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = "https://app.example.com/",
            name = "Default User",
            role = "user",
            username = "user@example.com",
            password = "UserPass1!",
            note = "Root"
        }));
        Assert.Equal(HttpStatusCode.OK, rootResp.StatusCode);

        var adminResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
        {
            projectId,
            url = "https://app.example.com/admin",
            name = "Admin User",
            role = "admin",
            username = "admin@example.com",
            password = "AdminPass1!",
            note = "Admin area"
        }));
        Assert.Equal(HttpStatusCode.OK, adminResp.StatusCode);

        // Exact path + query/fragment -> matches /admin
        Assert.Equal("admin@example.com", LoginProfiles.Resolve(dataDir, projectId, "https://app.example.com/admin?tab=1#top")?.Username);

        // Child path -> matches /admin (longest prefix wins over /)
        Assert.Equal("admin@example.com", LoginProfiles.Resolve(dataDir, projectId, "https://app.example.com/admin/users")?.Username);

        // Segment-boundary safety: /administrator MUST NOT match /admin (falls back to /)
        Assert.Equal("user@example.com", LoginProfiles.Resolve(dataDir, projectId, "https://app.example.com/administrator")?.Username);

        // Other path -> matches root /
        Assert.Equal("user@example.com", LoginProfiles.Resolve(dataDir, projectId, "https://app.example.com/billing")?.Username);

        // Strictly exact origin: scheme, port, host mismatches return null
        Assert.Null(LoginProfiles.Resolve(dataDir, projectId, "http://app.example.com/admin"));
        Assert.Null(LoginProfiles.Resolve(dataDir, projectId, "https://app.example.com:8443/admin"));
        Assert.Null(LoginProfiles.Resolve(dataDir, projectId, "https://sub.app.example.com/admin"));
        Assert.Null(LoginProfiles.Resolve(dataDir, "other-project", "https://app.example.com/admin"));
        Assert.Null(LoginProfiles.Resolve(dataDir, projectId, "not-a-url"));

        await app.StopAsync();
    }

    [Fact]
    public async Task UnsupportedOs_DisablesPasswordSaveExplicitly_NoUnencryptedFallback()
    {
        var dataDir = CreateTempDir();
        var (app, host, store, state) = await StartHostAsync(dataDir);
        await using var runningApp = app;

        const string projectId = "proj-no-dpapi";
        const string loginUrl = "https://app.example.com/login";
        await SeedProjectAsync(store, projectId, "https://app.example.com", "https://app.example.com");
        using var client = await CreateAuthedUiClientAsync(host, state);

        if (!OperatingSystem.IsWindows())
        {
            // Saving with a password MUST fail explicitly (501) and never store plaintext
            var failResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
            {
                projectId,
                url = loginUrl,
                name = "Blocked",
                role = "admin",
                username = "admin@example.com",
                password = "MustNotBeStoredPlaintext",
                note = ""
            }));
            Assert.Equal(HttpStatusCode.NotImplemented, failResp.StatusCode);
            var failBody = await failResp.Content.ReadAsStringAsync();
            Assert.Contains("DPAPI", failBody, StringComparison.OrdinalIgnoreCase);

            var storageDir = Path.Combine(dataDir, "login-profiles");
            if (Directory.Exists(storageDir))
            {
                foreach (var file in Directory.GetFiles(storageDir))
                {
                    var text = await File.ReadAllTextAsync(file);
                    Assert.DoesNotContain("MustNotBeStoredPlaintext", text, StringComparison.Ordinal);
                }
            }

        }
        {
            // Saving without a password still works cleanly with hasPassword=false
            var noPwdResp = await client.PostAsync($"{host.BaseUrl}/api/profiles", JsonBody(new
            {
                projectId,
                url = loginUrl,
                name = "NoPwd",
                role = "guest",
                username = "guest@example.com",
                note = "No password"
            }));
            Assert.Equal(HttpStatusCode.OK, noPwdResp.StatusCode);
            using var doc = JsonDocument.Parse(await noPwdResp.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("profiles")[0].GetProperty("hasPassword").GetBoolean());
        }


        await app.StopAsync();
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Ignore transient cleanup locks.
            }
        }
    }
}
