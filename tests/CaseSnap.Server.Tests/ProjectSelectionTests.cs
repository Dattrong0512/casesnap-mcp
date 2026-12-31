using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CaseSnap.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class ProjectSelectionTests : IDisposable
{
    private readonly CaseSnapApiFactory _factory = new();
    private readonly HttpClient _client;
    private const string Portal = "https://localhost:44333";
    private const string Admin = Portal + "/admin";

    public ProjectSelectionTests() => _client = _factory.CreateClient();

    [Fact]
    public async Task SelectProjectWithoutRunAcrossRestartsTest()
    {
        await post("/api/projects", new { projectId = "qa", urls = new[] { Portal + "/", Admin, Portal } });
        await post("/api/projects", new { projectId = "other", urls = Array.Empty<string>() });
        await post("/api/projects/select", new { projectId = "qa", url = Admin });
        using var restart = new CaseSnapApiFactory(_factory.DataDirectory);
        using var second = restart.CreateClient();
        var result = await second.GetFromJsonAsync<JsonElement>("/api/projects");
        Assert.Equal("qa", result.GetProperty("activeProjectId").GetString());
        var projects = result.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal(2, projects.Count);
        var qa = projects.Single(p => p.GetProperty("projectId").GetString() == "qa");
        Assert.Equal(Admin, qa.GetProperty("activeUrl").GetString());
        Assert.Equal(new[] { Portal, Admin }, qa.GetProperty("urls").Deserialize<string[]>());
        await post("/api/projects/select", new { projectId = "qa", url = "https://unregistered.invalid" }, HttpStatusCode.BadRequest);
        await post("/api/projects", new { projectId = "qa", urls = new[] { "https://user:pass@example.org" } }, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AgentUsesSelectedProjectAndWarnsAboutMissingCredentialsTest()
    {
        var empty = await tool("search_context", new { });
        Assert.Contains("Tell the user", empty.GetProperty("message").GetString());
        var project = new { projectId = "qa", urls = new[] { Portal, Admin } };
        await post("/api/projects", project);
        var account = new { projectId = "qa", url = Portal, name = "QA", username = "private@example.org", role = "tester" };
        await post("/api/profiles", account);
        await post("/api/projects", project with { urls = new[] { Admin } }, HttpStatusCode.Conflict);
        await post("/api/projects", project with { projectId = "other" });
        await post("/api/profiles", account with { projectId = "other", name = "Separate" });
        await post("/api/projects/select", new { projectId = "qa" });
        var current = await tool("search_context", new { });
        Assert.Equal("qa", current.GetProperty("projectId").GetString());
        Assert.Equal(Portal, current.GetProperty("activeUrl").GetString());
        Assert.DoesNotContain("Separate", current.ToString());
        Assert.DoesNotContain(account.username, current.ToString());
        var login = current.GetProperty("login");
        Assert.Equal("QA", Assert.Single(login.GetProperty("accounts").EnumerateArray()).GetProperty("name").GetString());
        Assert.True(login.GetProperty("credentialsMissing").GetBoolean());
        Assert.Contains("Tell the user", login.GetProperty("message").GetString());
        var nested = await tool("search_context", new { url = Admin + "/login" });
        Assert.Empty(nested.GetProperty("login").GetProperty("accounts").EnumerateArray());
        var run = await tool("create_run", new
        {
            projectId = "qa", environment = Admin, ticketId = "PROJ-1", title = "Admin check", requestId = "create"
        });
        Assert.True(run.GetProperty("login").GetProperty("credentialsMissing").GetBoolean());
        var read = await tool("get_run", new { runId = run.GetProperty("runId").GetString() });
        Assert.Contains("Tell the user", read.GetProperty("login").GetProperty("message").GetString());
    }

    [Fact]
    public async Task AgentChoosesScopedRoleWithoutExposingPasswordsTest()
    {
        if (!OperatingSystem.IsWindows()) { return; }
        await post("/api/projects", new { projectId = "qa", urls = new[] { Portal, Admin } });
        var account = new { projectId = "qa", url = Portal, name = "QA", username = "private@example.org",
            password = "Private123!", role = "tester", note = "After login only" };
        await post("/api/profiles", account);
        await post("/api/profiles", account with { role = "admin", name = "Admin" });
        var result = await tool("search_context", new { });
        var accounts = result.GetProperty("login").GetProperty("accounts").EnumerateArray().ToList();
        Assert.Equal(2, accounts.Count);
        var chosen = accounts.Single(a => a.GetProperty("selected").GetBoolean());
        Assert.Equal("admin", chosen.GetProperty("role").GetString());
        Assert.Equal(2, accounts.Select(a => a.GetProperty("passwordRef").GetString()).Distinct().Count());
        Assert.DoesNotContain(account.username, result.ToString());
        Assert.DoesNotContain(account.password, result.ToString());
        Assert.DoesNotContain(account.note, result.ToString());
        Assert.False(result.GetProperty("login").GetProperty("credentialsMissing").GetBoolean());
        await post("/api/projects", new { projectId = "other", urls = new[] { Portal } });
        var other = await post("/api/profiles", account with { projectId = "other" });
        var otherId = other.GetProperty("activeId").GetString();
        Assert.Null(LoginProfiles.Resolve(_factory.DataDirectory, "qa", Portal, otherId));
        var explicitProject = await tool("search_context", new { projectId = "qa", role = "tester", url = Portal });
        var tester = Assert.Single(explicitProject.GetProperty("login").GetProperty("accounts").EnumerateArray());
        Assert.Equal("tester", tester.GetProperty("role").GetString());
        Assert.DoesNotContain(otherId!, tester.ToString());
        Assert.Equal("other", (await tool("search_context", new { })).GetProperty("projectId").GetString());
    }

    [Fact]
    public async Task LegacyProjectKeepsExistingEnvironmentsAndProfilesTest()
    {
        const string older = "https://localhost:44334";
        await _factory.Services.GetRequiredService<JsonDataStore>().WriteAsync(s =>
            s.Projects["existing"] = new() { ProjectId = "existing", Environment = Portal, AllowedOrigins = [Portal, older] });
        await post("/api/profiles", new { projectId = "existing", url = Admin, name = "Admin", username = "private" });
        var current = await tool("search_context", new { url = Admin });
        var urls = current.GetProperty("urls").Deserialize<string[]>()!;
        Assert.Equal(new[] { Portal, older, Admin }, urls);
        await post("/api/projects", new { projectId = "existing", urls, activeUrl = Admin });
        var active = await tool("search_context", new { });
        Assert.Equal(Admin, active.GetProperty("activeUrl").GetString());
        var admin = Assert.Single(active.GetProperty("login").GetProperty("accounts").EnumerateArray());
        Assert.Equal("Admin", admin.GetProperty("name").GetString());
    }

    private async Task<JsonElement> tool(string name, object arguments)
    {
        var result = await post("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } });
        var response = result.GetProperty("result");
        var content = response.GetProperty("structuredContent");
        Assert.False(response.TryGetProperty("isError", out var error) && error.GetBoolean(), content.ToString());
        return content;
    }

    private async Task<JsonElement> post(string path, object body, HttpStatusCode status = HttpStatusCode.OK)
    {
        using var result = await _client.PostAsJsonAsync(path, body);
        Assert.Equal(status, result.StatusCode);
        return await result.Content.ReadFromJsonAsync<JsonElement>();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }
}
