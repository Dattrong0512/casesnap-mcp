using System.Diagnostics;

namespace CaseSnap.Packaging.Tests;

internal static class PackagingTestHelpers
{
    public static string RepoRoot { get; } = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CaseSnap.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root containing CaseSnap.sln.");
    }

    public static string RepoPath(params string[] segments) =>
        Path.Combine([RepoRoot, .. segments]);

    public static string CreateIsolatedTempDir(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"casesnap-pkg-test-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    public static void SafeDeleteDir(string path)
    {
        if (!Directory.Exists(path)) return;
        for (var i = 0; i < 3; i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(150);
            }
        }
    }

    public static (int ExitCode, string StdOut, string StdErr) RunProcess(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IDictionary<string, string?>? environment = null,
        int timeoutMs = 180_000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory ?? RepoRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        var nugetCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        if (Directory.Exists(nugetCache))
        {
            psi.Environment["CASESNAP_NUGET_SOURCE"] = nugetCache;
            psi.Environment["NUGET_PACKAGES"] = nugetCache;
        }
        if (environment is not null)
        {
            foreach (var kv in environment)
            {
                if (kv.Value is null) psi.Environment.Remove(kv.Key);
                else psi.Environment[kv.Key] = kv.Value;
            }
        }
        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        var outBuilder = new System.Text.StringBuilder();
        var errBuilder = new System.Text.StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (outBuilder) outBuilder.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errBuilder) errBuilder.AppendLine(e.Data); };
        if (!proc.Start()) throw new InvalidOperationException($"Failed to start {fileName}");
        proc.StandardInput.Close();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        if (!proc.WaitForExit(timeoutMs))
        {
            var pid = proc.Id;
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"Process timed out after {timeoutMs}ms: {fileName} (pid={pid}) STDOUT=[{outBuilder}] STDERR=[{errBuilder}]");
        }
        proc.WaitForExit();
        return (proc.ExitCode, outBuilder.ToString(), errBuilder.ToString());
    }

    public static (int ExitCode, string StdOut, string StdErr) RunPowerShellScript(
        string scriptPath,
        IEnumerable<string> scriptArgs,
        string? workingDirectory = null,
        IDictionary<string, string?>? environment = null,
        int timeoutMs = 180_000)
    {
        var shell = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath };
        args.AddRange(scriptArgs);
        return RunProcess(shell, args, workingDirectory, environment, timeoutMs);
    }
}
