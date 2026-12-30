using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CaseSnap.Server.Services;

public static class ClientStatus
{
    public const string NotInstalled = "NotInstalled";
    public const string Detected = "Detected";
    public const string Registered = "Registered";
    public const string Connected = "Connected";
    public const string Pending = "Pending";
    public const string Conflict = "Conflict";
    public const string Skipped = "Skipped";
    public const string Removed = "Removed";
    public const string Failed = "Failed";
}

public sealed record ClientDetectionResult(
    string Id,
    string DisplayName,
    bool IsInstalled,
    bool CanRegister,
    string Status,
    string? ExecutablePath,
    string? ConfigPath,
    bool IsCaseSnapManaged,
    bool HasConflict,
    string Detail);

public sealed record ClientRegistrationResult(
    string Id,
    string DisplayName,
    string Status,
    string? ConfigPath,
    string? BackupPath,
    string Message);

internal static class SetupClients
{
    public static readonly IReadOnlyList<string> AllClientIds =
        ["claude", "codex", "gemini", "cursor", "vscode", "agy"];

    public static List<ClientDetectionResult> DetectAll(SetupRuntime runtime, string serverName) =>
    [
        DetectClaude(runtime, serverName),
        DetectCodex(runtime, serverName),
        DetectGemini(runtime, serverName),
        DetectCursor(runtime, serverName),
        DetectVsCode(runtime, serverName),
        DetectAgy(runtime, serverName)
    ];

    private static ClientDetectionResult DetectClaude(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("claude");
        var cfg = Path.Combine(runtime.HomeDirectory, ".claude.json");
        var installed = cli is not null || File.Exists(cfg) || Directory.Exists(Path.Combine(runtime.HomeDirectory, ".claude"));
        return BuildJsonDetection("claude", "Claude Code", installed, cli is not null || File.Exists(cfg), cli, cfg, "mcpServers", serverName, runtime.BinaryPath);
    }

    private static ClientDetectionResult DetectCodex(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("codex");
        var codexHome = runtime.GetEnv("CODEX_HOME");
        var cfg = Path.Combine(string.IsNullOrWhiteSpace(codexHome)
            ? Path.Combine(runtime.HomeDirectory, ".codex")
            : Path.GetFullPath(codexHome), "config.toml");
        var installed = cli is not null || File.Exists(cfg);
        var (managed, conflict, detail) = InspectTomlEntry(cfg, serverName, runtime.BinaryPath);
        var status = !installed ? ClientStatus.NotInstalled
            : conflict ? ClientStatus.Conflict
            : managed ? ClientStatus.Registered
            : ClientStatus.Detected;
        return new ClientDetectionResult("codex", "Codex CLI", installed, cli is not null, status, cli, cfg, managed, conflict,
            !installed ? "Not installed." : detail ?? (cli is not null ? $"CLI at {cli}" : "Config found; codex CLI not on PATH."));
    }

    private static ClientDetectionResult DetectGemini(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("gemini");
        var cfg = Path.Combine(runtime.HomeDirectory, ".gemini", "settings.json");
        var installed = cli is not null || File.Exists(cfg);
        return BuildJsonDetection("gemini", "Gemini CLI", installed, cli is not null || File.Exists(cfg), cli, cfg, "mcpServers", serverName, runtime.BinaryPath);
    }

    private static ClientDetectionResult DetectCursor(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("cursor");
        var cursorDir = Path.Combine(runtime.HomeDirectory, ".cursor");
        var cfg = Path.Combine(cursorDir, "mcp.json");
        var appInstalled = cli is not null || Directory.Exists(cursorDir) || File.Exists(cfg) ||
            (runtime.Platform == OSPlatform.OSX && Directory.Exists("/Applications/Cursor.app")) ||
            (runtime.Platform == OSPlatform.Windows && Directory.Exists(Path.Combine(runtime.GetEnv("LOCALAPPDATA") ?? "", "Programs", "cursor")));
        return BuildJsonDetection("cursor", "Cursor", appInstalled, appInstalled, cli, cfg, "mcpServers", serverName, runtime.BinaryPath);
    }

    private static ClientDetectionResult DetectVsCode(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("code");
        var userDir = ResolveVsCodeUserDir(runtime);
        var cfg = Path.Combine(userDir, "mcp.json");
        var installed = cli is not null || Directory.Exists(userDir) || File.Exists(cfg);
        return BuildJsonDetection("vscode", "VS Code", installed, installed, cli, cfg, "servers", serverName, runtime.BinaryPath);
    }

