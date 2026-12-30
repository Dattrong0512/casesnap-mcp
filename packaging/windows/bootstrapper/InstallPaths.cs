internal static class InstallPaths
{
    const string Marker = ".casesnap-install";
    const string Signature = "casesnap-mcp/v1";
    const StringComparison Compare = StringComparison.OrdinalIgnoreCase;

    public static void Mark(string directory) => File.WriteAllText(Path.Combine(directory, Marker), Signature);

    public static string ValidateTarget(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Parent is null || dir.FullName.StartsWith(@"\\", StringComparison.Ordinal) ||
            Path.TrimEndingDirectorySeparator(dir.FullName).Equals(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Compare))
            throw new InvalidOperationException("Choose a local application directory, not a drive root or user profile.");
        for (var item = dir; item is not null; item = item.Parent)
            if (item.LinkTarget is not null || (item.Exists && item.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidOperationException($"Refusing linked path: {item.FullName}");
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }

    public static string ValidateInstall(string path, string data, string defaultRoot, bool uninstall)
    {
        var app = ValidateTarget(path);
        data = ValidateTarget(data);
        // The standard per-user layout reserves only the app subdirectory for binaries.
        var standard = data.Equals(defaultRoot, Compare) && app.Equals(Path.Combine(defaultRoot, "app"), Compare);
        if (!standard && (app.Equals(data, Compare) || data.StartsWith(app + @"\", Compare) || app.StartsWith(data + @"\", Compare)))
            throw new InvalidOperationException("Application and data directories must be separate.");

        if (!Directory.Exists(app)) return app;
        var marker = new FileInfo(Path.Combine(app, Marker));
        var server = new FileInfo(Path.Combine(app, "CaseSnap.Server.exe"));
        if (server.LinkTarget is not null || marker.LinkTarget is not null ||
            ((uninstall || Directory.EnumerateFileSystemEntries(app).Any()) &&
             (!marker.Exists || File.ReadAllText(marker.FullName) != Signature)))
            throw new InvalidOperationException($"Directory is not a CaseSnap installation: {app}");
        return app;
    }
}
