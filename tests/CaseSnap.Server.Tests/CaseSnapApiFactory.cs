using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CaseSnap.Server.Tests;

public sealed class CaseSnapApiFactory : WebApplicationFactory<Program>
{
    public string DataDirectory { get; }

    public CaseSnapApiFactory(string? existingDataDirectory = null)
    {
        DataDirectory = existingDataDirectory ?? Path.Combine(
            Path.GetTempPath(),
            "casesnap-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaseSnap:DataDirectory"] = DataDirectory,
                ["CaseSnap:BaseUrl"] = "http://localhost:5278",
                ["CaseSnap:MaxArtifactSizeBytes"] = "65536"
            });
        });
    }

    public void CleanupDirectory()
    {
        try
        {
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup file locks.
        }
    }
}
