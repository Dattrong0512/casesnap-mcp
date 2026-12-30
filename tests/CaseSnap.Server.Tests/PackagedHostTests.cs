using System.Diagnostics;
using System.Net.Http.Json;
using CaseSnap.Server.Services;
using Xunit;

namespace CaseSnap.Server.Tests;

public sealed class PackagedHostTests
{
    [Fact]
    public async Task AutoStartedHost_ServesTrustedUiFromForeignWorkingDirectory_AndKeepsPairCodePrivate()
    {
        var root = Directory.CreateTempSubdirectory("CaseSnap kiểm tra ").FullName;
        var server = Path.Combine(AppContext.BaseDirectory, "CaseSnap.Server" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        async Task<string> Run(string command)
        {
            var start = new ProcessStartInfo(server, command)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["CaseSnap__DataDirectory"] = root;
            start.Environment["CaseSnap__Port"] = "0";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            start.Environment["Logging__LogLevel__Microsoft.AspNetCore"] = "Information";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(output, errors, process.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(process.ExitCode == 0, await errors);
            return (await output).Trim();
        }

        try
        {
            var fakeWebRoot = Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
            await File.WriteAllTextAsync(Path.Combine(fakeWebRoot.FullName, "index.html"), "untrusted");
            var pair = new Uri(await Run("pair"));
            using var browser = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = pair };
            var html = await browser.GetStringAsync(pair);
            Assert.Contains("<title>CaseSnap", html);
            Assert.Equal(html, await browser.GetStringAsync("/runs/AUTH-123/R001"));
            Assert.NotEmpty(await browser.GetStringAsync("/styles.css"));
            Assert.NotNull(await browser.GetFromJsonAsync<UpdateStatusResponse>("/api/update"));
            var log = Path.Combine(root, "runtime", "host.log");
            if (File.Exists(log)) Assert.DoesNotContain(pair.Query[6..], await File.ReadAllTextAsync(log));
        }
        finally
        {
            await Run("stop");
            Directory.Delete(root, recursive: true);
        }
    }
}
