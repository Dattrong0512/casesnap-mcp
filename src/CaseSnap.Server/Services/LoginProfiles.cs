using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CaseSnap.Server.Services;

public sealed record LoginAccount(string Name, string? Role, string Username, string Password, string Note)
{
    public override string ToString() => "LoginAccount [private]";
}

public static class LoginProfiles
{
    private static readonly object Gate = new();
    private sealed record Profile(string Id, string Url, string Name, string? Role, string Username, string? Secret, string Note, bool Active);
    private sealed record Input(string ProjectId, string Url, string? Id = null, string? Name = null,
        string? Role = null, string? Username = null, string? Password = null, string? Note = null)
    {
        public override string ToString() => "Login profile [private]";
    }

    public static void MapLoginProfiles(this WebApplication app)
    {
        const string path = "/api/profiles";
        app.MapGet(path, (HttpContext ctx, string projectId, string url, JsonDataStore store) =>
            Handle(ctx, store, new Input(projectId, url), "list"));
        app.MapPost(path, (HttpContext ctx, Input input, JsonDataStore store) => Handle(ctx, store, input, "save"));
        app.MapPost(path + "/select", (HttpContext ctx, Input input, JsonDataStore store) => Handle(ctx, store, input, "select"));
        app.MapPost(path + "/delete", (HttpContext ctx, Input input, JsonDataStore store) => Handle(ctx, store, input, "delete"));
    }

    private static Task<IResult> Handle(HttpContext ctx, JsonDataStore store, Input input, string action) =>
        PipelineService.Safe(async () =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Headers.ContainsKey("Authorization")) return Results.Unauthorized();
            var project = PathSafety.ValidateSafeId(input.ProjectId, "projectId");
            var origin = PipelineService.ValidateSafeOrigin(input.Url, "url");
            var profile = await store.ReadAsync(s => s.Projects.GetValueOrDefault(project));
            if (profile == null) return Results.NotFound();
            if (!profile.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
                return Results.StatusCode(403);
            var url = Normalize(input.Url);
            lock (Gate)
            {
                var file = FilePath(store.DataRoot, project);
                var rows = Load(file);
                if (action != "list")
                {
                    var existing = rows.Find(p => p.Id == input.Id && p.Url == url);
                    if (existing == null && (action != "save" || !string.IsNullOrEmpty(input.Id)))
                        return Results.NotFound();
                    if (action == "delete") rows.Remove(existing!);
                    else
                    {
                        var id = existing?.Id ?? Guid.NewGuid().ToString("N");
                        if (action == "save")
                        {
                            if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Username) ||
                                input.Name.Length > 120 || input.Username.Length > 256 || input.Password?.Length > 4096 ||
                                input.Role?.Length > 128 || input.Note?.Length > 4000)
                                return Results.BadRequest(new { error = "Enter an account name and username within the allowed length." });
                            var secret = existing?.Secret;
                            if (!string.IsNullOrEmpty(input.Password))
                                secret = Protector(store.DataRoot, project, url, id).Protect(input.Password);
                            var row = new Profile(id, url, input.Name.Trim(), input.Role?.Trim(), input.Username.Trim(),
                                secret, input.Note?.Trim() ?? "", true);
                            if (existing == null) rows.Add(row);
                            else rows[rows.IndexOf(existing)] = row;
                        }
                        for (int i = 0; i < rows.Count; i++)
                            if (rows[i].Url == url) rows[i] = rows[i] with { Active = rows[i].Id == id };
                    }
                    PathSafety.EnsurePrivateDirectory(Path.GetDirectoryName(file)!);
                    var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(tmp, JsonSerializer.Serialize(rows));
                        File.Move(tmp, file, true);
                    }
                    finally { File.Delete(tmp); }
                }
                var matching = rows.Where(p => p.Url == url).ToArray();
                return Results.Ok(new
                {
                    activeId = matching.FirstOrDefault(p => p.Active)?.Id,
                    profiles = matching.Select(p => new { p.Id, p.Url, p.Name, p.Role, p.Username, p.Note, hasPassword = p.Secret != null })
                });
            }
        });

    private static string Normalize(string url) => new Uri(url.Trim()).GetLeftPart(UriPartial.Path).TrimEnd('/');

    private static string FilePath(string root, string project) =>
        Path.Combine(root, "login-profiles", PathSafety.ComputeSha256Hex(project.ToUpperInvariant()) + ".json");

    private static List<Profile> Load(string file) =>
        File.Exists(file) ? JsonSerializer.Deserialize<List<Profile>>(File.ReadAllText(file)) ?? [] : [];

    private static IDataProtector Protector(string root, string project, string url, string id)
    {
        if (!OperatingSystem.IsWindows())
            throw new DomainValidationException("Saving passwords requires Windows DPAPI.", 501);
        var keys = Path.Combine(root, "login-keys");
        PathSafety.EnsurePrivateDirectory(keys);
        var provider = DataProtectionProvider.Create(new DirectoryInfo(keys), builder =>
        {
            if (OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
            else throw new PlatformNotSupportedException();
        });
        return provider.CreateProtector("CaseSnap.login.v1", project.ToUpperInvariant(), url, id);
    }

    public static LoginAccount? Resolve(string dataDirectory, string projectId, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(projectId)) return null;
        var target = Normalize(url);
        lock (Gate)
        {
            var row = Load(FilePath(dataDirectory, projectId))
                .Where(p => p.Active && (target == p.Url || target.StartsWith(p.Url + "/", StringComparison.Ordinal)))
                .MaxBy(p => p.Url.Length);
            if (row == null) return null;
            try
            {
                var password = row.Secret == null ? "" :
                    Protector(dataDirectory, projectId, row.Url, row.Id).Unprotect(row.Secret);
                return new LoginAccount(row.Name, row.Role, row.Username, password, row.Note);
            }
            catch (CryptographicException) { return null; }
        }
    }
}
