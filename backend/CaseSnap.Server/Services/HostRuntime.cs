using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaseSnap.Server.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CaseSnap.Server.Services;

public sealed record HostEndpointInfo(
    string InstanceId,
    int Pid,
    string BaseUrl,
    string McpUrl,
    int Port,
    string McpToken,
    string AdminToken,
    string VerifyKey,
    string DataDirectory,
    DateTimeOffset StartedAt);

internal sealed record PersistedWebSession(
    string SessionId,
    string TokenHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

internal static class HostRuntimePaths
{
    public const int DefaultPort = 5278;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string ResolveDefaultDataDirectory() =>
        Path.GetFullPath(CaseSnapOptions.DefaultDataDirectory);

    public static string ResolveDataDirectory(IConfiguration? configuration = null, string? explicitOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
        {
            return Path.GetFullPath(explicitOverride.Trim());
        }

        var configured = configuration?["CaseSnap:DataDirectory"];
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured.Trim()))
        {
            return Path.GetFullPath(configured.Trim());
        }

        var envDir = Environment.GetEnvironmentVariable("CaseSnap__DataDirectory");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return Path.GetFullPath(envDir.Trim());
        }

        return ResolveDefaultDataDirectory();
    }

    public static int ResolvePreferredPort(IConfiguration? configuration = null)
    {
        var raw = configuration?["CaseSnap:Port"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Environment.GetEnvironmentVariable("CaseSnap__Port");
        }

        if (int.TryParse(raw?.Trim(), out var port) && port is >= 0 and <= 65535)
        {
            return port;
        }

        return DefaultPort;
    }

    public static string RuntimeDirectory(string dataRoot) => Path.Combine(dataRoot, "runtime");
    public static string HostInfoPath(string dataRoot) => Path.Combine(RuntimeDirectory(dataRoot), "host.json");
    public static string HostLockPath(string dataRoot) => Path.Combine(RuntimeDirectory(dataRoot), "host.lock");
    public static string StartupLockPath(string dataRoot) => Path.Combine(RuntimeDirectory(dataRoot), "startup.lock");
    public static string SessionsPath(string dataRoot) => Path.Combine(RuntimeDirectory(dataRoot), "sessions.json");
    public static string HostLogPath(string dataRoot) => Path.Combine(RuntimeDirectory(dataRoot), "host.log");

    public static void EnsurePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(
                    path,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch
            {
                // Ignore filesystems that do not support chmod.
            }
        }
    }

    public static async Task WritePrivateFileAtomicAsync(string path, byte[] content, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(path)!;
        EnsurePrivateDirectory(dir);
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, content, ct);
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch
                {
                    // Ignore filesystems that do not support chmod.
                }
            }

            try
            {
                File.Move(tempPath, path, overwrite: true);
                tempPath = string.Empty;
                return;
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                // Fallback when Windows ACL/AV or sandbox blocks MoveFileEx replace on the target directory.
                await File.WriteAllBytesAsync(path, content, ct);
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath))
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore temp file cleanup failure.
                }
            }
        }
    }
}

internal static class HostCrypto
{
    public static string NewToken(int byteCount = 32)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string ComputeHostProof(string verifyKey, string instanceId, int pid, int port, string nonce)
    {
        var key = Encoding.UTF8.GetBytes(verifyKey);
        var message = Encoding.UTF8.GetBytes($"{instanceId}:{pid}:{port}:{nonce}");
        var mac = HMACSHA256.HashData(key, message);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool FixedTimeEquals(string? left, string? right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return false;
        }

        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length &&
               CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    public static string Sha256Hex(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

public sealed class HostRuntimeState : IDisposable
{
    public const string SessionCookieName = "casesnap_session";
    private static readonly TimeSpan DefaultPairingTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DefaultSessionTtl = TimeSpan.FromDays(90);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _pairingCodes = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sessionMutex = new(1, 1);
    private readonly object _lifecycleGate = new();
    private List<PersistedWebSession>? _cachedSessions;
    private DateTime _cachedSessionsWriteUtc;
    private FileStream? _hostLockStream;
    private bool _cleanedUp;

    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public int Pid { get; } = Environment.ProcessId;
    public string McpToken { get; } = HostCrypto.NewToken();
    public string AdminToken { get; } = HostCrypto.NewToken();
    public string VerifyKey { get; } = HostCrypto.NewToken();
    public string DataRoot { get; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public int BoundPort { get; private set; }
    public string BaseUrl => BoundPort > 0 ? $"http://127.0.0.1:{BoundPort}" : $"http://127.0.0.1:{HostRuntimePaths.DefaultPort}";

    public HostRuntimeState(IConfiguration configuration)
        : this(HostRuntimePaths.ResolveDataDirectory(configuration))
    {
    }

    public HostRuntimeState(string dataRoot)
    {
        DataRoot = Path.GetFullPath(dataRoot);
    }

    public string ComputeIdentityProof(string nonce) =>
        HostCrypto.ComputeHostProof(VerifyKey, InstanceId, Pid, BoundPort, nonce);

    public (string Code, DateTimeOffset ExpiresAt) CreatePairingCode(TimeSpan? ttl = null)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _pairingCodes)
        {
            if (kv.Value <= now)
            {
                _pairingCodes.TryRemove(kv.Key, out _);
            }
        }

        var code = HostCrypto.NewToken(32);
        var expiresAt = now.Add(ttl ?? DefaultPairingTtl);
        _pairingCodes[HostCrypto.Sha256Hex(code)] = expiresAt;
        return (code, expiresAt);
    }

    public bool TryConsumePairingCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var hash = HostCrypto.Sha256Hex(code.Trim());
        return _pairingCodes.TryRemove(hash, out var expiresAt) && expiresAt > DateTimeOffset.UtcNow;
    }

    public async Task<(string Token, DateTimeOffset ExpiresAt)> IssueSessionAsync(CancellationToken ct = default)
    {
        await _sessionMutex.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var sessions = await LoadSessionsLockedAsync(ct);
            sessions.RemoveAll(s => s.ExpiresAt <= now);

            var token = HostCrypto.NewToken(32);
            var expiresAt = now.Add(DefaultSessionTtl);
            sessions.Add(new PersistedWebSession(
                Guid.NewGuid().ToString("N"),
                HostCrypto.Sha256Hex(token),
                now,
                expiresAt));

            // Cap stored sessions to prevent unbounded growth.
            if (sessions.Count > 64)
            {
                sessions.RemoveRange(0, sessions.Count - 64);
            }

            var path = HostRuntimePaths.SessionsPath(DataRoot);
            var json = JsonSerializer.SerializeToUtf8Bytes(sessions, HostRuntimePaths.JsonOptions);
            await HostRuntimePaths.WritePrivateFileAtomicAsync(path, json, ct);
            _cachedSessions = sessions;
            _cachedSessionsWriteUtc = File.GetLastWriteTimeUtc(path);
            return (token, expiresAt);
        }
        finally
        {
            _sessionMutex.Release();
        }
    }

