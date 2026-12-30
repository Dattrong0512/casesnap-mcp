using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace CaseSnap.Server.Services;

public static class Launcher
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(120)
    };

    private static volatile bool _detachedMode;

    public static async Task<bool> HandleAsync(string[] args)
    {
        if (args.Length == 0)
        {
            return false;
        }

        var command = args[0].Trim().ToLowerInvariant();
        if (command.StartsWith('-'))
        {
            return false;
        }

        switch (command)
        {
            case "host":
            {
                if (args.Any(a => a.Equals("--detached", StringComparison.OrdinalIgnoreCase)))
                {
                    _detachedMode = true;
                }

                var dataDir = HostRuntimePaths.ResolveDataDirectory();
                if (await TryGetVerifiedHostAsync(dataDir) is not null)
                {
                    if (!_detachedMode)
                    {
                        Console.Error.WriteLine("casesnap-mcp host is already running.");
                    }

                    Environment.ExitCode = 0;
                    return true;
                }

                return false;
            }

            case "stdio":
            {
                var dataDir = HostRuntimePaths.ResolveDataDirectory();
                try
                {
                    using var stdinReader = new StreamReader(Console.OpenStandardInput(), Utf8NoBom, detectEncodingFromByteOrderMarks: false);
                    await using var stdoutStream = Console.OpenStandardOutput();
                    await RunStdioBridgeAsync(stdinReader, stdoutStream, Console.Error, dataDir);
                    Environment.ExitCode = 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"casesnap-mcp stdio failed: {ex.Message}");
                    Environment.ExitCode = 1;
                }

                return true;
            }

            case "pair":
            {
                try
                {
                    var url = await PairUrlAsync();
                    Console.WriteLine(url);
                    Environment.ExitCode = 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"casesnap-mcp pair failed: {ex.Message}");
                    Environment.ExitCode = 1;
                }

                return true;
            }

            case "stop":
            {
                try
                {
                    await StopAsync();
                    Console.WriteLine("{\"stopped\":true}");
                    Environment.ExitCode = 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"casesnap-mcp stop failed: {ex.Message}");
                    Environment.ExitCode = 1;
                }

                return true;
            }

            case "status":
            {
                var dataDir = HostRuntimePaths.ResolveDataDirectory();
                var verified = await TryGetVerifiedHostAsync(dataDir);
                if (verified is not null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        running = true,
                        baseUrl = verified.BaseUrl,
                        mcpUrl = verified.McpUrl,
                        port = verified.Port,
                        pid = verified.Pid,
                        dataDirectory = verified.DataDirectory
                    }, HostRuntimePaths.JsonOptions));
                    Environment.ExitCode = 0;
                }
                else
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        running = false,
                        dataDirectory = dataDir
                    }, HostRuntimePaths.JsonOptions));
                    Environment.ExitCode = 1;
                }

                return true;
            }

            case "setup":
            case "connect":
            case "repair":
            case "uninstall":
            case "doctor":
            {
                Environment.ExitCode = await InvokeSetupAsync(args);
                return true;
            }

            default:
                return false;
        }
    }

    public static void Configure(WebApplicationBuilder builder)
    {
        // Request diagnostics include the one-time pairing code in the query string.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddSingleton<HostRuntimeState>(sp =>
            new HostRuntimeState(sp.GetRequiredService<IConfiguration>()));

        // Never write ASP.NET Core status messages or logs to stdout.
        builder.Services.Configure<ConsoleLifetimeOptions>(options =>
        {
            options.SuppressStatusMessages = true;
        });

        builder.Services.Configure<ConsoleLoggerOptions>(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
        });

        if (_detachedMode)
        {
            var dataDir = HostRuntimePaths.ResolveDataDirectory(builder.Configuration);
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new HostFileLoggerProvider(HostRuntimePaths.HostLogPath(dataDir)));
        }

        // ConfigureKestrel only runs on Kestrel (never on WebApplicationFactory TestServer).
        builder.WebHost.ConfigureKestrel((context, options) =>
        {
            if (context.HostingEnvironment.IsEnvironment("Testing"))
            {
                return;
            }

            var preferredPort = HostRuntimePaths.ResolvePreferredPort(context.Configuration);
            var portToBind = preferredPort > 0 && IsLoopbackPortAvailable(preferredPort)
                ? preferredPort
                : 0;

            options.Listen(IPAddress.Loopback, portToBind);
        });
    }

    public static Task ReadyAsync(WebApplication app)
    {
        var server = app.Services.GetRequiredService<IServer>();
        var addressesFeature = server.Features.Get<IServerAddressesFeature>();
        if (app.Environment.IsEnvironment("Testing") &&
            (addressesFeature is null || server.GetType().Name.Contains("TestServer", StringComparison.OrdinalIgnoreCase)))
        {
            return Task.CompletedTask;
        }

        var state = app.Services.GetRequiredService<HostRuntimeState>();
        if (!state.TryAcquireHostLock())
        {
            app.Lifetime.StopApplication();
            return Task.CompletedTask;
        }

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            try
            {
                var boundPort = ResolveBoundPort(server);
                if (boundPort > 0)
                {
                    state.PublishEndpointAsync(boundPort).GetAwaiter().GetResult();
                }

                if (_detachedMode)
                {
                    // Detach from inherited console streams once ready so closing parent pipes cannot affect host.
                    Console.SetIn(TextReader.Null);
                    Console.SetOut(TextWriter.Null);
                    Console.SetError(TextWriter.Null);
                }
            }
            catch (Exception ex)
            {
                if (!_detachedMode)
                {
                    Console.Error.WriteLine($"Failed to publish CaseSnap host endpoint: {ex}");
                }
            }
        });

        app.Lifetime.ApplicationStopping.Register(() => state.CleanupEndpoint());
        app.Lifetime.ApplicationStopped.Register(() => state.CleanupEndpoint());

        return Task.CompletedTask;
    }

    public static async Task<string> EnsureHostAsync()
    {
        var info = await EnsureHostInfoAsync(HostRuntimePaths.ResolveDataDirectory());
        return info.BaseUrl;
    }

    public static async Task<string> PairUrlAsync()
    {
        var host = await EnsureHostInfoAsync(HostRuntimePaths.ResolveDataDirectory());
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/internal/host/pair");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.AdminToken);

        using var resp = await SharedHttp.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Host pair request failed ({(int)resp.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var pairUrl = doc.RootElement.GetProperty("pairUrl").GetString();
        if (string.IsNullOrWhiteSpace(pairUrl))
        {
            throw new InvalidOperationException("Host returned an empty pairing URL.");
        }

        return pairUrl;
    }

    public static async Task StopAsync()
    {
        var dataDir = HostRuntimePaths.ResolveDataDirectory();
        var host = await TryGetVerifiedHostAsync(dataDir);
        if (host is null)
        {
            return;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{host.BaseUrl}/internal/host/stop");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.AdminToken);
            using var _ = await SharedHttp.SendAsync(req);
        }
        catch
        {
            // Host may close connection quickly while stopping.
        }

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (await TryGetVerifiedHostAsync(dataDir) is null)
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    public static async Task<HostEndpointInfo?> TryGetVerifiedHostAsync(
        string? dataDirectory = null,
        CancellationToken ct = default)
    {
        var dataDir = HostRuntimePaths.ResolveDataDirectory(explicitOverride: dataDirectory);
        var infoPath = HostRuntimePaths.HostInfoPath(dataDir);
        if (!File.Exists(infoPath))
        {
            return null;
        }

        HostEndpointInfo? info;
        try
        {
            await using var stream = new FileStream(
                infoPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var raw = await reader.ReadToEndAsync(ct);
            info = JsonSerializer.Deserialize<HostEndpointInfo>(raw, HostRuntimePaths.JsonOptions);
        }
        catch
        {
            return null;
        }

        if (info is null ||
            string.IsNullOrWhiteSpace(info.InstanceId) ||
            string.IsNullOrWhiteSpace(info.VerifyKey) ||
            string.IsNullOrWhiteSpace(info.BaseUrl) ||
            info.Port is <= 0 or > 65535)
        {
            return null;
        }

        if (!Uri.TryCreate(info.BaseUrl, UriKind.Absolute, out var baseUri) ||
            !baseUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            !(baseUri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
              baseUri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
              baseUri.Host.Equals("::1", StringComparison.OrdinalIgnoreCase)) ||
            baseUri.Port != info.Port)
        {
            return null;
        }

        // Verify host cryptographically with zero secrets or Bearer tokens sent over the wire.
        var nonce = HostCrypto.NewToken(16);
        var identityUrl = $"{baseUri.GetLeftPart(UriPartial.Authority)}/internal/host/identity?nonce={Uri.EscapeDataString(nonce)}";

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            using var req = new HttpRequestMessage(HttpMethod.Get, identityUrl);
            using var resp = await SharedHttp.SendAsync(req, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
            var root = doc.RootElement;
            var service = root.TryGetProperty("service", out var svcProp) ? svcProp.GetString() : null;
            var instanceId = root.TryGetProperty("instanceId", out var idProp) ? idProp.GetString() : null;
            var pid = root.TryGetProperty("pid", out var pidProp) && pidProp.TryGetInt32(out var p) ? p : -1;
            var port = root.TryGetProperty("port", out var portProp) && portProp.TryGetInt32(out var pt) ? pt : -1;
            var proof = root.TryGetProperty("proof", out var proofProp) ? proofProp.GetString() : null;

            if (!string.Equals(service, "casesnap-mcp", StringComparison.Ordinal) ||
                !string.Equals(instanceId, info.InstanceId, StringComparison.Ordinal) ||
                pid != info.Pid ||
                port != info.Port)
            {
                return null;
            }

            var expectedProof = HostCrypto.ComputeHostProof(info.VerifyKey, info.InstanceId, info.Pid, info.Port, nonce);
            return HostCrypto.FixedTimeEquals(proof, expectedProof) ? info : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task RunStdioBridgeAsync(
        TextReader input,
        Stream outputStream,
        TextWriter errorOutput,
        string? dataDirectory = null,
        CancellationToken ct = default)
    {
        var dataDir = HostRuntimePaths.ResolveDataDirectory(explicitOverride: dataDirectory);
        var clientId = Guid.NewGuid().ToString("N");
        string? mcpSessionId = null;
        HostEndpointInfo? cachedHost = null;

        await using var stdoutWriter = new StreamWriter(outputStream, Utf8NoBom, bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = false,
            NewLine = "\n"
        };

        while (!ct.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var (hasId, idRaw) = TryExtractJsonRpcId(trimmed);

            try
            {
                cachedHost ??= await EnsureHostInfoAsync(dataDir, ct);
                var (status, responseBody, nextSessionId) = await ForwardMcpWithRecoveryAsync(
                    dataDir,
                    cachedHost,
                    trimmed,
                    clientId,
                    mcpSessionId,
                    ct);

                cachedHost = status.Host;
                if (!string.IsNullOrWhiteSpace(nextSessionId))
                {
                    mcpSessionId = nextSessionId;
                }

                // HTTP 202 Accepted / 204 No Content (e.g. notifications) produce zero stdout output.
                if (status.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.NoContent ||
                    string.IsNullOrWhiteSpace(responseBody))
                {
                    continue;
                }

                foreach (var jsonLine in ExtractJsonRpcLines(responseBody, status.ContentType))
                {
                    await stdoutWriter.WriteLineAsync(jsonLine);
                }

                await stdoutWriter.FlushAsync(ct);
            }
            catch (Exception ex)
            {
                await errorOutput.WriteLineAsync($"casesnap-mcp stdio forward error: {ex.Message}");
                if (hasId)
                {
                    var errJson = $"{{\"jsonrpc\":\"2.0\",\"id\":{idRaw},\"error\":{{\"code\":-32603,\"message\":{JsonSerializer.Serialize(ex.Message)}}}}}";
                    await stdoutWriter.WriteLineAsync(errJson);
                    await stdoutWriter.FlushAsync(ct);
                }
            }
        }
    }

    private static async Task<((HttpStatusCode StatusCode, string? ContentType, HostEndpointInfo Host) Meta, string Body, string? SessionId)>
        ForwardMcpWithRecoveryAsync(
            string dataDir,
            HostEndpointInfo host,
            string jsonPayload,
            string clientId,
            string? sessionId,
            CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, host.McpUrl)
                {
                    Content = new StringContent(jsonPayload, Utf8NoBom, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.McpToken);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                req.Headers.TryAddWithoutValidation("X-CaseSnap-Client-Id", clientId);
                if (!string.IsNullOrWhiteSpace(sessionId))
                {
                    req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
                }

                using var resp = await SharedHttp.SendAsync(req, ct);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    host = await EnsureHostInfoAsync(dataDir, ct);
                    continue;
                }

                var returnedSessionId = resp.Headers.TryGetValues("Mcp-Session-Id", out var sessVals)
                    ? sessVals.FirstOrDefault()
                    : null;
                var body = await resp.Content.ReadAsStringAsync(ct);
                var contentType = resp.Content.Headers.ContentType?.MediaType;

                if (!resp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"Host /mcp returned HTTP {(int)resp.StatusCode}: {body}");
                }

                return ((resp.StatusCode, contentType, host), body, returnedSessionId);
            }
            catch (HttpRequestException) when (attempt == 0)
            {
                host = await EnsureHostInfoAsync(dataDir, ct);
            }
        }

        throw new InvalidOperationException("Failed to forward MCP message to host.");
    }

    private static IEnumerable<string> ExtractJsonRpcLines(string body, string? contentType)
    {
        if (string.Equals(contentType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StringReader(body);
            var dataBuilder = new StringBuilder();
            while (reader.ReadLine() is { } rawLine)
            {
                if (rawLine.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    if (dataBuilder.Length > 0)
                    {
                        dataBuilder.Append('\n');
                    }

                    dataBuilder.Append(rawLine[5..].TrimStart());
                }
                else if (rawLine.Length == 0 && dataBuilder.Length > 0)
                {
                    var compact = CompactJsonLine(dataBuilder.ToString());
                    dataBuilder.Clear();
                    if (!string.IsNullOrEmpty(compact))
                    {
                        yield return compact;
                    }
                }
            }

            if (dataBuilder.Length > 0)
            {
                var compact = CompactJsonLine(dataBuilder.ToString());
                if (!string.IsNullOrEmpty(compact))
                {
                    yield return compact;
                }
            }

            yield break;
        }

        var single = CompactJsonLine(body);
        if (!string.IsNullOrEmpty(single))
        {
            yield return single;
        }
    }

    private static string CompactJsonLine(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return JsonSerializer.Serialize(doc.RootElement);
        }
        catch
        {
            return trimmed.Replace('\r', ' ').Replace('\n', ' ');
        }
    }

    private static (bool HasId, string IdRaw) TryExtractJsonRpcId(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("id", out var idProp) &&
                idProp.ValueKind != JsonValueKind.Null)
            {
                return (true, idProp.GetRawText());
            }
        }
        catch
        {
            // Let server handle parse error.
        }

        return (false, "null");
    }

    private static async Task<HostEndpointInfo> EnsureHostInfoAsync(string dataDir, CancellationToken ct = default)
    {
        var fast = await TryGetVerifiedHostAsync(dataDir, ct);
        if (fast is not null)
        {
            return fast;
        }

        var runtimeDir = HostRuntimePaths.RuntimeDirectory(dataDir);
        HostRuntimePaths.EnsurePrivateDirectory(runtimeDir);
        var startupLockPath = HostRuntimePaths.StartupLockPath(dataDir);

        await using var startupLock = await AcquireExclusiveLockAsync(startupLockPath, TimeSpan.FromSeconds(25), ct);

        // Double-check after acquiring startup lock to prevent concurrent duplicate launches.
        var existing = await TryGetVerifiedHostAsync(dataDir, ct);
        if (existing is not null)
        {
            return existing;
        }

        // Remove stale unverified host.json before spawning.
        var infoPath = HostRuntimePaths.HostInfoPath(dataDir);
        try
        {
            if (File.Exists(infoPath))
            {
                File.Delete(infoPath);
            }
        }
        catch
        {
            // Ignore transient cleanup error.
        }

        using var child = SpawnDetachedHostProcess(dataDir);
        var stderrBuffer = new StringBuilder();
        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null && stderrBuffer.Length < 4000)
            {
                stderrBuffer.AppendLine(e.Data);
            }
        };
        child.BeginErrorReadLine();
        child.BeginOutputReadLine();

        try
        {
            child.StandardInput.Close();
        }
        catch
        {
            // Ignore if already closed.
        }

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var verified = await TryGetVerifiedHostAsync(dataDir, ct);
            if (verified is not null)
            {
                try
                {
                    child.CancelErrorRead();
                    child.CancelOutputRead();
                }
                catch
                {
                    // Ignore cancellation issues on detached child handles.
                }

                return verified;
            }

            if (child.HasExited)
            {
                // Another race winner might have finished right as this child exited cleanly with 0.
                var winner = await TryGetVerifiedHostAsync(dataDir, ct);
                if (winner is not null)
                {
                    return winner;
                }

                throw new InvalidOperationException(
                    $"CaseSnap host exited prematurely with code {child.ExitCode}. {stderrBuffer}".Trim());
            }

            await Task.Delay(50, ct);
        }

        throw new TimeoutException($"Timed out waiting for CaseSnap host to start. {stderrBuffer}".Trim());
    }

    private static Process SpawnDetachedHostProcess(string dataDir)
    {
        if (OperatingSystem.IsWindows())
        {
            // The detached host must not keep the caller's redirected pipes open.
            foreach (var id in new[] { -10, -11, -12 })
                SetHandleInformation(GetStdHandle(id), 1, 0);
        }
        var (fileName, baseArgs) = ResolveHostExecutable();
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };

        foreach (var arg in baseArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.ArgumentList.Add("host");
        psi.ArgumentList.Add("--detached");

        psi.Environment["CaseSnap__DataDirectory"] = dataDir;
        var portEnv = Environment.GetEnvironmentVariable("CaseSnap__Port");
        if (!string.IsNullOrWhiteSpace(portEnv))
        {
            psi.Environment["CaseSnap__Port"] = portEnv;
        }

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to launch CaseSnap host process '{fileName}'.");
        return process;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int id);

    [DllImport("kernel32.dll")]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    private static (string FileName, string[] PrefixArgs) ResolveHostExecutable()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var exeName = Path.GetFileNameWithoutExtension(processPath);
            if (exeName.Equals("CaseSnap.Server", StringComparison.OrdinalIgnoreCase) ||
                exeName.Equals("casesnap-mcp", StringComparison.OrdinalIgnoreCase))
            {
                return (processPath, []);
            }
        }

        var assemblyPath = typeof(Launcher).Assembly.Location;
        var assemblyDir = Path.GetDirectoryName(assemblyPath);
        if (!string.IsNullOrWhiteSpace(assemblyDir))
        {
            var apphostName = OperatingSystem.IsWindows() ? "CaseSnap.Server.exe" : "CaseSnap.Server";
            var apphostPath = Path.Combine(assemblyDir, apphostName);
            if (File.Exists(apphostPath))
            {
                return (apphostPath, []);
            }
        }

        if (!string.IsNullOrWhiteSpace(assemblyPath) && File.Exists(assemblyPath))
        {
            return ("dotnet", [assemblyPath]);
        }

        throw new InvalidOperationException("Unable to locate CaseSnap.Server executable to launch host.");
    }

    private static async Task<FileStream> AcquireExclusiveLockAsync(
        string lockPath,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.Add(timeout);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }
        }
    }

    private static bool IsLoopbackPortAvailable(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int ResolveBoundPort(IServer server)
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        if (addresses is null)
        {
            return 0;
        }

        foreach (var address in addresses)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Port > 0)
            {
                return uri.Port;
            }
        }

        return 0;
    }

    private static async Task<int> InvokeSetupAsync(string[] args)
    {
        var setupType = typeof(Launcher).Assembly.GetType("CaseSnap.Server.Services.Setup");
        var runMethod = setupType?.GetMethod(
            "RunAsync",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(string[])],
            modifiers: null);

        if (runMethod is null)
        {
            Console.Error.WriteLine("Setup commands are unavailable in this build (Setup.RunAsync not found).");
            return 1;
        }

        var result = runMethod.Invoke(null, [args]);
        if (result is Task<int> task)
        {
            return await task;
        }

        return 0;
    }
}
