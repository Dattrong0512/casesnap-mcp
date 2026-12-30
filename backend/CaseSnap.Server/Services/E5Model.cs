using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace CaseSnap.Server.Services;

public sealed record E5ModelArtifact(
    string LocalName,
    string RemotePath,
    long ExpectedSize,
    string ExpectedSha256);

public sealed class E5Model(string dataRoot) : IDisposable
{
    public const string ModelId = "intfloat/multilingual-e5-small";
    public const string PinnedRevision = "614241f622f53c4eeff9890bdc4f31cfecc418b3";
    public const string PinnedVersion = $"{ModelId}@{PinnedRevision}:qint8";
    public const int Dimensions = 384;
    public const int MaxSequenceLength = 512;

    public static readonly Uri HuggingFaceResolveBaseUri =
        new($"https://huggingface.co/{ModelId}/resolve/{PinnedRevision}/");

    public static readonly IReadOnlyList<E5ModelArtifact> PinnedArtifacts =
    [
        new(
            LocalName: "model_qint8_avx512_vnni.onnx",
            RemotePath: "onnx/model_qint8_avx512_vnni.onnx",
            ExpectedSize: 118_346_824L,
            ExpectedSha256: "dd476dd0c2514e9b9be83aeb3853fac0763e0bdf4a71645407587d77c48a2d88"),
        new(
            LocalName: "tokenizer.json",
            RemotePath: "onnx/tokenizer.json",
            ExpectedSize: 17_082_730L,
            ExpectedSha256: "0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39"),
        new(
            LocalName: "config.json",
            RemotePath: "onnx/config.json",
            ExpectedSize: 653L,
            ExpectedSha256: "bbb7c1333fc4b3e27fbc9cd5d2070aabcc1d4dfb99917c3633e772f97545a6b6")
    ];

    private const string MetadataFileName = "metadata.json";
    private const int DownloadBufferSize = 64 * 1024;
    private const int MaxDownloadAttempts = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _modelsDir = GetModelsDirectory(dataRoot);
    private readonly object _sync = new();
    private InferenceSession? _session;
    private SentencePieceTokenizer? _tokenizer;
    private bool _hasTokenTypeIds;
    private string _outputName = "last_hidden_state";
    private Timer? _idleTimer;
    private DateTime _lastUsedUtc;
    private bool _disposed;

    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(5);

    public string Version => PinnedVersion;

    public bool IsLoaded
    {
        get
        {
            lock (_sync)
                return _session is not null && _tokenizer is not null;
        }
    }

    public bool Available
    {
        get
        {
            if (!Directory.Exists(_modelsDir))
                return false;

            foreach (var artifact in PinnedArtifacts)
            {
                var info = new FileInfo(Path.Combine(_modelsDir, artifact.LocalName));
                if (!info.Exists || info.Length != artifact.ExpectedSize)
                    return false;
            }

            var metaPath = Path.Combine(_modelsDir, MetadataFileName);
            if (File.Exists(metaPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    if (doc.RootElement.TryGetProperty("version", out var ver) &&
                        !string.Equals(ver.GetString(), PinnedVersion, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                catch
                {
                    return false;
                }
            }

            return true;
        }
    }

    public float[] Embed(string text, bool query)
    {
        ArgumentNullException.ThrowIfNull(text);

        var prefixed = (query ? "query: " : "passage: ") + text;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureLoadedLocked();

            var encoded = _tokenizer!.EncodeToIds(prefixed, addBeginningOfSentence: true, addEndOfSentence: true);
            if (encoded.Count == 0)
                throw new InvalidOperationException("Tokenizer returned an empty sequence.");

            var seqLen = Math.Min(encoded.Count, MaxSequenceLength);
            var inputIds = new long[seqLen];
            var attentionMask = new long[seqLen];
            for (var i = 0; i < seqLen; i++)
            {
                inputIds[i] = encoded[i];
                attentionMask[i] = 1L;
            }

            // Preserve EOS token when truncating long inputs.
            if (encoded.Count > MaxSequenceLength)
                inputIds[seqLen - 1] = encoded[^1];

            int[] dims = [1, seqLen];
            var inputs = new List<NamedOnnxValue>(_hasTokenTypeIds ? 3 : 2)
            {
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(inputIds, dims)),
                NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(attentionMask, dims))
            };

            if (_hasTokenTypeIds)
            {
                var tokenTypeIds = new long[seqLen];
                inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(tokenTypeIds, dims)));
            }

            using var results = _session!.Run(inputs);
            var output = results.FirstOrDefault(r => r.Name == _outputName) ?? results[0];
            var tensor = output.AsTensor<float>();

            var vector = MeanPoolAndNormalize(tensor, seqLen);
            ValidateVector(vector);

