using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CaseSnap.Server.Tests;

[CollectionDefinition(nameof(LauncherEnvCollection), DisableParallelization = true)]
public sealed class LauncherEnvCollection;

[Collection(nameof(LauncherEnvCollection))]
public sealed class LauncherTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "casesnap-host-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static async Task<WebApplication> StartRealHostAsync(
        string dataDir,
        int preferredPort = 0,
        Action<WebApplication>? mapExtra = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Production,
            ContentRootPath = dataDir
        });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaseSnap:DataDirectory"] = dataDir,
            ["CaseSnap:Port"] = preferredPort.ToString()
        });
        builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection(CaseSnapOptions.SectionName));
        Launcher.Configure(builder);

        var app = builder.Build();
        app.UseCaseSnapSecurity();

        app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "casesnap-mcp", version = "1.0.0" }));
        app.MapGet("/", () => Results.Content("<html><body>CaseSnap UI</body></html>", "text/html"));
        app.MapGet("/api/runs", () => Results.Ok(new { runs = Array.Empty<object>() }));
        app.MapPost("/api/runs", () => Results.Ok(new { created = true }));
        app.MapDelete("/api/runs/{id}/evidence", (string id) => Results.Ok(new { deleted = true, runId = id }));
        app.MapPost("/mcp", async (HttpContext ctx) =>
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var method = doc.RootElement.TryGetProperty("method", out var m) ? m.GetString() : null;
            if (!doc.RootElement.TryGetProperty("id", out var idProp) || idProp.ValueKind == JsonValueKind.Null)
            {
                return Results.StatusCode(StatusCodes.Status202Accepted);
            }

            if (method == "initialize")
            {
                ctx.Response.Headers["Mcp-Session-Id"] = $"sess-{Guid.NewGuid():N}";
            }

            var incomingSession = ctx.Request.Headers["Mcp-Session-Id"].ToString();
            return Results.Ok(new
            {
                jsonrpc = "2.0",
                id = idProp.Clone(),
                result = new
                {
                    method,
                    sessionId = incomingSession
                }
            });
        });

        mapExtra?.Invoke(app);

        await Launcher.ReadyAsync(app);
        await app.StartAsync();

        // Wait briefly for ApplicationStarted callback to publish host.json
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await Launcher.TryGetVerifiedHostAsync(dataDir) is not null)
            {
                return app;
            }
            await Task.Delay(25);
        }

        throw new TimeoutException("Host did not publish verified host.json in time.");
    }

    private static HttpClient CreateNoRedirectClient(CookieContainer? cookies = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = cookies is not null
        };
        if (cookies is not null)
        {
            handler.CookieContainer = cookies;
        }
        return new HttpClient(handler);
    }

    [Fact]
    public async Task SecurityMiddleware_RejectsBadHostAndInvalidOrigins_AllowsValidLoopbackHealth()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.NotNull(host);

        using var client = CreateNoRedirectClient();

        // Valid loopback /health
        var okHealth = await client.GetAsync($"{host.BaseUrl}/health");
        Assert.Equal(HttpStatusCode.OK, okHealth.StatusCode);

        // DNS rebinding Host header rejected
        using (var badHostReq = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/health"))
        {
            badHostReq.Headers.Host = $"evil.example:{host.Port}";
            var resp = await client.SendAsync(badHostReq);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // Cross-origin Origin header rejected
        using (var badOriginReq = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/health"))
        {
            badOriginReq.Headers.Add("Origin", "https://evil.example");
            var resp = await client.SendAsync(badOriginReq);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // Null Origin rejected
        using (var nullOriginReq = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/health"))
        {
            nullOriginReq.Headers.Add("Origin", "null");
            var resp = await client.SendAsync(nullOriginReq);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // Loopback Origin with wrong port rejected
        using (var wrongPortOrigin = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/health"))
        {
            var otherPort = host.Port == 59999 ? 59998 : 59999;
            wrongPortOrigin.Headers.Add("Origin", $"http://127.0.0.1:{otherPort}");
            var resp = await client.SendAsync(wrongPortOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task SecurityMiddleware_UnauthenticatedUiShowsRepairInstructions_AndRejectsApiAndMcpToken()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.NotNull(host);

        using var client = CreateNoRedirectClient();

        // Unauthenticated UI returns 401 HTML with useful re-pair instructions
        var uiResp = await client.GetAsync($"{host.BaseUrl}/");
        Assert.Equal(HttpStatusCode.Unauthorized, uiResp.StatusCode);
        Assert.Equal("text/html", uiResp.Content.Headers.ContentType?.MediaType);
        var html = await uiResp.Content.ReadAsStringAsync();
        Assert.Contains("pair", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CaseSnap", html, StringComparison.OrdinalIgnoreCase);

        // Unauthenticated /api returns 401 JSON
        var apiResp = await client.GetAsync($"{host.BaseUrl}/api/runs");
        Assert.Equal(HttpStatusCode.Unauthorized, apiResp.StatusCode);

        // MCP bearer token MUST NOT grant access to /api
        using var mcpOnApi = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/api/runs");
        mcpOnApi.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.McpToken);
        var mcpOnApiResp = await client.SendAsync(mcpOnApi);
        Assert.Equal(HttpStatusCode.Unauthorized, mcpOnApiResp.StatusCode);

        await app.StopAsync();
    }

    [Fact]
    public async Task Pairing_OneTimeUrlIssuesPersistentCookie_SurvivesHostRestart_AndCannotBeReused()
    {
        var dataDir = CreateTempDir();
        var cookies = new CookieContainer();
        string pairUrl;

        await using (var app1 = await StartRealHostAsync(dataDir))
        {
            var host1 = await Launcher.TryGetVerifiedHostAsync(dataDir);
            Assert.NotNull(host1);

            using var rawClient = CreateNoRedirectClient();

            // Internal pair endpoint rejects unauthenticated and MCP token
            var unauthPair = await rawClient.PostAsync($"{host1.BaseUrl}/internal/host/pair", null);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthPair.StatusCode);

            using (var mcpPairReq = new HttpRequestMessage(HttpMethod.Post, $"{host1.BaseUrl}/internal/host/pair"))
            {
                mcpPairReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host1.McpToken);
                var mcpPairResp = await rawClient.SendAsync(mcpPairReq);
                Assert.Equal(HttpStatusCode.Unauthorized, mcpPairResp.StatusCode);
            }

            // Generate one-time pairing URL via admin token (same as PairUrlAsync)
            using (var prev = new ScopedEnv(("CaseSnap__DataDirectory", dataDir)))
            {
                pairUrl = await Launcher.PairUrlAsync();
            }
            Assert.StartsWith($"{host1.BaseUrl}/pair?code=", pairUrl, StringComparison.Ordinal);

            // Redeem one-time pairing URL -> sets persistent HttpOnly cookie and redirects
            using var browserClient = CreateNoRedirectClient(cookies);
            var pairResp = await browserClient.GetAsync(pairUrl);
            Assert.True(
                pairResp.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther,
                $"Expected redirect on pairing, got {pairResp.StatusCode}");
            var setCookie = string.Join(";", pairResp.Headers.GetValues("Set-Cookie"));
            Assert.Contains("casesnap_session=", setCookie, StringComparison.Ordinal);
            Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);

            // Second redemption of same one-time URL MUST fail
            var reuseResp = await rawClient.GetAsync(pairUrl);
            Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

            // Paired cookie grants access to UI and API
            var authedUi = await browserClient.GetAsync($"{host1.BaseUrl}/");
            Assert.Equal(HttpStatusCode.OK, authedUi.StatusCode);
            var authedApi = await browserClient.GetAsync($"{host1.BaseUrl}/api/runs");
            Assert.Equal(HttpStatusCode.OK, authedApi.StatusCode);

            await app1.StopAsync();
        }

        // Restart a brand new host against the same DataDirectory -> cookie persists!
        await using (var app2 = await StartRealHostAsync(dataDir))
        {
            var host2 = await Launcher.TryGetVerifiedHostAsync(dataDir);
            Assert.NotNull(host2);

            // Copy session cookie to new host URI (port may differ)
            var existingCookies = cookies.GetAllCookies();
            var sessionCookie = existingCookies.Cast<Cookie>().First(c => c.Name == "casesnap_session");
            var restartedCookies = new CookieContainer();
            restartedCookies.Add(new Uri(host2.BaseUrl), new Cookie(sessionCookie.Name, sessionCookie.Value, "/"));

            using var browserClient2 = CreateNoRedirectClient(restartedCookies);
            var persistedApi = await browserClient2.GetAsync($"{host2.BaseUrl}/api/runs");
            Assert.Equal(HttpStatusCode.OK, persistedApi.StatusCode);

            await app2.StopAsync();
        }
    }

    [Fact]
    public async Task SecurityMiddleware_BrowserApiMutationsRequireJsonOrXCaseSnapHeader()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.NotNull(host);

        var cookies = new CookieContainer();
        using var client = CreateNoRedirectClient(cookies);
        string pairUrl;
        using (new ScopedEnv(("CaseSnap__DataDirectory", dataDir)))
        {
            pairUrl = await Launcher.PairUrlAsync();
        }
        var pairResp = await client.GetAsync(pairUrl);
        Assert.True(pairResp.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.SeeOther);

        // POST with text/plain and no X-CaseSnap -> 403
        using (var badPost = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/api/runs")
        {
            Content = new StringContent("plain", Encoding.UTF8, "text/plain")
        })
        {
            var resp = await client.SendAsync(badPost);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // DELETE with neither application/json nor X-CaseSnap: 1 -> 403
        using (var badDelete = new HttpRequestMessage(HttpMethod.Delete, $"{host.BaseUrl}/api/runs/R001/evidence"))
        {
            var resp = await client.SendAsync(badDelete);
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }

        // DELETE with X-CaseSnap: 1 -> 200
        using (var goodDelete = new HttpRequestMessage(HttpMethod.Delete, $"{host.BaseUrl}/api/runs/R001/evidence"))
        {
            goodDelete.Headers.Add("X-CaseSnap", "1");
            var resp = await client.SendAsync(goodDelete);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // POST with application/json -> 200
        using (var goodPost = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/api/runs")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        })
        {
            var resp = await client.SendAsync(goodPost);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task SecurityMiddleware_McpRequiresSeparateBearerToken_RejectsWebCookieAndAdminToken()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.NotNull(host);

        var cookies = new CookieContainer();
        using var client = CreateNoRedirectClient(cookies);
        string pairUrl;
        using (new ScopedEnv(("CaseSnap__DataDirectory", dataDir)))
        {
            pairUrl = await Launcher.PairUrlAsync();
        }
        await client.GetAsync(pairUrl);

        var payload = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}";

        // Web cookie alone MUST NOT authorize /mcp
        using (var cookieMcp = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/mcp")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        })
        {
            var resp = await client.SendAsync(cookieMcp);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // Admin token MUST NOT authorize /mcp
        using (var adminMcp = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/mcp")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        })
        {
            adminMcp.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.AdminToken);
            var resp = await client.SendAsync(adminMcp);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        // MCP token authorizes /mcp
        using (var okMcp = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/mcp")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        })
        {
            okMcp.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.McpToken);
            var resp = await client.SendAsync(okMcp);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task VerifyHost_DoesNotSendBearerTokensToUnverifiedImposterPort()
    {
        var dataDir = CreateTempDir();
        var runtimeDir = Path.Combine(dataDir, "runtime");
        Directory.CreateDirectory(runtimeDir);

        var capturedRequests = new List<string>();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var fakePort = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var tcp = await listener.AcceptTcpClientAsync(cts.Token);
                    using var stream = tcp.GetStream();
                    var buffer = new byte[4096];
                    var read = await stream.ReadAsync(buffer, cts.Token);
                    var text = Encoding.UTF8.GetString(buffer, 0, read);
                    lock (capturedRequests)
                    {
                        capturedRequests.Add(text);
                    }

                    var body = "{\"service\":\"casesnap-mcp\",\"instanceId\":\"fake\",\"pid\":1,\"port\":" + fakePort + ",\"proof\":\"deadbeef\"}";
                    var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(response), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        });

        const string secretMcpToken = "SUPER_SECRET_MCP_TOKEN_NEVER_LEAK";
        const string secretAdminToken = "SUPER_SECRET_ADMIN_TOKEN_NEVER_LEAK";

        var fakeHostJson = JsonSerializer.Serialize(new
        {
            instanceId = "real-instance-id",
            pid = Environment.ProcessId,
            baseUrl = $"http://127.0.0.1:{fakePort}",
            mcpUrl = $"http://127.0.0.1:{fakePort}/mcp",
            port = fakePort,
            mcpToken = secretMcpToken,
            adminToken = secretAdminToken,
            verifyKey = Convert.ToBase64String(new byte[32]),
            dataDirectory = dataDir,
            startedAt = DateTimeOffset.UtcNow
        });
        await File.WriteAllTextAsync(Path.Combine(runtimeDir, "host.json"), fakeHostJson);

        var verified = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.Null(verified);

        cts.Cancel();
        listener.Stop();
        await Task.WhenAny(serverTask, Task.Delay(1000));

        Assert.NotEmpty(capturedRequests);
        foreach (var req in capturedRequests)
        {
            Assert.DoesNotContain("Authorization", req, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretMcpToken, req, StringComparison.Ordinal);
            Assert.DoesNotContain(secretAdminToken, req, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PortFallback_SelectsFreeLoopbackPortWhenPreferredPortIsBusy()
    {
        var dataDir = CreateTempDir();
        using var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;

        await using var app = await StartRealHostAsync(dataDir, preferredPort: busyPort);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);

        Assert.NotNull(host);
        Assert.NotEqual(busyPort, host.Port);
        Assert.True(host.Port > 0);
        Assert.Equal($"http://127.0.0.1:{host.Port}", host.BaseUrl);

        await app.StopAsync();
        blocker.Stop();
    }

    [Fact]
    public async Task StdioBridge_ForwardsJsonRpc_Suppresses202_AndIsolatesConcurrentClients()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);

        async Task<string[]> RunClientAsync()
        {
            var stdinLines = string.Join("\n",
            [
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}",
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}"
            ]) + "\n";

            using var reader = new StringReader(stdinLines);
            using var stdout = new MemoryStream();
            using var stderr = new StringWriter();

            await Launcher.RunStdioBridgeAsync(reader, stdout, stderr, dataDir);

            var rawBytes = stdout.ToArray();
            // Ensure no UTF-8 BOM
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF);
            var text = Encoding.UTF8.GetString(rawBytes);
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }

        // Run two clients concurrently against the same single host
        var results = await Task.WhenAll(RunClientAsync(), RunClientAsync());

        foreach (var lines in results)
        {
            // Exactly 2 JSON-RPC responses (notification returning 202 produced 0 output lines!)
            Assert.Equal(2, lines.Length);

            using var first = JsonDocument.Parse(lines[0]);
            Assert.Equal(1, first.RootElement.GetProperty("id").GetInt32());

            using var second = JsonDocument.Parse(lines[1]);
            Assert.Equal(2, second.RootElement.GetProperty("id").GetInt32());
            // Session ID from initialize must have been propagated on call #2
            var propagatedSession = second.RootElement.GetProperty("result").GetProperty("sessionId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(propagatedSession));
        }

        // Each concurrent stdio client got its own isolated session ID
        using var c1Second = JsonDocument.Parse(results[0][1]);
        using var c2Second = JsonDocument.Parse(results[1][1]);
        Assert.NotEqual(
            c1Second.RootElement.GetProperty("result").GetProperty("sessionId").GetString(),
            c2Second.RootElement.GetProperty("result").GetProperty("sessionId").GetString());

        await app.StopAsync();
    }

    [Fact]
    public async Task StopAsync_StopsRunningVerifiedHost_AndRemovesEndpointMetadata()
    {
        var dataDir = CreateTempDir();
        await using var app = await StartRealHostAsync(dataDir);
        var host = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.NotNull(host);

        using (new ScopedEnv(("CaseSnap__DataDirectory", dataDir)))
        {
            var ensuredUrl = await Launcher.EnsureHostAsync();
            Assert.Equal(host.BaseUrl, ensuredUrl);

            await Launcher.StopAsync();
              await app.StopAsync();
        }

        var afterStop = await Launcher.TryGetVerifiedHostAsync(dataDir);
        Assert.Null(afterStop);
    }

    [Fact]
    public async Task HandleAsync_ReturnsFalseForEmptyOrWebArgs_AndHandlesStatusWithoutAutoStarting()
    {
        var dataDir = CreateTempDir();
        Assert.False(await Launcher.HandleAsync([]));
        Assert.False(await Launcher.HandleAsync(["--urls", "http://127.0.0.1:0"]));

        using (new ScopedEnv(("CaseSnap__DataDirectory", dataDir)))
        {
            var origOut = Console.Out;
            var origCode = Environment.ExitCode;
            using var captured = new StringWriter();
            try
            {
                Console.SetOut(captured);
                var handled = await Launcher.HandleAsync(["status"]);
                Assert.True(handled);
                Assert.Equal(1, Environment.ExitCode);
                using var doc = JsonDocument.Parse(captured.ToString().Trim());
                Assert.False(doc.RootElement.GetProperty("running").GetBoolean());
            }
            finally
            {
                Console.SetOut(origOut);
                Environment.ExitCode = origCode;
            }
        }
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

    private sealed class ScopedEnv : IDisposable
    {
        private readonly (string Key, string? Previous)[] _saved;

        public ScopedEnv(params (string Key, string? Value)[] vars)
        {
            _saved = vars.Select(v => (v.Key, Environment.GetEnvironmentVariable(v.Key))).ToArray();
            foreach (var (key, value) in vars)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, prev) in _saved)
            {
                Environment.SetEnvironmentVariable(key, prev);
            }
        }
    }
}
