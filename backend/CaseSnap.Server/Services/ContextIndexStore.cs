using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

[assembly: InternalsVisibleTo("CaseSnap.Server.Tests")]

namespace CaseSnap.Server.Services;

internal interface IContextEmbedder : IDisposable
{
    bool Available { get; }
    string Version { get; }
    float[] Embed(string text, bool query);
}

internal sealed class E5ModelEmbedder(string dataRoot) : IContextEmbedder
{
    private readonly E5Model _model = new(dataRoot);

    public bool Available => _model.Available;
    public string Version => _model.Available ? _model.Version : "keyword-only";
    public float[] Embed(string text, bool query) => _model.Embed(text, query);
    public void Dispose() => _model.Dispose();
}

internal sealed record ContextIndexHit(
    string ItemKey,
    string Kind,
    string RefId,
    string PageId,
    string Role,
    string MetadataJson,
    double Score,
    bool MatchedFts,
    bool MatchedCosine);

internal sealed partial class ContextIndexStore : IDisposable
{
    public const string UrlNormVersion = "url:v1";
    public const string ComponentNormVersion = "component:v1";
    public const string TestCaseNormVersion = "test_case:v1";

    private readonly string _dbPath;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _initialized;

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.Compiled)]
    private static partial Regex QueryTokenRegex();

    public ContextIndexStore(JsonDataStore store)
    {
        _dbPath = store.DatabasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
    }

    public static string GetNormVersion(string kind) => kind switch
    {
        "url" => UrlNormVersion,
        "component" => ComponentNormVersion,
        "test_case" => TestCaseNormVersion,
        _ => "v1"
    };

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();

        if (!_initialized)
        {
            using var ddl = conn.CreateCommand();
            ddl.CommandText = """
                CREATE TABLE IF NOT EXISTS context_items (
                    item_key TEXT PRIMARY KEY,
                    kind TEXT NOT NULL,
                    project_id TEXT NOT NULL,
                    environment TEXT NOT NULL,
                    page_id TEXT NOT NULL,
                    role TEXT NOT NULL,
                    ref_id TEXT NOT NULL,
                    content_hash TEXT NOT NULL,
                    norm_version TEXT NOT NULL,
                    model_version TEXT NOT NULL,
                    text_content TEXT NOT NULL,
                    embedding BLOB,
                    metadata_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_context_items_scope
                    ON context_items(kind, project_id, environment, role);
                CREATE VIRTUAL TABLE IF NOT EXISTS context_fts USING fts5(
                    item_key UNINDEXED,
                    kind UNINDEXED,
                    project_id UNINDEXED,
                    environment UNINDEXED,
                    role UNINDEXED,
                    text_content,
                    tokenize = 'unicode61 remove_diacritics 2'
                );
                """;
            ddl.ExecuteNonQuery();
            _initialized = true;
        }

        return conn;
    }

    public async Task<bool> UpsertItemAsync(
        string itemKey,
        string kind,
        string projectId,
        string environment,
        string pageId,
        string role,
        string refId,
        string contentHash,
        string textContent,
        string metadataJson,
        IContextEmbedder embedder,
        CancellationToken ct = default)
    {
        var normVersion = GetNormVersion(kind);
        var (safeText, _) = PathSafety.RedactSensitiveText(textContent);

        await _lock.WaitAsync(ct);
        try
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            string? existingHash = null;
            string? existingNorm = null;
            string? existingModel = null;
            byte[]? existingBlob = null;

            using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = """
                    SELECT content_hash, norm_version, model_version, embedding
                    FROM context_items WHERE item_key = $k
                    """;
                check.Parameters.AddWithValue("$k", itemKey);
                using var reader = check.ExecuteReader();
                if (reader.Read())
                {
                    existingHash = reader.GetString(0);
                    existingNorm = reader.GetString(1);
                    existingModel = reader.GetString(2);
                    existingBlob = reader.IsDBNull(3) ? null : (byte[])reader[3];
                }
            }

            var modelVersion = embedder.Available ? embedder.Version : (existingModel ?? "keyword-only");
            var canReuseEmbedding =
                existingHash == contentHash &&
                existingNorm == normVersion &&
                existingBlob is not null &&
                (!embedder.Available || existingModel == embedder.Version);

            byte[]? embeddingBlob = existingBlob;
            var embeddedNow = false;
            if (!canReuseEmbedding)
            {
                if (embedder.Available)
                {
                    var vec = embedder.Embed(safeText, query: false);
                    embeddingBlob = FloatArrayToBytes(vec);
                    modelVersion = embedder.Version;
                    embeddedNow = true;
                }
                else
                {
                    embeddingBlob = null;
                    modelVersion = "keyword-only";
                }
            }

            using (var upsert = conn.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = """
                    INSERT INTO context_items (
                        item_key, kind, project_id, environment, page_id, role, ref_id,
                        content_hash, norm_version, model_version, text_content, embedding, metadata_json, updated_at
                    ) VALUES (
                        $key, $kind, $proj, $env, $page, $role, $ref,
                        $hash, $norm, $model, $text, $emb, $meta, $updated
                    )
                    ON CONFLICT(item_key) DO UPDATE SET
                        kind = excluded.kind,
                        project_id = excluded.project_id,
                        environment = excluded.environment,
                        page_id = excluded.page_id,
                        role = excluded.role,
                        ref_id = excluded.ref_id,
                        content_hash = excluded.content_hash,
                        norm_version = excluded.norm_version,
                        model_version = excluded.model_version,
                        text_content = excluded.text_content,
                        embedding = excluded.embedding,
                        metadata_json = excluded.metadata_json,
                        updated_at = excluded.updated_at;
                    """;
                upsert.Parameters.AddWithValue("$key", itemKey);
                upsert.Parameters.AddWithValue("$kind", kind);
                upsert.Parameters.AddWithValue("$proj", projectId);
                upsert.Parameters.AddWithValue("$env", environment);
                upsert.Parameters.AddWithValue("$page", pageId);
                upsert.Parameters.AddWithValue("$role", role);
                upsert.Parameters.AddWithValue("$ref", refId);
                upsert.Parameters.AddWithValue("$hash", contentHash);
                upsert.Parameters.AddWithValue("$norm", normVersion);
                upsert.Parameters.AddWithValue("$model", modelVersion);
                upsert.Parameters.AddWithValue("$text", safeText);
                upsert.Parameters.AddWithValue("$emb", embeddingBlob is null ? DBNull.Value : embeddingBlob);
                upsert.Parameters.AddWithValue("$meta", metadataJson);
                upsert.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
                upsert.ExecuteNonQuery();
            }

            using (var delFts = conn.CreateCommand())
            {
                delFts.Transaction = tx;
                delFts.CommandText = "DELETE FROM context_fts WHERE item_key = $k";
                delFts.Parameters.AddWithValue("$k", itemKey);
                delFts.ExecuteNonQuery();
            }

            using (var insFts = conn.CreateCommand())
            {
                insFts.Transaction = tx;
                insFts.CommandText = """
                    INSERT INTO context_fts (item_key, kind, project_id, environment, role, text_content)
                    VALUES ($key, $kind, $proj, $env, $role, $text)
                    """;
                insFts.Parameters.AddWithValue("$key", itemKey);
                insFts.Parameters.AddWithValue("$kind", kind);
                insFts.Parameters.AddWithValue("$proj", projectId);
                insFts.Parameters.AddWithValue("$env", environment);
                insFts.Parameters.AddWithValue("$role", role);
                insFts.Parameters.AddWithValue("$text", safeText);
                insFts.ExecuteNonQuery();
            }

            tx.Commit();
            return embeddedNow;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task DeleteItemAsync(string itemKey, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var d1 = conn.CreateCommand())
            {
                d1.Transaction = tx;
                d1.CommandText = "DELETE FROM context_items WHERE item_key = $k";
                d1.Parameters.AddWithValue("$k", itemKey);
                d1.ExecuteNonQuery();
            }

            using (var d2 = conn.CreateCommand())
            {
                d2.Transaction = tx;
                d2.CommandText = "DELETE FROM context_fts WHERE item_key = $k";
                d2.Parameters.AddWithValue("$k", itemKey);
                d2.ExecuteNonQuery();
            }

            tx.Commit();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<(Dictionary<string, List<ContextIndexHit>> Results, string SearchMode)> SearchAsync(
        string projectId,
        string? environment,
        string? role,
        string query,
        int pageLimit,
        int componentLimit,
        int testCaseLimit,
        IContextEmbedder embedder,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            using var conn = OpenConnection();
            var isHybrid = embedder.Available;

            if (isHybrid)
            {
                RefreshStaleEmbeddingsLocked(conn, projectId, environment, role, embedder);
            }

            // Compute query vector in memory only; never persist query/AC vectors in SQLite.
            float[]? queryVec = isHybrid && !string.IsNullOrWhiteSpace(query)
                ? NormalizeVector(embedder.Embed(query, query: true))
                : null;

            var ftsQuery = BuildFtsQuery(query);
            var results = new Dictionary<string, List<ContextIndexHit>>(StringComparer.Ordinal);
            foreach (var (kind, limit) in new[] { ("url", pageLimit), ("component", componentLimit), ("test_case", testCaseLimit) })
            {
                results[kind] = SearchKindLocked(conn, kind, projectId, environment, role, ftsQuery, queryVec, limit);
            }

            return (results, isHybrid ? "hybrid" : "keyword");
        }
        finally
        {
            _lock.Release();
        }
    }

    private static void RefreshStaleEmbeddingsLocked(
        SqliteConnection conn,
        string projectId,
        string? environment,
        string? role,
        IContextEmbedder embedder)
    {
        var staleRows = new List<(string Key, string Kind, string Text)>();
        using (var cmd = conn.CreateCommand())
        {
            var sb = new StringBuilder("""
                SELECT item_key, kind, text_content, norm_version, model_version, embedding
                FROM context_items
                WHERE LOWER(project_id) = LOWER($proj)
                """);
            cmd.Parameters.AddWithValue("$proj", projectId);
            if (!string.IsNullOrWhiteSpace(environment))
            {
                sb.Append(" AND LOWER(environment) = LOWER($env)");
                cmd.Parameters.AddWithValue("$env", environment.Trim());
            }
            if (!string.IsNullOrWhiteSpace(role))
            {
                sb.Append(" AND LOWER(role) = LOWER($role)");
                cmd.Parameters.AddWithValue("$role", role.Trim());
            }
            cmd.CommandText = sb.ToString();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var kind = reader.GetString(1);
                var text = reader.GetString(2);
                var norm = reader.GetString(3);
                var model = reader.GetString(4);
                var hasEmb = !reader.IsDBNull(5);

                if (!hasEmb || model != embedder.Version || norm != GetNormVersion(kind))
                {
                    staleRows.Add((key, kind, text));
                }
            }
        }

        if (staleRows.Count == 0) return;

        using var tx = conn.BeginTransaction();
        foreach (var (key, kind, text) in staleRows)
        {
            var vec = embedder.Embed(text, query: false);
            var blob = FloatArrayToBytes(vec);
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE context_items
                SET embedding = $emb, model_version = $model, norm_version = $norm, updated_at = $updated
                WHERE item_key = $key
                """;
            upd.Parameters.AddWithValue("$emb", blob);
            upd.Parameters.AddWithValue("$model", embedder.Version);
            upd.Parameters.AddWithValue("$norm", GetNormVersion(kind));
            upd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
            upd.Parameters.AddWithValue("$key", key);
            upd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static List<ContextIndexHit> SearchKindLocked(
        SqliteConnection conn,
        string kind,
        string projectId,
        string? environment,
        string? role,
        string? ftsQuery,
        float[]? queryVec,
        int limit)
    {
        if (limit <= 0) return [];

        var ftsRanks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(ftsQuery))
        {
            using var ftsCmd = conn.CreateCommand();
            var sb = new StringBuilder("""
                SELECT item_key, bm25(context_fts) AS rank
                FROM context_fts
                WHERE context_fts MATCH $q
                  AND kind = $kind
                  AND LOWER(project_id) = LOWER($proj)
                """);
            ftsCmd.Parameters.AddWithValue("$q", ftsQuery);
            ftsCmd.Parameters.AddWithValue("$kind", kind);
            ftsCmd.Parameters.AddWithValue("$proj", projectId);

            if (!string.IsNullOrWhiteSpace(environment))
            {
                sb.Append(" AND LOWER(environment) = LOWER($env)");
                ftsCmd.Parameters.AddWithValue("$env", environment.Trim());
            }
            if (!string.IsNullOrWhiteSpace(role))
            {
                sb.Append(" AND LOWER(role) = LOWER($role)");
                ftsCmd.Parameters.AddWithValue("$role", role.Trim());
            }
            sb.Append(" ORDER BY rank ASC LIMIT 50");
            ftsCmd.CommandText = sb.ToString();

            using var reader = ftsCmd.ExecuteReader();
            var rankIdx = 1;
            while (reader.Read())
            {
                ftsRanks[reader.GetString(0)] = rankIdx++;
            }
        }

        // Load all scoped candidates for metadata lookup and (when hybrid) cosine ranking
        var candidates = new List<(string Key, string RefId, string PageId, string Role, string Meta, byte[]? Emb)>();
        using (var cmd = conn.CreateCommand())
        {
            var sb = new StringBuilder("""
                SELECT item_key, ref_id, page_id, role, metadata_json, embedding
                FROM context_items
                WHERE kind = $kind
                  AND LOWER(project_id) = LOWER($proj)
                """);
            cmd.Parameters.AddWithValue("$kind", kind);
            cmd.Parameters.AddWithValue("$proj", projectId);
            if (!string.IsNullOrWhiteSpace(environment))
            {
                sb.Append(" AND LOWER(environment) = LOWER($env)");
                cmd.Parameters.AddWithValue("$env", environment.Trim());
            }
            if (!string.IsNullOrWhiteSpace(role))
            {
                sb.Append(" AND LOWER(role) = LOWER($role)");
                cmd.Parameters.AddWithValue("$role", role.Trim());
            }
            cmd.CommandText = sb.ToString();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                candidates.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : (byte[])reader[5]));
            }
        }

        var cosScores = new Dictionary<string, double>(StringComparer.Ordinal);
        var cosRanks = new Dictionary<string, int>(StringComparer.Ordinal);
        if (queryVec is not null)
        {
            foreach (var c in candidates)
            {
                if (c.Emb is null || c.Emb.Length == 0) continue;
                var vec = BytesToFloatArray(c.Emb);
                if (vec.Length != queryVec.Length) continue;
                var sim = CosineSimilarity(queryVec, vec);
                if (sim > 0.05)
                {
                    cosScores[c.Key] = sim;
                }
            }

            var cosIdx = 1;
            foreach (var kv in cosScores.OrderByDescending(x => x.Value))
            {
                cosRanks[kv.Key] = cosIdx++;
            }
        }

        // Reciprocal Rank Fusion over union of FTS5 hits and Cosine hits
        const double rrfK = 60.0;
        var hits = new List<ContextIndexHit>();
        foreach (var c in candidates)
        {
            var hasFts = ftsRanks.TryGetValue(c.Key, out var fRank);
            var hasCos = cosRanks.TryGetValue(c.Key, out var cRank);
            if (!hasFts && !hasCos) continue;

            double score;
            if (queryVec is not null)
            {
                var rrf = (hasFts ? 1.0 / (rrfK + fRank) : 0.0) + (hasCos ? 1.0 / (rrfK + cRank) : 0.0);
                var cosBonus = hasCos ? cosScores[c.Key] * 0.01 : 0.0;
                score = Math.Round((rrf * rrfK / 2.0) + cosBonus, 4);
            }
            else
            {
                score = Math.Round(1.0 / (1.0 + (fRank - 1) * 0.25), 4);
            }

            hits.Add(new ContextIndexHit(c.Key, kind, c.RefId, c.PageId, c.Role, c.Meta, score, hasFts, hasCos));
        }

        return hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.RefId, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    private static string? BuildFtsQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var tokens = QueryTokenRegex()
            .Matches(query)
            .Select(m => m.Value.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(16)
            .ToList();
        if (tokens.Count == 0) return null;
        return string.Join(" OR ", tokens.Select(t => $"\"{t.Replace("\"", "\"\"")}\"*"));
    }

    private static byte[] FloatArrayToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), vector[i]);
        }
        return bytes;
    }

    private static float[] BytesToFloatArray(byte[] bytes)
    {
        var count = bytes.Length / sizeof(float);
        var result = new float[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4, 4));
        }
        return result;
    }

    private static float[] NormalizeVector(float[] v)
    {
        double sum = 0;
        for (var i = 0; i < v.Length; i++) sum += (double)v[i] * v[i];
        var norm = Math.Sqrt(sum);
        if (norm <= 1e-12) return v;
        var copy = new float[v.Length];
        for (var i = 0; i < v.Length; i++) copy[i] = (float)(v[i] / norm);
        return copy;
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            na += (double)a[i] * a[i];
            nb += (double)b[i] * b[i];
        }
        var denom = Math.Sqrt(na) * Math.Sqrt(nb);
        return denom <= 1e-12 ? 0.0 : dot / denom;
    }

    public void Dispose()
    {
        try
        {
            using var conn = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(conn);
        }
        catch { }
        _lock.Dispose();
    }
}