            _lastUsedUtc = DateTime.UtcNow;
            ScheduleIdleReleaseLocked();
            return vector;
        }
    }

    public static async Task InstallAsync(string dataRoot, CancellationToken ct = default)
    {
        using var http = CreateHttpClient();
        await DownloadVerifiedArtifactsAsync(dataRoot, HuggingFaceResolveBaseUri, PinnedArtifacts, http, ct)
            .ConfigureAwait(false);

        var modelsDir = GetModelsDirectory(dataRoot);
        var metadata = new
        {
            modelId = ModelId,
            revision = PinnedRevision,
            version = PinnedVersion,
            dimensions = Dimensions,
            files = PinnedArtifacts.Select(a => new
            {
                localName = a.LocalName,
                remotePath = a.RemotePath,
                size = a.ExpectedSize,
                sha256 = a.ExpectedSha256
            }).ToArray(),
            verifiedAtUtc = DateTime.UtcNow
        };

        var metaPath = Path.Combine(modelsDir, MetadataFileName);
        var metaTmp = metaPath + ".tmp";
        await File.WriteAllTextAsync(metaTmp, JsonSerializer.Serialize(metadata, JsonOptions), ct)
            .ConfigureAwait(false);
        MoveFileWithRetry(metaTmp, metaPath);

        using var model = new E5Model(dataRoot);
        if (!model.Available)
            throw new InvalidOperationException($"Installed E5 model in '{modelsDir}' failed availability validation.");

        var smoke = model.Embed("casesnap-mcp model smoke check", query: true);
        ValidateVector(smoke);
    }

    public static async Task DownloadVerifiedArtifactsAsync(
        string dataRoot,
        Uri baseUri,
        IReadOnlyList<E5ModelArtifact> artifacts,
        HttpClient http,
        CancellationToken ct = default)
    {
        var modelsDir = GetModelsDirectory(dataRoot);
        Directory.CreateDirectory(modelsDir);

        foreach (var artifact in artifacts)
        {
            var finalPath = Path.Combine(modelsDir, artifact.LocalName);
            if (File.Exists(finalPath))
            {
                var existingInfo = new FileInfo(finalPath);
                if (existingInfo.Length == artifact.ExpectedSize &&
                    string.Equals(await ComputeSha256Async(finalPath, ct).ConfigureAwait(false),
                        artifact.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            await DownloadSingleArtifactAsync(baseUri, artifact, finalPath, http, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _idleTimer?.Dispose();
            _idleTimer = null;
            UnloadLocked();
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_session is not null && _tokenizer is not null)
            return;

        if (!Available)
            throw new InvalidOperationException($"E5 model is not available in '{_modelsDir}'. Run E5Model.InstallAsync first.");

        var tokenizerPath = Path.Combine(_modelsDir, PinnedArtifacts[1].LocalName);
        var modelPath = Path.Combine(_modelsDir, PinnedArtifacts[0].LocalName);

        using (var fs = File.OpenRead(tokenizerPath))
        {
            _tokenizer = SentencePieceTokenizer.CreateFromTokenizerJson(
                fs,
                addBeginningOfSentence: true,
                addEndOfSentence: true);
        }

        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1
        };

        _session = new InferenceSession(modelPath, options);
        _hasTokenTypeIds = _session.InputMetadata.ContainsKey("token_type_ids");
        _outputName = _session.OutputMetadata.ContainsKey("last_hidden_state")
            ? "last_hidden_state"
            : _session.OutputMetadata.Keys.First();
    }

    private void ScheduleIdleReleaseLocked()
    {
        var timeout = IdleTimeout;
        if (timeout <= TimeSpan.Zero || timeout == Timeout.InfiniteTimeSpan)
            return;

        _idleTimer ??= new Timer(OnIdleTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _idleTimer.Change(timeout, Timeout.InfiniteTimeSpan);
    }

    private void OnIdleTimer(object? state)
    {
        lock (_sync)
        {
            if (_disposed || _session is null)
                return;

            var elapsed = DateTime.UtcNow - _lastUsedUtc;
            if (elapsed >= IdleTimeout)
            {
                UnloadLocked();
            }
            else
            {
                var remaining = IdleTimeout - elapsed;
                _idleTimer?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void UnloadLocked()
    {
        _session?.Dispose();
        _session = null;
        _tokenizer = null;
    }

    private static float[] MeanPoolAndNormalize(Tensor<float> hidden, int seqLen)
    {
        if (hidden.Dimensions.Length != 3 || hidden.Dimensions[2] != Dimensions)
            throw new InvalidOperationException($"Unexpected ONNX output shape [{string.Join(",", hidden.Dimensions.ToArray())}].");

        var pooled = new double[Dimensions];
        for (var t = 0; t < seqLen; t++)
        {
            for (var d = 0; d < Dimensions; d++)
                pooled[d] += hidden[0, t, d];
        }

        double normSq = 0;
        for (var d = 0; d < Dimensions; d++)
        {
            pooled[d] /= seqLen;
            normSq += pooled[d] * pooled[d];
        }

        var norm = Math.Sqrt(normSq);
        if (norm <= 0 || !double.IsFinite(norm))
            throw new InvalidOperationException("Computed embedding has zero or non-finite L2 norm.");

        var result = new float[Dimensions];
        for (var d = 0; d < Dimensions; d++)
            result[d] = (float)(pooled[d] / norm);

        return result;
    }

    private static void ValidateVector(float[] vector)
    {
        if (vector.Length != Dimensions)
            throw new InvalidOperationException($"Expected {Dimensions}-dim vector, got {vector.Length}.");

        double sumSq = 0;
        foreach (var v in vector)
        {
            if (!float.IsFinite(v))
                throw new InvalidOperationException("Embedding vector contains non-finite value.");
            sumSq += (double)v * v;
        }

        var norm = Math.Sqrt(sumSq);
        if (norm < 0.99 || norm > 1.01)
            throw new InvalidOperationException($"Embedding vector is not unit-normalized (L2 norm={norm:F4}).");
    }

    private static async Task DownloadSingleArtifactAsync(
        Uri baseUri,
        E5ModelArtifact artifact,
        string finalPath,
        HttpClient http,
        CancellationToken ct)
    {
        var partPath = finalPath + ".part";
        var url = new Uri(baseUri, artifact.RemotePath);
        Exception? lastError = null;
        var hashFailures = 0;

        for (var attempt = 1; attempt <= MaxDownloadAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                long existingLength = 0;
                if (File.Exists(partPath))
                {
                    existingLength = new FileInfo(partPath).Length;
                    if (existingLength == artifact.ExpectedSize)
                    {
                        var partHash = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
                        if (string.Equals(partHash, artifact.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            MoveFileWithRetry(partPath, finalPath);
                            return;
                        }

                        File.Delete(partPath);
                        existingLength = 0;
                    }
                    else if (existingLength > artifact.ExpectedSize)
                    {
                        File.Delete(partPath);
                        existingLength = 0;
                    }
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (existingLength > 0)
                    request.Headers.Range = new RangeHeaderValue(existingLength, null);

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    if (File.Exists(partPath)) File.Delete(partPath);
                    continue;
                }

                if ((int)response.StatusCode >= 500 ||
                    response.StatusCode == HttpStatusCode.TooManyRequests ||
                    response.StatusCode == HttpStatusCode.RequestTimeout)
                {
                    lastError = new HttpRequestException($"Transient HTTP {(int)response.StatusCode} for {url}.");
                    await DelayBackoffAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();

                FileMode fileMode;
                if (response.StatusCode == HttpStatusCode.PartialContent &&
                    existingLength > 0 &&
                    response.Content.Headers.ContentRange?.From == existingLength)
                {
                    fileMode = FileMode.Append;
                }
                else
                {
                    fileMode = FileMode.Create;
                }

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var localStream = new FileStream(partPath, fileMode, FileAccess.Write, FileShare.None, DownloadBufferSize, useAsync: true))
                {
                    var buffer = new byte[DownloadBufferSize];
                    while (true)
                    {
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readCts.CancelAfter(TimeSpan.FromSeconds(60));
                        var read = await remoteStream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                        if (read == 0)
                            break;
                        await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }

                    await localStream.FlushAsync(ct).ConfigureAwait(false);
                }

                var currentLength = new FileInfo(partPath).Length;
                if (currentLength < artifact.ExpectedSize)
                {
                    lastError = new IOException($"Incomplete download for {artifact.LocalName}: {currentLength}/{artifact.ExpectedSize} bytes.");
                    await DelayBackoffAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                var actualHash = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
                if (!string.Equals(actualHash, artifact.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(partPath);
                    hashFailures++;
                    lastError = new InvalidDataException(
                        $"SHA256 mismatch for {artifact.LocalName}: expected {artifact.ExpectedSha256}, got {actualHash}.");
                    if (hashFailures >= 2 || attempt == MaxDownloadAttempts)
                        throw lastError;

                    await DelayBackoffAsync(attempt, ct).ConfigureAwait(false);
                    continue;
                }

                MoveFileWithRetry(partPath, finalPath);
                return;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                lastError = ex;
                if (attempt == MaxDownloadAttempts)
                    throw;

                await DelayBackoffAsync(attempt, ct).ConfigureAwait(false);
            }
        }

        throw lastError ?? new IOException($"Failed to download {artifact.LocalName}.");
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, DownloadBufferSize, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static Task DelayBackoffAsync(int attempt, CancellationToken ct) =>
        Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct);

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("casesnap-mcp/1.0");
        return client;
    }

    private static void MoveFileWithRetry(string source, string destination)
    {
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                if (!File.Exists(destination))
                    File.Move(source, destination);
                else
                    File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 4 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }

    private static string GetModelsDirectory(string dataRoot) =>
        Path.Combine(Path.GetFullPath(dataRoot), "models");
}
