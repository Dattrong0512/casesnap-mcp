namespace CaseSnap.Server.Options;

public sealed class CaseSnapOptions
{
    public const string SectionName = "CaseSnap";

    internal static string BuildVersion { get; } = typeof(CaseSnapOptions).Assembly.GetName().Version!.ToString(3);

    public static string DefaultDataDirectory => GetDefaultDataDirectory();

    public string DataDirectory { get; set; } = DefaultDataDirectory;
    public int Port { get; set; } = 5278;
    public string BaseUrl { get; set; } = "http://localhost:5278";
    public long MaxArtifactSizeBytes { get; set; } = 5 * 1024 * 1024;
    public string Version { get; set; } = BuildVersion;

    private static string GetDefaultDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }

            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData",
                    "Local");
            }

            return Path.GetFullPath(Path.Combine(localAppData, "casesnap-mcp"));
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrWhiteSpace(home))
            {
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            return Path.GetFullPath(Path.Combine(home, "Library", "Application Support", "casesnap-mcp"));
        }

        var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgDataHome))
        {
            return Path.GetFullPath(Path.Combine(xdgDataHome, "casesnap-mcp"));
        }

        var linuxHome = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(linuxHome))
        {
            linuxHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        return Path.GetFullPath(Path.Combine(linuxHome, ".local", "share", "casesnap-mcp"));
    }
}