    private static ClientDetectionResult DetectAgy(SetupRuntime runtime, string serverName)
    {
        var cli = runtime.FindOnPath("agy");
        var cliCfg = Path.Combine(runtime.HomeDirectory, ".gemini", "antigravity-cli", "mcp_config.json");
        var sharedCfg = Path.Combine(runtime.HomeDirectory, ".gemini", "config", "mcp_config.json");
        var appCfg = Path.Combine(runtime.HomeDirectory, ".gemini", "antigravity", "mcp_config.json");
        var cfg = File.Exists(cliCfg) ? cliCfg : File.Exists(sharedCfg) ? sharedCfg : appCfg;
        var installed = cli is not null || File.Exists(cliCfg) || File.Exists(sharedCfg) || File.Exists(appCfg) ||
            Directory.Exists(Path.Combine(runtime.HomeDirectory, ".gemini", "antigravity-cli"));
        return BuildJsonDetection("agy", "Antigravity (agy)", installed, cli is not null, cli, cfg, "mcpServers", serverName, runtime.BinaryPath);
    }

    private static string ResolveVsCodeUserDir(SetupRuntime runtime)
    {
        if (runtime.Platform == OSPlatform.Windows)
        {
            var appData = runtime.GetEnv("APPDATA") ?? Path.Combine(runtime.HomeDirectory, "AppData", "Roaming");
            return Path.Combine(appData, "Code", "User");
        }
        if (runtime.Platform == OSPlatform.OSX)
        {
            return Path.Combine(runtime.HomeDirectory, "Library", "Application Support", "Code", "User");
        }
        var xdg = runtime.GetEnv("XDG_CONFIG_HOME") ?? Path.Combine(runtime.HomeDirectory, ".config");
        return Path.Combine(xdg, "Code", "User");
    }

    private static ClientDetectionResult BuildJsonDetection(
        string id,
        string displayName,
        bool installed,
        bool canRegister,
        string? cli,
        string cfgPath,
        string sectionKey,
        string serverName,
        string binaryPath)
    {
        if (!installed)
        {
            return new ClientDetectionResult(id, displayName, false, false, ClientStatus.NotInstalled, cli, cfgPath, false, false, "Not installed.");
        }

        var (managed, conflict, corrupt, detail) = InspectJsonEntry(cfgPath, sectionKey, serverName, binaryPath);
        if (corrupt)
        {
            return new ClientDetectionResult(id, displayName, true, false, ClientStatus.Failed, cli, cfgPath, false, false, $"Config JSON is malformed: {detail}");
        }

        var status = conflict ? ClientStatus.Conflict : managed ? ClientStatus.Registered : ClientStatus.Detected;
        var info = detail ?? (cli is not null ? $"Detected ({cli})" : $"Detected ({cfgPath})");
        return new ClientDetectionResult(id, displayName, true, canRegister && !conflict, status, cli, cfgPath, managed, conflict, info);
    }

