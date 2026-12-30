using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CaseSnap.Server.Services;

public sealed class JsonDataStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly string _dataRoot;
    private readonly string _databasePath;
    private readonly string _legacyStateFilePath;
    private readonly string _exportsRoot;
    private readonly string _backupsRoot;
    private readonly string _connectionString;

    public string DataRoot => _dataRoot;
    public string ExportsRoot => _exportsRoot;
    public string DatabasePath => _databasePath;

    public JsonDataStore(IOptions<CaseSnapOptions> options, IHostEnvironment env)
    {
        var configuredDir = options.Value.DataDirectory;
        _dataRoot = string.IsNullOrWhiteSpace(configuredDir)
            ? Path.GetFullPath(CaseSnapOptions.DefaultDataDirectory)
            : Path.IsPathRooted(configuredDir)
                ? Path.GetFullPath(configuredDir)
                : Path.GetFullPath(Path.Combine(env.ContentRootPath, configuredDir));

        _databasePath = Path.Combine(_dataRoot, "casesnap-mcp.db");
        _legacyStateFilePath = Path.Combine(_dataRoot, "state.json");
        _exportsRoot = Path.Combine(_dataRoot, "exports");
        _backupsRoot = Path.Combine(_dataRoot, "backups");

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        PathSafety.EnsurePrivateDirectory(_dataRoot);
        PathSafety.EnsurePrivateDirectory(_exportsRoot);

        InitializeDatabase();
    }

    public async Task<T> ReadAsync<T>(Func<CaseSnapStoreState, T> reader, CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            var state = LoadState(conn, transaction: null);
            return reader(state);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<T> WriteAsync<T>(Func<CaseSnapStoreState, Task<T>> writer, CancellationToken ct = default)
    {
        await _mutex.WaitAsync(ct);
        try
        {
            await using var conn = await OpenConnectionAsync(ct);
            await using var tx = conn.BeginTransaction(deferred: false);
            try
            {
                var state = LoadState(conn, tx);
                var result = await writer(state);
                SaveState(conn, tx, state);
                await tx.CommitAsync(ct);
                return result;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        finally
        {
            _mutex.Release();
        }
    }

    public Task<T> WriteAsync<T>(Func<CaseSnapStoreState, T> writer, CancellationToken ct = default) =>
        WriteAsync(state => Task.FromResult(writer(state)), ct);

    public async Task<string> WriteArtifactFileAtomicAsync(
        string projectId,
        string runId,
        string category,
        string caseId,
        int attemptNumber,
        string artifactId,
        string safeFileName,
        byte[] content,
        CancellationToken ct = default)
    {
        var safeProject = PathSafety.ValidateSafeId(projectId, nameof(projectId));
        var safeRun = PathSafety.ValidateSafeId(runId, nameof(runId));
        var safeCategory = PathSafety.ValidateSafeId(category, nameof(category));
        var safeCase = PathSafety.ValidateSafeId(caseId, nameof(caseId));
        var safeArtifact = PathSafety.ValidateSafeId(artifactId, nameof(artifactId));
        var validatedFile = PathSafety.ValidateSafeFileName(safeFileName);

        var relativePath = Path.Combine(
            "projects",
            safeProject,
            "runs",
            safeRun,
            safeCategory,
            safeCase,
            attemptNumber.ToString(CultureInfo.InvariantCulture),
            $"{safeArtifact}-{validatedFile}");

        var fullPath = PathSafety.EnsurePathInsideRoot(_dataRoot, Path.Combine(_dataRoot, relativePath));
        await WriteFileAtomicAsync(_dataRoot, fullPath, content, ct);

        return relativePath.Replace('\\', '/');
    }

    public async Task<(string RelativePath, string FullPath)> WriteExportFileAtomicAsync(
        string safeFileName,
        byte[] content,
        CancellationToken ct = default)
    {
        var validatedFile = PathSafety.ValidateSafeFileName(safeFileName);
        PathSafety.EnsurePrivateDirectory(_exportsRoot);

        var fullPath = PathSafety.EnsurePathInsideRoot(_exportsRoot, Path.Combine(_exportsRoot, validatedFile));
        await WriteFileAtomicAsync(_exportsRoot, fullPath, content, ct);

        var relativePath = Path.GetRelativePath(_dataRoot, fullPath).Replace('\\', '/');
        return (relativePath, fullPath);
    }

    public string ResolveDataFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new DomainValidationException("Invalid relative file path.");
        }

        return PathSafety.EnsurePathInsideRoot(_dataRoot, Path.Combine(_dataRoot, relativePath));
    }

    public string ResolveExportFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new DomainValidationException("Invalid relative export path.");
        }

        var fullPath = PathSafety.EnsurePathInsideRoot(_dataRoot, Path.Combine(_dataRoot, relativePath));
        return PathSafety.EnsurePathInsideRoot(_exportsRoot, fullPath);
    }

    public bool TryDeleteDataFile(string relativePath)
    {
        var fullPath = ResolveDataFile(relativePath);
        if (!File.Exists(fullPath))
        {
            return false;
        }

        File.Delete(fullPath);
        return true;
    }

    private void InitializeDatabase()
    {
        var dbAlreadyExists = File.Exists(_databasePath) && new FileInfo(_databasePath).Length > 0;
        var existingSchemaVersion = dbAlreadyExists ? ReadExistingSchemaVersion() : (int?)null;

        // Back up existing database before any schema upgrade migration
        if (dbAlreadyExists && (!existingSchemaVersion.HasValue || existingSchemaVersion.Value < CurrentSchemaVersion))
        {
            BackupExistingDatabase();
        }

        // Import legacy state.json only on first initialization before schema v1 is recorded
        CaseSnapStoreState? legacyState = null;
        string? legacyBackupRelPath = null;
        if (!existingSchemaVersion.HasValue && File.Exists(_legacyStateFilePath))
        {
            legacyBackupRelPath = BackupLegacyStateFile();
            using var stream = File.OpenRead(_legacyStateFilePath);
            legacyState = JsonSerializer.Deserialize<CaseSnapStoreState>(stream, JsonOptions) ?? new CaseSnapStoreState();
        }

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            CreateSchemaTables(conn, tx);

            if (legacyState is not null)
            {
                SaveState(conn, tx, legacyState);
                UpsertMeta(conn, tx, "migrated_from_state_json_at", DateTimeOffset.UtcNow.ToString("O"));
                if (legacyBackupRelPath is not null)
                {
                    UpsertMeta(conn, tx, "legacy_backup_path", legacyBackupRelPath);
                }
            }
            else
            {
                InsertMetaIfMissing(conn, tx, "next_run_number", "1");
                InsertMetaIfMissing(conn, tx, "next_job_number", "1");
                InsertMetaIfMissing(conn, tx, "context_version", "1");
            }

            UpsertMeta(conn, tx, "schema_version", CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture));
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }

        PathSafety.ApplyPrivateFilePermissions(_databasePath);
    }

    private int? ReadExistingSchemaVersion()
    {
        var readOnlyConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(readOnlyConnStr);
        conn.Open();

        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_meta';";
        var hasMetaTable = Convert.ToInt32(checkCmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        if (!hasMetaTable)
        {
            return null;
        }

        using var verCmd = conn.CreateCommand();
        verCmd.CommandText = "SELECT value FROM schema_meta WHERE key = 'schema_version';";
        var raw = verCmd.ExecuteScalar() as string;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private void BackupExistingDatabase()
    {
        PathSafety.EnsurePrivateDirectory(_backupsRoot);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var finalBackup = PathSafety.EnsurePathInsideRoot(
            _backupsRoot,
            Path.Combine(_backupsRoot, $"casesnap-mcp.db.pre-migration.{stamp}.bak"));
        var tempBackup = PathSafety.EnsurePathInsideRoot(
            _backupsRoot,
            $"{finalBackup}.{Guid.NewGuid():N}.tmp");

        try
        {
            var srcConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            var dstConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = tempBackup,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString();

            using (var src = new SqliteConnection(srcConnStr))
            using (var dst = new SqliteConnection(dstConnStr))
            {
                src.Open();
                dst.Open();
                src.BackupDatabase(dst);
            }

            PathSafety.ApplyPrivateFilePermissions(tempBackup);
            MoveAtomic(tempBackup, finalBackup);
            PathSafety.ApplyPrivateFilePermissions(finalBackup);
        }
        catch
        {
            TryDeleteTempFile(tempBackup);
            throw;
        }
    }

    private string BackupLegacyStateFile()
    {
        PathSafety.EnsurePrivateDirectory(_backupsRoot);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var finalBackup = PathSafety.EnsurePathInsideRoot(
            _backupsRoot,
            Path.Combine(_backupsRoot, $"state.json.pre-migration.{stamp}.bak"));
        var bytes = File.ReadAllBytes(_legacyStateFilePath);

        WriteFileAtomicSync(_backupsRoot, finalBackup, bytes);
        return Path.GetRelativePath(_dataRoot, finalBackup).Replace('\\', '/');
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        ConfigurePragmas(conn);
        return conn;
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        ConfigurePragmas(conn);
        return conn;
    }

    private static void ConfigurePragmas(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = FULL;
            PRAGMA busy_timeout = 5000;
            PRAGMA foreign_keys = ON;
            """;
        cmd.ExecuteNonQuery();
    }

    private static void CreateSchemaTables(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS schema_meta (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS projects (
                project_id TEXT PRIMARY KEY,
                environment TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS pages (
                page_key TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                environment TEXT NOT NULL,
                page_id TEXT NOT NULL,
                role TEXT NOT NULL,
                url TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_pages_project ON pages (project_id, environment, page_id);

            CREATE TABLE IF NOT EXISTS components (
                component_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                environment TEXT NOT NULL,
                page_id TEXT NOT NULL,
                role TEXT NOT NULL,
                content_hash TEXT NOT NULL,
                version INTEGER NOT NULL,
                is_stale INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_components_project_page ON components (project_id, page_id, role);

            CREATE TABLE IF NOT EXISTS sync_jobs (
                job_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS runs (
                run_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                ticket_id TEXT NOT NULL,
                title TEXT NOT NULL,
                environment TEXT NOT NULL,
                status TEXT NOT NULL,
                verdict TEXT NOT NULL,
                seq INTEGER NOT NULL,
                plan_locked INTEGER NOT NULL,
                evidence_incomplete INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_runs_project_ticket ON runs (project_id, ticket_id);

            CREATE TABLE IF NOT EXISTS run_cases (
                run_id TEXT NOT NULL,
                case_id TEXT NOT NULL,
                sort_order INTEGER NOT NULL,
                type TEXT NOT NULL,
                title TEXT NOT NULL,
                status TEXT NOT NULL,
                page_id TEXT,
                role TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                PRIMARY KEY (run_id, case_id),
                FOREIGN KEY (run_id) REFERENCES runs (run_id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS attempts (
                run_id TEXT NOT NULL,
                case_id TEXT NOT NULL,
                attempt_id TEXT NOT NULL,
                attempt_number INTEGER NOT NULL,
                status TEXT NOT NULL,
                source TEXT NOT NULL,
                is_closed INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                PRIMARY KEY (run_id, case_id, attempt_id),
                FOREIGN KEY (run_id, case_id) REFERENCES run_cases (run_id, case_id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS artifacts (
                artifact_id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                case_id TEXT NOT NULL,
                attempt_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                file_name TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                sha256 TEXT NOT NULL,
                is_sensitive INTEGER NOT NULL,
                redacted INTEGER NOT NULL,
                is_deleted INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                FOREIGN KEY (run_id, case_id, attempt_id) REFERENCES attempts (run_id, case_id, attempt_id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS run_events (
                run_id TEXT NOT NULL,
                event_order INTEGER NOT NULL,
                seq INTEGER NOT NULL,
                type TEXT NOT NULL,
                message TEXT NOT NULL,
                case_id TEXT,
                attempt_id TEXT,
                timestamp TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                PRIMARY KEY (run_id, event_order),
                FOREIGN KEY (run_id) REFERENCES runs (run_id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS exports (
                export_id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                ticket_id TEXT NOT NULL,
                format TEXT NOT NULL,
                scope TEXT NOT NULL,
                file_name TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                created_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS idempotency_records (
                request_id TEXT PRIMARY KEY,
                operation TEXT NOT NULL,
                payload_hash TEXT NOT NULL,
                response_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static CaseSnapStoreState LoadState(SqliteConnection conn, SqliteTransaction? transaction)
    {
        var state = new CaseSnapStoreState();

        using (var cmd = CreateCommand(conn, transaction, "SELECT key, value FROM schema_meta;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var val = reader.GetString(1);
                switch (key)
                {
                    case "next_run_number" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var nr):
                        state.NextRunNumber = nr;
                        break;
                    case "next_job_number" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var nj):
                        state.NextJobNumber = nj;
                        break;
                    case "context_version" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cv):
                        state.ContextVersion = cv;
                        break;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT project_id, payload_json FROM projects;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<ProjectProfile>(reader.GetString(1), JsonOptions);
                if (item is not null)
                {
                    state.Projects[reader.GetString(0)] = item;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT page_key, payload_json FROM pages;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<PageDefinition>(reader.GetString(1), JsonOptions);
                if (item is not null)
                {
                    state.Pages[reader.GetString(0)] = item;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT component_id, payload_json FROM components;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<DomComponent>(reader.GetString(1), JsonOptions);
                if (item is not null)
                {
                    state.Components[reader.GetString(0)] = item;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT job_id, payload_json FROM sync_jobs;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<SyncJob>(reader.GetString(1), JsonOptions);
                if (item is not null)
                {
                    state.SyncJobs[reader.GetString(0)] = item;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT run_id, payload_json FROM runs;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var run = JsonSerializer.Deserialize<TestRun>(reader.GetString(1), JsonOptions);
                if (run is not null)
                {
                    run.Cases = [];
                    run.Events = [];
                    state.Runs[reader.GetString(0)] = run;
                }
            }
        }

        var caseLookup = new Dictionary<(string RunId, string CaseId), RunCase>();
        using (var cmd = CreateCommand(conn, transaction, "SELECT run_id, case_id, payload_json FROM run_cases ORDER BY run_id, sort_order;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var runId = reader.GetString(0);
                var caseId = reader.GetString(1);
                var runCase = JsonSerializer.Deserialize<RunCase>(reader.GetString(2), JsonOptions);
                if (runCase is not null && state.Runs.TryGetValue(runId, out var run))
                {
                    runCase.Attempts = [];
                    run.Cases.Add(runCase);
                    caseLookup[(runId, caseId)] = runCase;
                }
            }
        }

        var attemptLookup = new Dictionary<(string RunId, string CaseId, string AttemptId), TestAttempt>();
        using (var cmd = CreateCommand(conn, transaction, "SELECT run_id, case_id, attempt_id, payload_json FROM attempts ORDER BY run_id, case_id, attempt_number;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var runId = reader.GetString(0);
                var caseId = reader.GetString(1);
                var attemptId = reader.GetString(2);
                var attempt = JsonSerializer.Deserialize<TestAttempt>(reader.GetString(3), JsonOptions);
                if (attempt is not null && caseLookup.TryGetValue((runId, caseId), out var runCase))
                {
                    attempt.Artifacts = [];
                    runCase.Attempts.Add(attempt);
                    attemptLookup[(runId, caseId, attemptId)] = attempt;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT run_id, case_id, attempt_id, payload_json FROM artifacts ORDER BY rowid;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var runId = reader.GetString(0);
                var caseId = reader.GetString(1);
                var attemptId = reader.GetString(2);
                var artifact = JsonSerializer.Deserialize<EvidenceArtifact>(reader.GetString(3), JsonOptions);
                if (artifact is not null && attemptLookup.TryGetValue((runId, caseId, attemptId), out var attempt))
                {
                    attempt.Artifacts.Add(artifact);
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT run_id, payload_json FROM run_events ORDER BY run_id, event_order;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var runId = reader.GetString(0);
                var ev = JsonSerializer.Deserialize<RunEvent>(reader.GetString(1), JsonOptions);
                if (ev is not null && state.Runs.TryGetValue(runId, out var run))
                {
                    run.Events.Add(ev);
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT export_id, payload_json FROM exports;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var item = JsonSerializer.Deserialize<ExportRecord>(reader.GetString(1), JsonOptions);
                if (item is not null)
                {
                    state.Exports[reader.GetString(0)] = item;
                }
            }
        }

        using (var cmd = CreateCommand(conn, transaction, "SELECT request_id, operation, payload_hash, response_json, created_at FROM idempotency_records;"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var rec = new IdempotencyRecord
                {
                    RequestId = reader.GetString(0),
                    Operation = reader.GetString(1),
                    PayloadHash = reader.GetString(2),
                    ResponseJson = reader.GetString(3),
                    CreatedAt = DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                };
                state.IdempotencyRecords[rec.RequestId] = rec;
            }
        }

        return state;
    }

    private static void SaveState(SqliteConnection conn, SqliteTransaction tx, CaseSnapStoreState state)
    {
        // Only clear CaseSnap core tables; never touch independent FTS/vector tables owned by other services
        using (var clearCmd = CreateCommand(conn, tx, """
            DELETE FROM artifacts;
            DELETE FROM attempts;
            DELETE FROM run_cases;
            DELETE FROM run_events;
            DELETE FROM runs;
            DELETE FROM sync_jobs;
            DELETE FROM components;
            DELETE FROM pages;
            DELETE FROM projects;
            DELETE FROM exports;
            DELETE FROM idempotency_records;
            """))
        {
            clearCmd.ExecuteNonQuery();
        }

        UpsertMeta(conn, tx, "next_run_number", state.NextRunNumber.ToString(CultureInfo.InvariantCulture));
        UpsertMeta(conn, tx, "next_job_number", state.NextJobNumber.ToString(CultureInfo.InvariantCulture));
        UpsertMeta(conn, tx, "context_version", state.ContextVersion.ToString(CultureInfo.InvariantCulture));

        foreach (var (key, project) in state.Projects)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO projects (project_id, environment, updated_at, payload_json)
                VALUES ($id, $env, $updatedAt, $payload);
                """);
            cmd.Parameters.AddWithValue("$id", key);
            cmd.Parameters.AddWithValue("$env", project.Environment);
            cmd.Parameters.AddWithValue("$updatedAt", project.UpdatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(project, JsonOptions));
            cmd.ExecuteNonQuery();
        }

        foreach (var (key, page) in state.Pages)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO pages (page_key, project_id, environment, page_id, role, url, updated_at, payload_json)
                VALUES ($key, $projectId, $env, $pageId, $role, $url, $updatedAt, $payload);
                """);
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$projectId", page.ProjectId);
            cmd.Parameters.AddWithValue("$env", page.Environment);
            cmd.Parameters.AddWithValue("$pageId", page.PageId);
            cmd.Parameters.AddWithValue("$role", page.Role);
            cmd.Parameters.AddWithValue("$url", page.Url);
            cmd.Parameters.AddWithValue("$updatedAt", page.UpdatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(page, JsonOptions));
            cmd.ExecuteNonQuery();
        }

        foreach (var (key, comp) in state.Components)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO components (component_id, project_id, environment, page_id, role, content_hash, version, is_stale, updated_at, payload_json)
                VALUES ($id, $projectId, $env, $pageId, $role, $hash, $version, $stale, $updatedAt, $payload);
                """);
            cmd.Parameters.AddWithValue("$id", key);
            cmd.Parameters.AddWithValue("$projectId", comp.ProjectId);
            cmd.Parameters.AddWithValue("$env", comp.Environment);
            cmd.Parameters.AddWithValue("$pageId", comp.PageId);
            cmd.Parameters.AddWithValue("$role", comp.Role);
            cmd.Parameters.AddWithValue("$hash", comp.ContentHash);
            cmd.Parameters.AddWithValue("$version", comp.Version);
            cmd.Parameters.AddWithValue("$stale", comp.IsStale ? 1 : 0);
            cmd.Parameters.AddWithValue("$updatedAt", comp.UpdatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(comp, JsonOptions));
            cmd.ExecuteNonQuery();
        }

        foreach (var (key, job) in state.SyncJobs)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO sync_jobs (job_id, project_id, status, created_at, payload_json)
                VALUES ($id, $projectId, $status, $createdAt, $payload);
                """);
            cmd.Parameters.AddWithValue("$id", key);
            cmd.Parameters.AddWithValue("$projectId", job.ProjectId);
            cmd.Parameters.AddWithValue("$status", job.Status);
            cmd.Parameters.AddWithValue("$createdAt", job.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(job, JsonOptions));
            cmd.ExecuteNonQuery();
        }

        foreach (var (runKey, run) in state.Runs)
        {
            var runPayload = SerializeWithoutProperties(run, "cases", "events");
            using (var cmd = CreateCommand(conn, tx, """
                INSERT INTO runs (run_id, project_id, ticket_id, title, environment, status, verdict, seq, plan_locked, evidence_incomplete, created_at, updated_at, payload_json)
                VALUES ($runId, $projectId, $ticketId, $title, $env, $status, $verdict, $seq, $planLocked, $incomplete, $createdAt, $updatedAt, $payload);
                """))
            {
                cmd.Parameters.AddWithValue("$runId", runKey);
                cmd.Parameters.AddWithValue("$projectId", run.ProjectId);
                cmd.Parameters.AddWithValue("$ticketId", run.TicketId);
                cmd.Parameters.AddWithValue("$title", run.Title);
                cmd.Parameters.AddWithValue("$env", run.Environment);
                cmd.Parameters.AddWithValue("$status", run.Status);
                cmd.Parameters.AddWithValue("$verdict", run.Verdict);
                cmd.Parameters.AddWithValue("$seq", run.Seq);
                cmd.Parameters.AddWithValue("$planLocked", run.PlanLocked ? 1 : 0);
                cmd.Parameters.AddWithValue("$incomplete", run.EvidenceIncomplete ? 1 : 0);
                cmd.Parameters.AddWithValue("$createdAt", run.CreatedAt.ToString("O"));
                cmd.Parameters.AddWithValue("$updatedAt", run.UpdatedAt.ToString("O"));
                cmd.Parameters.AddWithValue("$payload", runPayload);
                cmd.ExecuteNonQuery();
            }

            for (var caseIdx = 0; caseIdx < run.Cases.Count; caseIdx++)
            {
                var runCase = run.Cases[caseIdx];
                var casePayload = SerializeWithoutProperties(runCase, "attempts");
                using (var cmd = CreateCommand(conn, tx, """
                    INSERT INTO run_cases (run_id, case_id, sort_order, type, title, status, page_id, role, payload_json)
                    VALUES ($runId, $caseId, $sortOrder, $type, $title, $status, $pageId, $role, $payload);
                    """))
                {
                    cmd.Parameters.AddWithValue("$runId", runKey);
                    cmd.Parameters.AddWithValue("$caseId", runCase.CaseId);
                    cmd.Parameters.AddWithValue("$sortOrder", caseIdx);
                    cmd.Parameters.AddWithValue("$type", runCase.Type);
                    cmd.Parameters.AddWithValue("$title", runCase.Title);
                    cmd.Parameters.AddWithValue("$status", runCase.Status);
                    cmd.Parameters.AddWithValue("$pageId", (object?)runCase.PageId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("$role", runCase.Role);
                    cmd.Parameters.AddWithValue("$payload", casePayload);
                    cmd.ExecuteNonQuery();
                }

                foreach (var attempt in runCase.Attempts)
                {
                    var attemptPayload = SerializeWithoutProperties(attempt, "artifacts");
                    using (var cmd = CreateCommand(conn, tx, """
                        INSERT INTO attempts (run_id, case_id, attempt_id, attempt_number, status, source, is_closed, duration_ms, created_at, payload_json)
                        VALUES ($runId, $caseId, $attemptId, $attemptNumber, $status, $source, $isClosed, $durationMs, $createdAt, $payload);
                        """))
                    {
                        cmd.Parameters.AddWithValue("$runId", runKey);
                        cmd.Parameters.AddWithValue("$caseId", runCase.CaseId);
                        cmd.Parameters.AddWithValue("$attemptId", attempt.AttemptId);
                        cmd.Parameters.AddWithValue("$attemptNumber", attempt.AttemptNumber);
                        cmd.Parameters.AddWithValue("$status", attempt.Status);
                        cmd.Parameters.AddWithValue("$source", attempt.Source);
                        cmd.Parameters.AddWithValue("$isClosed", attempt.IsClosed ? 1 : 0);
                        cmd.Parameters.AddWithValue("$durationMs", attempt.DurationMs);
                        cmd.Parameters.AddWithValue("$createdAt", attempt.CreatedAt.ToString("O"));
                        cmd.Parameters.AddWithValue("$payload", attemptPayload);
                        cmd.ExecuteNonQuery();
                    }

                    foreach (var artifact in attempt.Artifacts)
                    {
                        using var cmd = CreateCommand(conn, tx, """
                            INSERT INTO artifacts (artifact_id, run_id, case_id, attempt_id, kind, file_name, relative_path, size_bytes, sha256, is_sensitive, redacted, is_deleted, created_at, payload_json)
                            VALUES ($artifactId, $runId, $caseId, $attemptId, $kind, $fileName, $relativePath, $sizeBytes, $sha256, $isSensitive, $redacted, $isDeleted, $createdAt, $payload);
                            """);
                        cmd.Parameters.AddWithValue("$artifactId", artifact.ArtifactId);
                        cmd.Parameters.AddWithValue("$runId", runKey);
                        cmd.Parameters.AddWithValue("$caseId", runCase.CaseId);
                        cmd.Parameters.AddWithValue("$attemptId", attempt.AttemptId);
                        cmd.Parameters.AddWithValue("$kind", artifact.Kind);
                        cmd.Parameters.AddWithValue("$fileName", artifact.FileName);
                        cmd.Parameters.AddWithValue("$relativePath", artifact.RelativePath);
                        cmd.Parameters.AddWithValue("$sizeBytes", artifact.SizeBytes);
                        cmd.Parameters.AddWithValue("$sha256", artifact.Sha256);
                        cmd.Parameters.AddWithValue("$isSensitive", artifact.IsSensitive ? 1 : 0);
                        cmd.Parameters.AddWithValue("$redacted", artifact.Redacted ? 1 : 0);
                        cmd.Parameters.AddWithValue("$isDeleted", artifact.IsDeleted ? 1 : 0);
                        cmd.Parameters.AddWithValue("$createdAt", artifact.CreatedAt.ToString("O"));
                        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(artifact, JsonOptions));
                        cmd.ExecuteNonQuery();
                    }
                }
            }

            for (var evIdx = 0; evIdx < run.Events.Count; evIdx++)
            {
                var ev = run.Events[evIdx];
                using var cmd = CreateCommand(conn, tx, """
                    INSERT INTO run_events (run_id, event_order, seq, type, message, case_id, attempt_id, timestamp, payload_json)
                    VALUES ($runId, $eventOrder, $seq, $type, $message, $caseId, $attemptId, $timestamp, $payload);
                    """);
                cmd.Parameters.AddWithValue("$runId", runKey);
                cmd.Parameters.AddWithValue("$eventOrder", evIdx);
                cmd.Parameters.AddWithValue("$seq", ev.Seq);
                cmd.Parameters.AddWithValue("$type", ev.Type);
                cmd.Parameters.AddWithValue("$message", ev.Message);
                cmd.Parameters.AddWithValue("$caseId", (object?)ev.CaseId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$attemptId", (object?)ev.AttemptId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$timestamp", ev.Timestamp.ToString("O"));
                cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(ev, JsonOptions));
                cmd.ExecuteNonQuery();
            }
        }

        foreach (var (key, export) in state.Exports)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO exports (export_id, run_id, ticket_id, format, scope, file_name, relative_path, created_at, payload_json)
                VALUES ($id, $runId, $ticketId, $format, $scope, $fileName, $relativePath, $createdAt, $payload);
                """);
            cmd.Parameters.AddWithValue("$id", key);
            cmd.Parameters.AddWithValue("$runId", export.RunId);
            cmd.Parameters.AddWithValue("$ticketId", export.TicketId);
            cmd.Parameters.AddWithValue("$format", export.Format);
            cmd.Parameters.AddWithValue("$scope", export.Scope);
            cmd.Parameters.AddWithValue("$fileName", export.FileName);
            cmd.Parameters.AddWithValue("$relativePath", export.RelativePath);
            cmd.Parameters.AddWithValue("$createdAt", export.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(export, JsonOptions));
            cmd.ExecuteNonQuery();
        }

        foreach (var (key, record) in state.IdempotencyRecords)
        {
            using var cmd = CreateCommand(conn, tx, """
                INSERT INTO idempotency_records (request_id, operation, payload_hash, response_json, created_at)
                VALUES ($requestId, $operation, $payloadHash, $responseJson, $createdAt);
                """);
            cmd.Parameters.AddWithValue("$requestId", key);
            cmd.Parameters.AddWithValue("$operation", record.Operation);
            cmd.Parameters.AddWithValue("$payloadHash", record.PayloadHash);
            cmd.Parameters.AddWithValue("$responseJson", record.ResponseJson);
            cmd.Parameters.AddWithValue("$createdAt", record.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    private static string SerializeWithoutProperties<T>(T value, params string[] excludedCamelNames)
    {
        var node = JsonSerializer.SerializeToNode(value, JsonOptions)?.AsObject()
            ?? throw new InvalidOperationException($"Failed to serialize {typeof(T).Name}.");

        foreach (var prop in excludedCamelNames)
        {
            node.Remove(prop);
        }

        return node.ToJsonString();
    }

    private static void UpsertMeta(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = CreateCommand(conn, tx, """
            INSERT INTO schema_meta (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    private static void InsertMetaIfMissing(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = CreateCommand(conn, tx, """
            INSERT OR IGNORE INTO schema_meta (key, value) VALUES ($key, $value);
            """);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand CreateCommand(SqliteConnection conn, SqliteTransaction? tx, string sql)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static async Task WriteFileAtomicAsync(string rootDir, string fullPath, byte[] content, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(fullPath)!;
        PathSafety.EnsurePrivateDirectory(directory);
        // Re-verify after directory creation in case an intermediate path became a link
        PathSafety.EnsurePathInsideRoot(rootDir, fullPath);

        var tempPath = PathSafety.EnsurePathInsideRoot(rootDir, $"{fullPath}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await fs.WriteAsync(content, ct);
                await fs.FlushAsync(ct);
                fs.Flush(flushToDisk: true);
            }

            PathSafety.ApplyPrivateFilePermissions(tempPath);
            MoveAtomic(tempPath, fullPath);
            PathSafety.ApplyPrivateFilePermissions(fullPath);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static void WriteFileAtomicSync(string rootDir, string fullPath, byte[] content)
    {
        var directory = Path.GetDirectoryName(fullPath)!;
        PathSafety.EnsurePrivateDirectory(directory);
        PathSafety.EnsurePathInsideRoot(rootDir, fullPath);

        var tempPath = PathSafety.EnsurePathInsideRoot(rootDir, $"{fullPath}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(content, 0, content.Length);
                fs.Flush(flushToDisk: true);
            }

            PathSafety.ApplyPrivateFilePermissions(tempPath);
            MoveAtomic(tempPath, fullPath);
            PathSafety.ApplyPrivateFilePermissions(fullPath);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static void MoveAtomic(string tempPath, string fullPath)
    {
        try
        {
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            // Restricted Windows tokens can deny MoveFileExW(MOVEFILE_REPLACE_EXISTING)
            if (File.Exists(fullPath))
            {
                File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, fullPath, overwrite: false);
            }
        }
    }

    private static void TryDeleteTempFile(string tempPath)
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
            // Best-effort cleanup of temp file on failure.
        }
    }
}
