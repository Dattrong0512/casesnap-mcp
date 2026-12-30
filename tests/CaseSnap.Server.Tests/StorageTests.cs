using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace CaseSnap.Server.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempDir(string suffix = "")
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "casesnap-storage-tests",
            Guid.NewGuid().ToString("N") + suffix);
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private static JsonDataStore CreateStore(string dataDir, string? contentRoot = null)
    {
        var options = MsOptions.Create(new CaseSnapOptions { DataDirectory = dataDir });
        var env = new TestHostEnvironment(contentRoot ?? dataDir);
        return new JsonDataStore(options, env);
    }

    [Fact]
    public void DefaultDataDirectory_MatchesPlatformConvention_AndConfigOverridesDataRoot()
    {
        var defaultDir = CaseSnapOptions.DefaultDataDirectory;
        Assert.False(string.IsNullOrWhiteSpace(defaultDir));
        Assert.True(Path.IsPathRooted(defaultDir));
        Assert.Equal("casesnap-mcp", Path.GetFileName(defaultDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));

        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                Assert.StartsWith(Path.GetFullPath(localAppData), Path.GetFullPath(defaultDir), StringComparison.OrdinalIgnoreCase);
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.Contains(Path.Combine("Library", "Application Support", "casesnap-mcp"), defaultDir, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith("casesnap-mcp", defaultDir, StringComparison.Ordinal);
        }

        var options = new CaseSnapOptions();
        Assert.Equal(5278, options.Port);

        var tempDir = CreateTempDir();
        var store = CreateStore(tempDir);
        Assert.Equal(Path.GetFullPath(tempDir), store.DataRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(tempDir), "exports"), store.ExportsRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(tempDir), "casesnap-mcp.db"), store.DatabasePath);

        // Verify appsettings.json does not hardcode relative "data" override
        var appSettingsPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CaseSnap.Server", "appsettings.json"));
        if (File.Exists(appSettingsPath))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
            if (doc.RootElement.TryGetProperty("CaseSnap", out var cs) &&
                cs.TryGetProperty("DataDirectory", out var dd))
            {
                Assert.True(string.IsNullOrWhiteSpace(dd.GetString()));
            }
        }
    }

    [Fact]
    public async Task SqlitePersistence_CreatesDatabaseAndReloadsFullStateAcrossInstances()
    {
        var tempDir = CreateTempDir();
        var store1 = CreateStore(tempDir);

        Assert.True(File.Exists(store1.DatabasePath));
        Assert.Equal("casesnap-mcp.db", Path.GetFileName(store1.DatabasePath));

        await store1.WriteAsync(state =>
        {
            state.NextRunNumber = 15;
            state.NextJobNumber = 7;
            state.ContextVersion = 4;

            state.Projects["proj-1"] = new ProjectProfile
            {
                ProjectId = "proj-1",
                Environment = "http://localhost:5173",
                AllowedOrigins = ["http://localhost:5173"]
            };

            state.Pages["proj-1|http://localhost:5173|login|guest"] = new PageDefinition
            {
                Key = "proj-1|http://localhost:5173|login|guest",
                ProjectId = "proj-1",
                Environment = "http://localhost:5173",
                PageId = "login",
                Url = "http://localhost:5173/login",
                Description = "Trang đăng nhập người dùng",
                Role = "guest"
            };

            state.Components["comp-1"] = new DomComponent
            {
                ComponentId = "comp-1",
                ProjectId = "proj-1",
                Environment = "http://localhost:5173",
                PageId = "login",
                Role = "guest",
                Name = "Submit",
                UiRole = "button",
                Locator = "role:button:Sign in",
                ContentHash = "hash-1",
                Version = 2
            };

            state.SyncJobs["J006"] = new SyncJob
            {
                JobId = "J006",
                ProjectId = "proj-1",
                Status = "Completed",
                PageIds = ["login"],
                Added = 1,
                ContextVersion = 4
            };

            var run = new TestRun
            {
                RunId = "R014",
                ProjectId = "proj-1",
                TicketId = "AUTH-123",
                Title = "Kiểm thử khóa tài khoản",
                Environment = "http://localhost:5173",
                Revision = "sha-abc",
                Status = RunStatuses.Running,
                Verdict = RunVerdicts.Pending,
                Seq = 2,
                PlanLocked = true,
                AcceptanceCriteria = [new AcceptanceCriterion { Id = "AC-01", Description = "Khóa sau 5 lần sai" }],
                Events =
                [
                    new RunEvent { Seq = 1, Type = "run.created", Message = "Created" },
                    new RunEvent { Seq = 2, Type = "tests.registered", Message = "Registered" }
                ],
                Cases =
                [
                    new RunCase
                    {
                        CaseId = "U01",
                        Type = "unit",
                        AcIds = ["AC-01"],
                        Title = "Unit lockout",
                        Expected = "Locks on 5th failure",
                        Attempts =
                        [
                            new TestAttempt
                            {
                                AttemptId = "att-u01-1",
                                AttemptNumber = 1,
                                Status = AttemptStatuses.Passed,
                                Summary = "OK",
                                DurationMs = 19,
                                IsClosed = true,
                                Artifacts =
                                [
                                    new EvidenceArtifact
                                    {
                                        ArtifactId = "art-1",
                                        RunId = "R014",
                                        CaseId = "U01",
                                        AttemptId = "att-u01-1",
                                        Kind = "log",
                                        FileName = "unit.log",
                                        ContentType = "text/plain",
                                        RelativePath = "projects/proj-1/runs/R014/unit/U01/1/art-1-unit.log",
                                        SizeBytes = 12,
                                        Sha256 = PathSafety.ComputeSha256Hex("ok"),
                                        Preview = "ok"
                                    }
                                ]
                            }
                        ]
                    }
                ]
            };
            state.Runs[run.RunId] = run;

            state.Exports["exp-1"] = new ExportRecord
            {
                ExportId = "exp-1",
                RunId = "R014",
                TicketId = "AUTH-123",
                Format = "html",
                Scope = "run",
                FileName = "AUTH-123-exp-1.html",
                RelativePath = "exports/AUTH-123-exp-1.html",
                FileCount = 1,
                SizeBytes = 100,
                Sha256 = PathSafety.ComputeSha256Hex("html")
            };

            state.IdempotencyRecords["req-1"] = new IdempotencyRecord
            {
                RequestId = "req-1",
                Operation = "create_run",
                PayloadHash = "abc",
                ResponseJson = "{\"runId\":\"R014\"}"
            };

            return true;
        });

        Assert.False(File.Exists(Path.Combine(tempDir, "state.json")));

        // Verify valid SQLite 3 file format header
        var header = new byte[16];
        using (var fs = new FileStream(store1.DatabasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var read = fs.Read(header, 0, header.Length);
            Assert.Equal(16, read);
        }
        Assert.Equal("SQLite format 3\0", Encoding.ASCII.GetString(header));

        // Reload in a brand-new JsonDataStore instance
        var store2 = CreateStore(tempDir);
        var loaded = await store2.ReadAsync(s => s);

        Assert.Equal(15, loaded.NextRunNumber);
        Assert.Equal(7, loaded.NextJobNumber);
        Assert.Equal(4, loaded.ContextVersion);
        Assert.True(loaded.Projects.ContainsKey("proj-1"));
        Assert.Equal("Trang đăng nhập người dùng", loaded.Pages["proj-1|http://localhost:5173|login|guest"].Description);
        Assert.Equal("role:button:Sign in", loaded.Components["comp-1"].Locator);
        Assert.Equal("Completed", loaded.SyncJobs["J006"].Status);
        Assert.True(loaded.Runs.TryGetValue("R014", out var loadedRun));
        Assert.Equal("Kiểm thử khóa tài khoản", loadedRun!.Title);
        Assert.Equal(2, loadedRun.Events.Count);
        Assert.Single(loadedRun.Cases);
        Assert.Single(loadedRun.Cases[0].Attempts);
        Assert.Single(loadedRun.Cases[0].Attempts[0].Artifacts);
        Assert.Equal("art-1", loadedRun.Cases[0].Attempts[0].Artifacts[0].ArtifactId);
        Assert.True(loaded.Exports.ContainsKey("exp-1"));
        Assert.Equal("{\"runId\":\"R014\"}", loaded.IdempotencyRecords["req-1"].ResponseJson);
    }

    [Fact]
    public async Task SqlitePersistence_PreservesIndependentTablesInSameDatabase()
    {
        var tempDir = CreateTempDir();
        var store = CreateStore(tempDir);

        // Simulate FTS/vector service creating its own independent table in the same DB
        await using (var conn = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS external_vectors (
                    id TEXT PRIMARY KEY,
                    dims INTEGER NOT NULL
                );
                INSERT INTO external_vectors (id, dims) VALUES ('vec-1', 384);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Write via JsonDataStore must not drop or corrupt independent tables
        await store.WriteAsync(state =>
        {
            state.NextRunNumber = 9;
            return true;
        });

        await using (var conn = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT dims FROM external_vectors WHERE id = 'vec-1';";
            var dims = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            Assert.Equal(384, dims);
        }
    }

    [Fact]
    public async Task LegacyStateJson_ImportsIntoSqlite_CreatesPreMigrationBackup_AndDoesNotOverwriteLaterWrites()
    {
        var tempDir = CreateTempDir();
        var legacyJson = """
        {
          "nextRunNumber": 42,
          "nextJobNumber": 5,
          "contextVersion": 3,
          "projects": {
            "legacy-proj": {
              "projectId": "legacy-proj",
              "environment": "http://localhost:5173",
              "allowedOrigins": ["http://localhost:5173"]
            }
          },
          "runs": {
            "R041": {
              "runId": "R041",
              "projectId": "legacy-proj",
              "ticketId": "AUTH-41",
              "title": "Legacy imported run",
              "environment": "http://localhost:5173",
              "status": "Completed",
              "verdict": "Passed",
              "seq": 1,
              "cases": [],
              "events": []
            }
          }
        }
        """;
        var legacyPath = Path.Combine(tempDir, "state.json");
        await File.WriteAllTextAsync(legacyPath, legacyJson, Encoding.UTF8);

        var store1 = CreateStore(tempDir);

        // Pre-migration backup exists
        var backupsDir = Path.Combine(tempDir, "backups");
        Assert.True(Directory.Exists(backupsDir));
        var backupFiles = Directory.GetFiles(backupsDir, "state.json*.bak");
        Assert.NotEmpty(backupFiles);
        Assert.Equal(legacyJson, await File.ReadAllTextAsync(backupFiles[0], Encoding.UTF8));

        // Data was imported into SQLite
        var imported = await store1.ReadAsync(s => (s.NextRunNumber, HasRun: s.Runs.ContainsKey("R041"), Title: s.Runs["R041"].Title));
        Assert.Equal(42, imported.NextRunNumber);
        Assert.True(imported.HasRun);
        Assert.Equal("Legacy imported run", imported.Title);

        // Subsequent write persists across restart without being overwritten by legacy state.json
        await store1.WriteAsync(s =>
        {
            s.NextRunNumber = 43;
            s.Runs["R042"] = new TestRun
            {
                RunId = "R042",
                ProjectId = "legacy-proj",
                TicketId = "AUTH-42",
                Title = "Post-migration run",
                Environment = "http://localhost:5173"
            };
            return true;
        });

        var store2 = CreateStore(tempDir);
        var afterRestart = await store2.ReadAsync(s => (s.NextRunNumber, s.Runs.Count, HasNew: s.Runs.ContainsKey("R042")));
        Assert.Equal(43, afterRestart.NextRunNumber);
        Assert.Equal(2, afterRestart.Count);
        Assert.True(afterRestart.HasNew);
    }

    [Fact]
    public async Task DatabaseMigration_BacksUpExistingDatabaseBeforeSchemaUpgrade()
    {
        var tempDir = CreateTempDir();
        var dbPath = Path.Combine(tempDir, "casesnap-mcp.db");

        // Create an older schema_version = 0 database
        await using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE schema_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO schema_meta (key, value) VALUES ('schema_version', '0');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var store = CreateStore(tempDir);

        var backupsDir = Path.Combine(tempDir, "backups");
        Assert.True(Directory.Exists(backupsDir));
        var dbBackups = Directory.GetFiles(backupsDir, "casesnap-mcp.db*.bak");
        Assert.NotEmpty(dbBackups);

        await store.WriteAsync(s =>
        {
            s.NextRunNumber = 2;
            return true;
        });
        Assert.Equal(2, await store.ReadAsync(s => s.NextRunNumber));
    }

    [Fact]
    public async Task WriteAsync_WhenWriterThrows_LeavesNoPartialMutation()
    {
        var tempDir = CreateTempDir();
        var store = CreateStore(tempDir);

        await store.WriteAsync(state =>
        {
            state.NextRunNumber = 10;
            state.Runs["R001"] = new TestRun
            {
                RunId = "R001",
                ProjectId = "p1",
                TicketId = "T-1",
                Title = "Original Title",
                Environment = "http://localhost:5173"
            };
            return true;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.WriteAsync((Func<CaseSnapStoreState, bool>)(state =>
            {
                state.NextRunNumber = 999;
                state.Runs["R001"].Title = "Corrupted Title";
                state.Runs["R999"] = new TestRun
                {
                    RunId = "R999",
                    ProjectId = "p1",
                    TicketId = "T-999",
                    Title = "Should Not Exist",
                    Environment = "http://localhost:5173"
                };
                throw new InvalidOperationException("Simulated failure mid-write");
            })));

        // Same instance must see clean pre-failure state
        var sameInstance = await store.ReadAsync(s => (s.NextRunNumber, Title: s.Runs["R001"].Title, HasGhost: s.Runs.ContainsKey("R999")));
        Assert.Equal(10, sameInstance.NextRunNumber);
        Assert.Equal("Original Title", sameInstance.Title);
        Assert.False(sameInstance.HasGhost);

        // Fresh instance must also see clean pre-failure state
        var freshStore = CreateStore(tempDir);
        var freshState = await freshStore.ReadAsync(s => (s.NextRunNumber, Title: s.Runs["R001"].Title, HasGhost: s.Runs.ContainsKey("R999")));
        Assert.Equal(10, freshState.NextRunNumber);
        Assert.Equal("Original Title", freshState.Title);
        Assert.False(freshState.HasGhost);
    }

    [Fact]
    public async Task ReadAsync_ReturnsIsolatedImmutableSnapshot()
    {
        var tempDir = CreateTempDir();
        var store = CreateStore(tempDir);

        await store.WriteAsync(state =>
        {
            var run = new TestRun
            {
                RunId = "R001",
                ProjectId = "p1",
                TicketId = "T-1",
                Title = "Immutable Run",
                Environment = "http://localhost:5173",
                Events = [new RunEvent { Seq = 1, Type = "run.created", Message = "Created" }]
            };
            state.Runs[run.RunId] = run;
            return true;
        });

        var firstRead = await store.ReadAsync(s => s.Runs["R001"]);
        firstRead.Title = "Mutated By Caller";
        firstRead.Events.Clear();

        var secondRead = await store.ReadAsync(s => s.Runs["R001"]);
        Assert.False(ReferenceEquals(firstRead, secondRead));
        Assert.Equal("Immutable Run", secondRead.Title);
        Assert.Single(secondRead.Events);
    }

    [Fact]
    public async Task AtomicArtifactAndExportWrites_SupportUnicodePathsAndFileNames_AndLeaveNoTempFiles()
    {
        var tempDir = CreateTempDir(" — dữ liệu tiếng Việt");
        var store = CreateStore(tempDir);

        var payload = Encoding.UTF8.GetBytes("Kết quả kiểm thử: đạt ✓");
        var relArtifact = await store.WriteArtifactFileAtomicAsync(
            "proj-vi",
            "R001",
            "browser",
            "E01",
            1,
            "art-1",
            "báo cáo ảnh chụp.log",
            payload);

        var artifactFullPath = store.ResolveDataFile(relArtifact);
        Assert.True(File.Exists(artifactFullPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(artifactFullPath));

        var exportBytes = Encoding.UTF8.GetBytes("<!doctype html><title>Báo cáo AUTH-123</title>");
        var (relExport, fullExport) = await store.WriteExportFileAtomicAsync("báo cáo AUTH-123.html", exportBytes);
        Assert.True(File.Exists(fullExport));
        Assert.Equal(fullExport, store.ResolveExportFile(relExport));
        Assert.Equal(exportBytes, await File.ReadAllBytesAsync(fullExport));

        // Ensure no leftover .tmp files exist anywhere in data root
        var leftoverTemps = Directory.GetFiles(store.DataRoot, "*.tmp", SearchOption.AllDirectories);
        Assert.Empty(leftoverTemps);
    }

    [Fact]
    public void PathSafety_RejectsTraversalReservedNamesAndSymlinkEscapes()
    {
        Assert.Throws<DomainValidationException>(() => PathSafety.ValidateSafeId("../bad", "projectId"));
        Assert.Throws<DomainValidationException>(() => PathSafety.ValidateSafeId("CON", "projectId"));
        Assert.Throws<DomainValidationException>(() => PathSafety.ValidateSafeFileName("../../etc/passwd"));
        Assert.Throws<DomainValidationException>(() => PathSafety.ValidateSafeFileName("NUL.txt"));
        Assert.Throws<DomainValidationException>(() => PathSafety.ValidateSafeFileName("bad\0name.log"));
        Assert.Equal("báo cáo lỗi.log", PathSafety.ValidateSafeFileName("báo cáo lỗi.log"));

        var dataDir = CreateTempDir("-root");
        var outsideDir = CreateTempDir("-outside");
        var secretFile = Path.Combine(outsideDir, "secret.txt");
        File.WriteAllText(secretFile, "TOP_SECRET");

        var store = CreateStore(dataDir);

        // Reject prefix-collision paths outside root (e.g., <root>-outside/secret.txt)
        Assert.Throws<DomainValidationException>(() =>
            PathSafety.EnsurePathInsideRoot(store.DataRoot, secretFile));
        Assert.Throws<DomainValidationException>(() =>
            PathSafety.EnsurePathInsideRoot(store.DataRoot, store.DataRoot));
        Assert.Throws<DomainValidationException>(() =>
            store.ResolveDataFile("../outside/secret.txt"));
        Assert.Throws<DomainValidationException>(() =>
            store.ResolveExportFile("projects/escape.txt"));

        var linkInsideData = Path.Combine(store.DataRoot, "escape-link");
        var linkInsideExports = Path.Combine(store.ExportsRoot, "escape-export-link");

        // On restricted Windows tokens (e.g. sandbox without reparse privilege), link creation may be denied.
        if (TryCreateDirectoryLink(linkInsideData, outsideDir) &&
            TryCreateDirectoryLink(linkInsideExports, outsideDir))
        {
            Assert.Throws<DomainValidationException>(() =>
                PathSafety.EnsurePathInsideRoot(store.DataRoot, Path.Combine(linkInsideData, "secret.txt")));
            Assert.Throws<DomainValidationException>(() =>
                store.ResolveDataFile("escape-link/secret.txt"));
            Assert.Throws<DomainValidationException>(() =>
                store.ResolveExportFile("exports/escape-export-link/secret.txt"));
        }
        else
        {
            Assert.True(OperatingSystem.IsWindows(), "Unix environments must allow symlink escape test creation.");
        }
    }

    [Fact]
    public async Task PrivatePermissions_AppliedToDataDirectoryAndFiles()
    {
        var tempDir = CreateTempDir();
        var store = CreateStore(tempDir);

        await store.WriteAsync(s =>
        {
            s.NextRunNumber = 3;
            return true;
        });

        var rel = await store.WriteArtifactFileAtomicAsync("p1", "R001", "unit", "U01", 1, "a1", "unit.log", "ok"u8.ToArray());
        var artifactFull = store.ResolveDataFile(rel);

        if (!OperatingSystem.IsWindows())
        {
            var dirMode = File.GetUnixFileMode(store.DataRoot);
            Assert.Equal(UnixFileMode.None, dirMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute));

            var dbMode = File.GetUnixFileMode(store.DatabasePath);
            Assert.Equal(UnixFileMode.None, dbMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute));

            var artMode = File.GetUnixFileMode(artifactFull);
            Assert.Equal(UnixFileMode.None, artMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute));
        }
        else
        {
            Assert.True(Directory.Exists(store.DataRoot));
            Assert.True(File.Exists(store.DatabasePath));
            Assert.True(File.Exists(artifactFull));
        }
    }

    [Fact]
    public void RedactSensitiveText_RedactsJsonPasswordsTokensHeadersUrlsJwtAndPem()
    {
        var jsonInput = """{"username":"alice","password":"SuperSecret!1","accessToken":"at_live_12345","refresh_token":"rt_999","apiKey":"my-api-key-987","clientSecret":"cs_abc"}""";
        var (redactedJson, jsonChanged) = PathSafety.RedactSensitiveText(jsonInput);
        Assert.True(jsonChanged);
        Assert.Contains("\"username\":\"alice\"", redactedJson);
        Assert.DoesNotContain("SuperSecret!1", redactedJson);
        Assert.DoesNotContain("at_live_12345", redactedJson);
        Assert.DoesNotContain("rt_999", redactedJson);
        Assert.DoesNotContain("my-api-key-987", redactedJson);
        Assert.DoesNotContain("cs_abc", redactedJson);
        Assert.Contains("[REDACTED]", redactedJson);

        var mixedInput = """
            Authorization: Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NSJ9.signaturePart123
            Authorization: Basic dXNlcjpwYXNz
            Cookie: sid=secret-session; theme=dark
            password="my secret with spaces"
            https://admin:UrlPass99@example.com/api?access_token=qtok123&page=2
            token=ghp_1234567890abcdef1234567890abcdef1234
            aws=AKIAIOSFODNN7EXAMPLE
            -----BEGIN PRIVATE KEY-----
            MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQ==
            -----END PRIVATE KEY-----
            """;

        var (redactedMixed, mixedChanged) = PathSafety.RedactSensitiveText(mixedInput);
        Assert.True(mixedChanged);
        Assert.DoesNotContain("signaturePart123", redactedMixed);
        Assert.DoesNotContain("dXNlcjpwYXNz", redactedMixed);
        Assert.DoesNotContain("secret-session", redactedMixed);
        Assert.DoesNotContain("my secret with spaces", redactedMixed);
        Assert.DoesNotContain("UrlPass99", redactedMixed);
        Assert.DoesNotContain("qtok123", redactedMixed);
        Assert.Contains("page=2", redactedMixed);
        Assert.DoesNotContain("ghp_1234567890abcdef1234567890abcdef1234", redactedMixed);
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", redactedMixed);
        Assert.DoesNotContain("MIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQ==", redactedMixed);

        var (cleanOut, cleanChanged) = PathSafety.RedactSensitiveText("""{"status":"ok","count":5}""");
        Assert.False(cleanChanged);
        Assert.Equal("""{"status":"ok","count":5}""", cleanOut);
    }

    private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch when (OperatingSystem.IsWindows())
        {
            // Fallback to NTFS junction (does not require elevation on Windows)
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(5000);
            return proc?.ExitCode == 0 && Directory.Exists(linkPath);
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
                    // Remove links first so recursive delete never traverses outside
                    foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
                    {
                        var di = new DirectoryInfo(sub);
                        if (di.LinkTarget is not null)
                        {
                            di.Delete();
                        }
                    }

                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Ignore transient cleanup locks.
            }
        }
    }

    private sealed class TestHostEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "CaseSnap.Server.Tests";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