    public async Task<bool> ValidateSessionAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var tokenHash = HostCrypto.Sha256Hex(token.Trim());
        var now = DateTimeOffset.UtcNow;

        await _sessionMutex.WaitAsync(ct);
        try
        {
            var sessions = await LoadSessionsLockedAsync(ct);
            foreach (var session in sessions)
            {
                if (session.ExpiresAt > now && HostCrypto.FixedTimeEquals(session.TokenHash, tokenHash))
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            _sessionMutex.Release();
        }
    }

    public bool TryAcquireHostLock()
    {
        lock (_lifecycleGate)
        {
            if (_hostLockStream is not null)
            {
                return true;
            }

            var runtimeDir = HostRuntimePaths.RuntimeDirectory(DataRoot);
            HostRuntimePaths.EnsurePrivateDirectory(runtimeDir);
            var lockPath = HostRuntimePaths.HostLockPath(DataRoot);

            try
            {
                _hostLockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                _cleanedUp = false;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    public async Task PublishEndpointAsync(int port, CancellationToken ct = default)
    {
        BoundPort = port;
        var baseUrl = $"http://127.0.0.1:{port}";
        var info = new HostEndpointInfo(
            InstanceId,
            Pid,
            baseUrl,
            $"{baseUrl}/mcp",
            port,
            McpToken,
            AdminToken,
            VerifyKey,
            DataRoot,
            StartedAt);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(info, HostRuntimePaths.JsonOptions);
        await HostRuntimePaths.WritePrivateFileAtomicAsync(HostRuntimePaths.HostInfoPath(DataRoot), bytes, ct);
    }

    public void CleanupEndpoint()
    {
        lock (_lifecycleGate)
        {
            if (_cleanedUp)
            {
                return;
            }

            _cleanedUp = true;

            try
            {
                var infoPath = HostRuntimePaths.HostInfoPath(DataRoot);
                if (File.Exists(infoPath))
                {
                    var existing = JsonSerializer.Deserialize<HostEndpointInfo>(
                        File.ReadAllText(infoPath),
                        HostRuntimePaths.JsonOptions);
                    if (existing is not null && string.Equals(existing.InstanceId, InstanceId, StringComparison.Ordinal))
                    {
                        File.Delete(infoPath);
                    }
                }
            }
            catch
            {
                // Best-effort cleanup on shutdown.
            }

            try
            {
                _hostLockStream?.Dispose();
                _hostLockStream = null;
            }
            catch
            {
                // Ignore lock disposal issues on shutdown.
            }
        }
    }

    private async Task<List<PersistedWebSession>> LoadSessionsLockedAsync(CancellationToken ct)
    {
        var path = HostRuntimePaths.SessionsPath(DataRoot);
        if (!File.Exists(path))
        {
            _cachedSessions = [];
            _cachedSessionsWriteUtc = DateTime.MinValue;
            return _cachedSessions;
        }

        var lastWrite = File.GetLastWriteTimeUtc(path);
        if (_cachedSessions is not null && lastWrite == _cachedSessionsWriteUtc)
        {
            return _cachedSessions;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var loaded = await JsonSerializer.DeserializeAsync<List<PersistedWebSession>>(
                stream,
                HostRuntimePaths.JsonOptions,
                ct);
            _cachedSessions = loaded ?? [];
            _cachedSessionsWriteUtc = lastWrite;
        }
        catch
        {
            _cachedSessions = [];
        }

        return _cachedSessions;
    }

    public void Dispose()
    {
        CleanupEndpoint();
        _sessionMutex.Dispose();
    }
}

internal sealed class HostFileLoggerProvider : ILoggerProvider
{
    private readonly string _logPath;
    private readonly object _writeLock = new();

    public HostFileLoggerProvider(string logPath)
    {
        _logPath = logPath;
        var dir = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            HostRuntimePaths.EnsurePrivateDirectory(dir);
        }
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(_logPath, categoryName, _writeLock);

    public void Dispose()
    {
    }

    private sealed class FileLogger(string logPath, string categoryName, object writeLock) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = $"{DateTimeOffset.UtcNow:O} [{logLevel}] {categoryName}: {formatter(state, exception)}";
            if (exception is not null)
            {
                message += $"{Environment.NewLine}{exception}";
            }

            lock (writeLock)
            {
                try
                {
                    File.AppendAllText(logPath, message + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Never crash background host on log write failure.
                }
            }
        }
    }
}