    public static async Task<ClientRegistrationResult> RegisterClientAsync(
        ClientDetectionResult detection,
        string serverName,
        string binaryPath,
        string dataRoot,
        SetupStdioSmokeResult smoke,
        SetupRuntime runtime,
        CancellationToken ct)
    {
        if (!detection.IsInstalled)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.NotInstalled, detection.ConfigPath, null, "Client is not installed.");
        }

        if (detection.HasConflict)
        {
            return new ClientRegistrationResult(
                detection.Id,
                detection.DisplayName,
                ClientStatus.Conflict,
                detection.ConfigPath,
                null,
                $"Existing '{serverName}' entry points to another server. Skipped without overwriting; re-run with --name <alias>.");
        }

        if (detection.Status == ClientStatus.Failed)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, detection.ConfigPath, null, detection.Detail);
        }

        string? backupPath = null;
        if (detection.ConfigPath is not null && File.Exists(detection.ConfigPath))
        {
            backupPath = CreateBackup(detection.Id, detection.ConfigPath, dataRoot);
        }

        return detection.Id switch
        {
            "claude" => await RegisterViaCliAsync(detection, "claude", ["mcp", "add", "--scope", "user", serverName, "--", binaryPath, "stdio"], backupPath, smoke, runtime, ct),
            "codex" => await RegisterViaCliAsync(detection, "codex", ["mcp", "add", serverName, "--", binaryPath, "stdio"], backupPath, smoke, runtime, ct),
            "gemini" => await RegisterViaCliAsync(detection, "gemini", ["mcp", "add", "--scope", "user", serverName, binaryPath, "stdio"], backupPath, smoke, runtime, ct),
            "agy" => await RegisterViaCliAsync(detection, "agy", ["mcp", "add", serverName, binaryPath, "stdio"], backupPath, smoke, runtime, ct),
            "cursor" => await RegisterViaJsonMergeAsync(detection, "mcpServers", serverName, binaryPath, includeStdioType: false, backupPath, smoke, ct),
            "vscode" => await RegisterVsCodeAsync(detection, serverName, binaryPath, backupPath, smoke, runtime, ct),
            _ => new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, detection.ConfigPath, backupPath, $"Unsupported client '{detection.Id}'.")
        };
    }

    private static async Task<ClientRegistrationResult> RegisterViaCliAsync(
        ClientDetectionResult detection,
        string cliName,
        string[] args,
        string? backupPath,
        SetupStdioSmokeResult smoke,
        SetupRuntime runtime,
        CancellationToken ct)
    {
        if (detection.ExecutablePath is null)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, detection.ConfigPath, backupPath, $"'{cliName}' CLI not found on PATH.");
        }

        var res = await runtime.RunProcessAsync(cliName, args, ct);
        if (res.ExitCode != 0)
        {
            var err = string.IsNullOrWhiteSpace(res.StdErr) ? res.StdOut.Trim() : res.StdErr.Trim();
            if (err.Contains("already exists", StringComparison.OrdinalIgnoreCase) && detection.IsCaseSnapManaged)
            {
                var removeArgs = GetCliRemoveArgs(detection.Id, GetServerNameFromAddArgs(detection.Id, args));
                if (removeArgs.Length > 0)
                {
                    await runtime.RunProcessAsync(cliName, removeArgs, ct);
                    var retry = await runtime.RunProcessAsync(cliName, args, ct);
                    if (retry.ExitCode == 0)
                    {
                        return new ClientRegistrationResult(
                            detection.Id,
                            detection.DisplayName,
                            smoke.Succeeded ? ClientStatus.Registered : ClientStatus.Pending,
                            detection.ConfigPath,
                            backupPath,
                            smoke.Succeeded ? "Repaired registration and verified via stdio handshake." : "Repaired registration; launcher smoke pending.");
                    }
                }

                return new ClientRegistrationResult(
                    detection.Id,
                    detection.DisplayName,
                    smoke.Succeeded ? ClientStatus.Registered : ClientStatus.Pending,
                    detection.ConfigPath,
                    backupPath,
                    "Already registered for CaseSnap MCP.");
            }

            return new ClientRegistrationResult(
                detection.Id,
                detection.DisplayName,
                ClientStatus.Failed,
                detection.ConfigPath,
                backupPath,
                $"'{cliName}' exited with code {res.ExitCode}: {err}");
        }

        return new ClientRegistrationResult(
            detection.Id,
            detection.DisplayName,
            smoke.Succeeded ? ClientStatus.Registered : ClientStatus.Pending,
            detection.ConfigPath,
            backupPath,
            smoke.Succeeded ? "Registered and verified via stdio handshake." : "Registered; launcher smoke check pending.");
    }

    private static async Task<ClientRegistrationResult> RegisterVsCodeAsync(
        ClientDetectionResult detection,
        string serverName,
        string binaryPath,
        string? backupPath,
        SetupStdioSmokeResult smoke,
        SetupRuntime runtime,
        CancellationToken ct)
    {
        if (detection.ExecutablePath is not null)
        {
            var help = await runtime.RunProcessAsync("code", ["--help"], ct);
            if (help.ExitCode == 0 && help.StdOut.Contains("--add-mcp", StringComparison.OrdinalIgnoreCase))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    name = serverName,
                    type = "stdio",
                    command = binaryPath,
                    args = new[] { "stdio" }
                });
                var add = await runtime.RunProcessAsync("code", ["--add-mcp", payload], ct);
                if (add.ExitCode == 0)
                {
                    return new ClientRegistrationResult(
                        detection.Id,
                        detection.DisplayName,
                        smoke.Succeeded ? ClientStatus.Registered : ClientStatus.Pending,
                        detection.ConfigPath,
                        backupPath,
                        "Registered via 'code --add-mcp' and verified launcher.");
                }
            }
        }

        return await RegisterViaJsonMergeAsync(detection, "servers", serverName, binaryPath, includeStdioType: true, backupPath, smoke, ct);
    }

    private static async Task<ClientRegistrationResult> RegisterViaJsonMergeAsync(
        ClientDetectionResult detection,
        string sectionKey,
        string serverName,
        string binaryPath,
        bool includeStdioType,
        string? backupPath,
        SetupStdioSmokeResult smoke,
        CancellationToken ct)
    {
        var cfgPath = detection.ConfigPath!;
        JsonObject root;

        if (File.Exists(cfgPath))
        {
            try
            {
                var existing = await File.ReadAllTextAsync(cfgPath, ct);
                var parsed = JsonNode.Parse(existing);
                if (parsed is not JsonObject obj)
                {
                    return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, cfgPath, backupPath, "Config root must be a JSON object.");
                }
                root = obj;
            }
            catch (JsonException ex)
            {
                return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, cfgPath, backupPath, $"Malformed JSON (not modified): {ex.Message}");
            }
        }
        else
        {
            root = new JsonObject();
        }

        var servers = root[sectionKey] as JsonObject;
        if (servers is null)
        {
            if (root[sectionKey] is not null)
            {
                return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Failed, cfgPath, backupPath, $"'{sectionKey}' is not a JSON object.");
            }
            servers = new JsonObject();
            root[sectionKey] = servers;
        }

        if (servers[serverName] is JsonObject existingEntry && !IsEntryManagedByCaseSnap(existingEntry, binaryPath))
        {
            return new ClientRegistrationResult(
                detection.Id,
                detection.DisplayName,
                ClientStatus.Conflict,
                cfgPath,
                backupPath,
                $"Existing '{serverName}' entry belongs to another tool; left untouched.");
        }

        var entry = new JsonObject();
        if (includeStdioType)
        {
            entry["type"] = "stdio";
        }
        entry["command"] = binaryPath;
        entry["args"] = new JsonArray("stdio");
        servers[serverName] = entry;

        await WriteJsonAtomicAsync(cfgPath, root, ct);
        return new ClientRegistrationResult(
            detection.Id,
            detection.DisplayName,
            smoke.Succeeded ? ClientStatus.Registered : ClientStatus.Pending,
            cfgPath,
            backupPath,
            smoke.Succeeded ? "Merged entry safely and verified launcher." : "Merged entry; reload host to complete.");
    }

    public static async Task<ClientRegistrationResult> UninstallClientAsync(
        ClientDetectionResult detection,
        string serverName,
        string binaryPath,
        string dataRoot,
        SetupRuntime runtime,
        CancellationToken ct)
    {
        if (detection.HasConflict)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, detection.ConfigPath, null, $"Entry '{serverName}' was modified by user; preserved.");
        }

        if (!detection.IsCaseSnapManaged)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, detection.ConfigPath, null, "Nothing to remove.");
        }

        string? backupPath = null;
        if (detection.ConfigPath is not null && File.Exists(detection.ConfigPath))
        {
            backupPath = CreateBackup(detection.Id, detection.ConfigPath, dataRoot);
        }

        if (detection.Id is "cursor" or "vscode")
        {
            var sectionKey = detection.Id == "vscode" ? "servers" : "mcpServers";
            return await RemoveJsonEntryIfManagedAsync(detection, sectionKey, serverName, binaryPath, backupPath, ct);
        }

        if (detection.ExecutablePath is null)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, detection.ConfigPath, backupPath, "CLI unavailable; skipped.");
        }

        var removeArgs = GetCliRemoveArgs(detection.Id, serverName);
        if (removeArgs.Length == 0)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, detection.ConfigPath, backupPath, "Skipped.");
        }

        var res = await runtime.RunProcessAsync(detection.Id, removeArgs, ct);
        return res.ExitCode == 0
            ? new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Removed, detection.ConfigPath, backupPath, "Removed CaseSnap MCP entry.")
            : new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, detection.ConfigPath, backupPath, "No managed entry removed.");
    }

    private static async Task<ClientRegistrationResult> RemoveJsonEntryIfManagedAsync(
        ClientDetectionResult detection,
        string sectionKey,
        string serverName,
        string binaryPath,
        string? backupPath,
        CancellationToken ct)
    {
        var cfgPath = detection.ConfigPath;
        if (cfgPath is null || !File.Exists(cfgPath))
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, cfgPath, backupPath, "Config not present.");
        }

        JsonObject root;
        try
        {
            if (JsonNode.Parse(await File.ReadAllTextAsync(cfgPath, ct)) is not JsonObject obj)
            {
                return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, cfgPath, backupPath, "Config root is not a JSON object; untouched.");
            }
            root = obj;
        }
        catch
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, cfgPath, backupPath, "Config JSON malformed; untouched.");
        }

        if (root[sectionKey] is not JsonObject servers || servers[serverName] is not JsonObject entry)
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, cfgPath, backupPath, "No CaseSnap entry present.");
        }

        if (!IsEntryManagedByCaseSnap(entry, binaryPath))
        {
            return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Skipped, cfgPath, backupPath, "Entry points to another server; preserved.");
        }

        servers.Remove(serverName);
        await WriteJsonAtomicAsync(cfgPath, root, ct);
        return new ClientRegistrationResult(detection.Id, detection.DisplayName, ClientStatus.Removed, cfgPath, backupPath, "Removed CaseSnap entry.");
    }

    private static (bool Managed, bool Conflict, bool Corrupt, string? Detail) InspectJsonEntry(
        string cfgPath,
        string sectionKey,
        string serverName,
        string binaryPath)
    {
        if (!File.Exists(cfgPath)) return (false, false, false, null);

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(cfgPath));
            if (node is not JsonObject root)
            {
                return (false, false, true, "Root element is not an object.");
            }

            if (root[sectionKey] is JsonObject servers && servers[serverName] is JsonObject entry)
            {
                if (IsEntryManagedByCaseSnap(entry, binaryPath))
                {
                    return (true, false, false, $"Registered in {cfgPath}");
                }

                var cmd = entry["command"]?.GetValue<string>() ?? "<unknown>";
                return (false, true, false, $"Name conflict: '{serverName}' currently points to '{cmd}'.");
            }

            return (false, false, false, null);
        }
        catch (JsonException ex)
        {
            return (false, false, true, ex.Message);
        }
    }

    private static (bool Managed, bool Conflict, string? Detail) InspectTomlEntry(string cfgPath, string serverName, string binaryPath)
    {
        if (!File.Exists(cfgPath)) return (false, false, null);

        var lines = File.ReadAllLines(cfgPath);
        var bareHeader = $"[mcp_servers.{serverName}]";
        var quotedHeader = $"[mcp_servers.\"{serverName}\"]";
        var inSection = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inSection = string.Equals(line, bareHeader, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(line, quotedHeader, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (inSection && line.StartsWith("command", StringComparison.OrdinalIgnoreCase))
            {
                if (IsCaseSnapCommand(line, binaryPath))
                {
                    return (true, false, $"Registered in {cfgPath}");
                }
                return (false, true, $"Name conflict in {cfgPath} for '{serverName}'.");
            }
        }

        return (false, false, null);
    }

    private static string[] GetCliRemoveArgs(string clientId, string serverName) => clientId switch
    {
        "claude" => ["mcp", "remove", "--scope", "user", serverName],
        "codex" => ["mcp", "remove", serverName],
        "gemini" => ["mcp", "remove", "--scope", "user", serverName],
        "agy" => ["mcp", "remove", serverName],
        _ => []
    };

    private static string GetServerNameFromAddArgs(string clientId, string[] args) => clientId switch
    {
        "claude" or "gemini" when args.Length > 4 => args[4],
        "codex" or "agy" when args.Length > 2 => args[2],
        _ => Setup.DefaultServerName
    };

    private static bool IsEntryManagedByCaseSnap(JsonObject entry, string binaryPath)
    {
        var cmd = entry["command"]?.GetValue<string>();
        return !string.IsNullOrWhiteSpace(cmd) && IsCaseSnapCommand(cmd, binaryPath);
    }

    private static bool IsCaseSnapCommand(string command, string binaryPath)
    {
        var value = command;
        var equals = value.IndexOf('=');
        if (equals >= 0) value = value[(equals + 1)..];
        value = value.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            var normalizedCmd = Path.GetFullPath(value);
            var normalizedBin = Path.GetFullPath(binaryPath);
            return string.Equals(normalizedCmd, normalizedBin, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string CreateBackup(string clientId, string configPath, string dataRoot)
    {
        var backupDir = Path.Combine(dataRoot, "backups");
        Directory.CreateDirectory(backupDir);
        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
        var fileName = Path.GetFileName(configPath);
        var dest = Path.Combine(backupDir, $"{clientId}-{stamp}-{fileName}.bak");
        File.Copy(configPath, dest, overwrite: true);
        return dest;
    }

    private static Task WriteJsonAtomicAsync(string path, JsonObject root, CancellationToken ct) =>
        Setup.WriteTextAtomicAsync(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
}
