using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CaseSnap.Server.Services;
using Xunit;
using Xunit.Abstractions;

namespace CaseSnap.Server.Tests;

public sealed class E5ModelTests(ITestOutputHelper output)
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "casesnap-e5-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string FindSmokeDataRoot()
    {
        var env = Environment.GetEnvironmentVariable("CASESNAP_MODEL_SMOKE_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
            return env;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "artifacts", "model-smoke");
            if (Directory.Exists(Path.Combine(candidate, "models")))
                return candidate;
            if (File.Exists(Path.Combine(dir.FullName, "CaseSnap.sln")))
                return candidate;
            dir = dir.Parent;
        }

        return Path.Combine(Path.GetTempPath(), "casesnap-model-smoke");
    }

    [Fact]
    public void MissingModel_ReportsUnavailable_AndEmbedThrows()
    {
        var root = CreateTempDir();
        try
        {
            using var model = new E5Model(root);
            Assert.False(model.Available);
            Assert.False(model.IsLoaded);
            Assert.False(string.IsNullOrWhiteSpace(model.Version));
            Assert.Throws<InvalidOperationException>(() => model.Embed("login button", query: true));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallArtifactsAsync_ResumesPartialDownload_VerifiesSha256_AndReusesValidCache()
    {
        var root = CreateTempDir();
        try
        {
            var payload = new byte[128 * 1024];
            new Random(42).NextBytes(payload);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(payload));

            var requests = 0;
            var sawRangeHeader = false;
            await using var server = new LocalRangeTestServer(async (path, rangeStart, stream, ct) =>
            {
                Interlocked.Increment(ref requests);
                if (path != "/payload.bin")
                {
                    await LocalRangeTestServer.WriteStatusAsync(stream, "404 Not Found", ct);
                    return;
                }

                if (rangeStart is null)
                {
                    // First attempt: claim full size but intentionally drop midway to force resumable retry.
                    var headers = $"HTTP/1.1 200 OK\r\nContent-Length: {payload.Length}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), ct);
                    await stream.WriteAsync(payload.AsMemory(0, 40 * 1024), ct);
                    await stream.FlushAsync(ct);
                    return;
                }

                sawRangeHeader = true;
                var start = (int)rangeStart.Value;
                var remaining = payload.Length - start;
                var partialHeaders = $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {start}-{payload.Length - 1}/{payload.Length}\r\nContent-Length: {remaining}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(partialHeaders), ct);
                await stream.WriteAsync(payload.AsMemory(start, remaining), ct);
                await stream.FlushAsync(ct);
            });

            var files = new[]
            {
                new E5ModelArtifact("payload.bin", "payload.bin", payload.Length, sha256)
            };

            using var http = new HttpClient();
            await E5Model.DownloadVerifiedArtifactsAsync(root, server.BaseUri, files, http);

            Assert.True(sawRangeHeader);
            Assert.Equal(2, requests);
            var saved = await File.ReadAllBytesAsync(Path.Combine(root, "models", "payload.bin"));
            Assert.Equal(payload, saved);
            Assert.False(File.Exists(Path.Combine(root, "models", "payload.bin.part")));

            // Second run must reuse valid cache with zero HTTP calls.
            await E5Model.DownloadVerifiedArtifactsAsync(root, server.BaseUri, files, http);
            Assert.Equal(2, requests);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstallArtifactsAsync_RejectsCorruptSha256_AndLeavesNoModelFile()
    {
        var root = CreateTempDir();
        try
        {
            var payload = Encoding.UTF8.GetBytes("corrupted-model-bytes");
            var wrongSha = new string('0', 64);

            await using var server = new LocalRangeTestServer(async (_, _, stream, ct) =>
            {
                var headers = $"HTTP/1.1 200 OK\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), ct);
                await stream.WriteAsync(payload, ct);
                await stream.FlushAsync(ct);
            });

            var files = new[]
            {
                new E5ModelArtifact("bad.bin", "bad.bin", payload.Length, wrongSha)
            };

            using var http = new HttpClient();
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                E5Model.DownloadVerifiedArtifactsAsync(root, server.BaseUri, files, http));

            Assert.False(File.Exists(Path.Combine(root, "models", "bad.bin")));
            Assert.False(File.Exists(Path.Combine(root, "models", "bad.bin.part")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RealModel_Embeds384NormalizedVectors_RanksVietnameseToEnglish_AndLazyIdleReleases()
    {
        var smokeRoot = FindSmokeDataRoot();
        var allowDownload = string.Equals(
            Environment.GetEnvironmentVariable("CASESNAP_RUN_MODEL_DOWNLOAD"),
            "1",
            StringComparison.Ordinal);

        if (allowDownload)
        {
            await E5Model.InstallAsync(smokeRoot);
        }

        using var model = new E5Model(smokeRoot)
        {
            IdleTimeout = TimeSpan.FromMilliseconds(250)
        };

        if (!model.Available)
        {
            // Skip live ONNX assertions only when offline and smoke model hasn't been installed yet.
            return;
        }

        Assert.False(model.IsLoaded);

        var viLoginQuery = model.Embed("Sau 5 lần nhập sai mật khẩu thì khóa tài khoản đăng nhập", query: true);
        Assert.True(model.IsLoaded);
        Assert.Equal(384, viLoginQuery.Length);
        AssertNormalized(viLoginQuery);

        var loginPassage = model.Embed("Login page: Sign in form with username, password input and account locked status after failed attempts", query: false);
        var adminUnlockPassage = model.Embed("Users admin page: Manage users table and unlock locked user accounts button", query: false);
        var ordersPassage = model.Embed("Orders page: View customer purchase history, invoices and shipping address", query: false);

        var queryPrefixVec = model.Embed("unlock user account", query: true);
        var passagePrefixVec = model.Embed("unlock user account", query: false);
        Assert.NotEqual(queryPrefixVec, passagePrefixVec);

        var loginScore = Cosine(viLoginQuery, loginPassage);
        var ordersScore = Cosine(viLoginQuery, ordersPassage);
        Assert.True(loginScore > ordersScore + 0.05f,
            $"Expected Vietnamese login query to match English login passage ({loginScore:F4}) over orders passage ({ordersScore:F4}).");

        var viUnlockQuery = model.Embed("Quản trị viên mở khóa tài khoản người dùng", query: true);
        var unlockScore = Cosine(viUnlockQuery, adminUnlockPassage);
        var unlockOrdersScore = Cosine(viUnlockQuery, ordersPassage);
        output.WriteLine($"vi-login->en-login={loginScore:F4}, vi-login->en-orders={ordersScore:F4}, vi-unlock->en-admin={unlockScore:F4}, vi-unlock->en-orders={unlockOrdersScore:F4}, sample[0..3]=[{viLoginQuery[0]:F4},{viLoginQuery[1]:F4},{viLoginQuery[2]:F4},{viLoginQuery[3]:F4}]");
        Assert.True(unlockScore > unlockOrdersScore + 0.05f,
            $"Expected Vietnamese unlock query to match English admin unlock passage ({unlockScore:F4}) over orders passage ({unlockOrdersScore:F4}).");

        // Wait for idle release and verify lazy reload.
        await Task.Delay(650);
        Assert.False(model.IsLoaded);

        var reloaded = model.Embed("Sau 5 lần nhập sai mật khẩu thì khóa tài khoản đăng nhập", query: true);
        Assert.True(model.IsLoaded);
        Assert.True(Cosine(viLoginQuery, reloaded) > 0.9999f);

        // Edge cases: empty input and long input exceeding 512 tokens.
        var emptyVec = model.Embed(string.Empty, query: true);
        Assert.Equal(384, emptyVec.Length);
        AssertNormalized(emptyVec);

        var longText = string.Join(' ', Enumerable.Repeat("authentication password locked account login retry", 200));
        var longVec = model.Embed(longText, query: false);
        Assert.Equal(384, longVec.Length);
        AssertNormalized(longVec);
    }

    [Fact]
    public async Task InstallAsync_ReusesOfflineVerifiedBundle_WithoutNetwork_AndPassesVectorSmoke()
    {
        var smokeRoot = FindSmokeDataRoot();
        var smokeModels = Path.Combine(smokeRoot, "models");
        if (!new E5Model(smokeRoot).Available)
            return;

        var offlineRoot = CreateTempDir();
        try
        {
            var destModels = Path.Combine(offlineRoot, "models");
            Directory.CreateDirectory(destModels);
            foreach (var artifact in E5Model.PinnedArtifacts)
                File.Copy(Path.Combine(smokeModels, artifact.LocalName), Path.Combine(destModels, artifact.LocalName));

            // InstallAsync must verify SHA256 locally, write metadata.json, and run vector smoke with zero downloads.
            await E5Model.InstallAsync(offlineRoot);

            Assert.True(File.Exists(Path.Combine(destModels, "metadata.json")));
            using var model = new E5Model(offlineRoot);
            Assert.True(model.Available);
            var vec = model.Embed("offline bundle smoke", query: true);
            Assert.Equal(384, vec.Length);
            AssertNormalized(vec);
        }
        finally
        {
            Directory.Delete(offlineRoot, recursive: true);
        }
    }

    private static void AssertNormalized(float[] vector)
    {
        double sumSq = 0;
        foreach (var v in vector)
        {
            Assert.True(float.IsFinite(v));
            sumSq += (double)v * v;
        }
        var norm = Math.Sqrt(sumSq);
        Assert.InRange(norm, 0.99, 1.01);
    }

    private static float Cosine(float[] a, float[] b)
    {
        double dot = 0;
        for (var i = 0; i < a.Length; i++)
            dot += (double)a[i] * b[i];
        return (float)dot;
    }

    private sealed class LocalRangeTestServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public Uri BaseUri { get; }

        public LocalRangeTestServer(Func<string, long?, NetworkStream, CancellationToken, Task> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/");
            _loop = Task.Run(() => AcceptLoopAsync(handler, _cts.Token));
        }

        private async Task AcceptLoopAsync(
            Func<string, long?, NetworkStream, CancellationToken, Task> handler,
            CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var requestText = await ReadHeadersAsync(stream, ct);
                        if (string.IsNullOrEmpty(requestText))
                            return;

                        var lines = requestText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                        var parts = lines[0].Split(' ');
                        var path = parts.Length > 1 ? parts[1] : "/";
                        long? rangeStart = null;
                        foreach (var line in lines.Skip(1))
                        {
                            if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                            {
                                var val = line["Range:".Length..].Trim();
                                if (val.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                                {
                                    var dash = val.IndexOf('-', 6);
                                    var startStr = dash > 6 ? val[6..dash] : val[6..];
                                    if (long.TryParse(startStr, out var s))
                                        rangeStart = s;
                                }
                            }
                        }

                        await handler(path, rangeStart, stream, ct);
                    }
                }, ct);
            }
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[4096];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
                if (read == 0) break;
                total += read;
                var text = Encoding.ASCII.GetString(buffer, 0, total);
                if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                    return text;
            }
            return Encoding.ASCII.GetString(buffer, 0, total);
        }

        public static Task WriteStatusAsync(NetworkStream stream, string status, CancellationToken ct)
        {
            var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return stream.WriteAsync(bytes, ct).AsTask();
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop; } catch { }
            _cts.Dispose();
        }
    }
}
