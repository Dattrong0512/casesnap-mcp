using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CaseSnap.Server.Services;

public sealed record LoginAccount(string Name, string? Role, string Username, string Password, string Note)
{
    public string Id { get; init; } = "";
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
        ProjectDirectory.Map(app);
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

    internal static string Normalize(string url) => new Uri(url.Trim()).GetLeftPart(UriPartial.Path).TrimEnd('/');

    internal static string[] SavedUrls(string root, string project)
    {
        lock (Gate)
        {
            return Load(FilePath(root, project)).Select(p => p.Url).Distinct().ToArray();
        }
    }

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

    internal static string? Scope(string target, IEnumerable<string> urls) =>
        urls.Where(u => target == u || target.StartsWith(u + "/", StringComparison.Ordinal)).MaxBy(u => u.Length);

    internal static object Describe(string root, ProjectDirectory.Entry entry, string? url, string? role = null)
    {
        var scope = url == null ? null : Scope(Normalize(url), entry.Urls);
        Profile[] rows;
        lock (Gate)
        {
            rows = Load(FilePath(root, entry.ProjectId)).Where(p => p.Url == scope &&
                (role == null || role.Equals(p.Role, StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        var accounts = rows.Select(row =>
        {
            var account = unlock(root, entry.ProjectId, row);
            var ready = !string.IsNullOrEmpty(account?.Password);
            string? clean(string? value)
            {
                if (value == null) { return null; }
                value = value.Replace(row.Username, "[redacted]", StringComparison.Ordinal);
                if (ready) { value = value.Replace(account!.Password, "[redacted]", StringComparison.Ordinal); }
                return McpEndpoints.SanitizeText(value, root, 128);
            }
            return new
            {
                name = clean(row.Name), role = clean(row.Role), selected = row.Active, ready,
                usernameRef = ready ? $"account.{row.Id}.username" : null,
                passwordRef = ready ? $"account.{row.Id}.password" : null
            };
        }).ToArray();
        var missing = !accounts.Any(a => a.ready);
        return new
        {
            url = scope, accounts, credentialsMissing = missing,
            message = missing
                ? "Tell the user this project, URL or role has no usable credentials. Ask them to add an account in CaseSnap before login. Never ask for passwords in chat."
                : "Use the matching role's usernameRef and passwordRef as fill secretRef values. If ambiguous, confirm the account with the user."
        };
    }

    public static LoginAccount? Resolve(string dataDirectory, string projectId, string url, string? accountId = null, IEnumerable<string>? urls = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || string.IsNullOrWhiteSpace(projectId)) return null;
        var target = Normalize(url);
        lock (Gate)
        {
            var rows = Load(FilePath(dataDirectory, projectId));
            var scope = Scope(target, rows.Select(p => p.Url).Concat(urls ?? []));
            var row = rows.Find(p => p.Url == scope && (accountId == null ? p.Active : p.Id == accountId));
            return row == null ? null : unlock(dataDirectory, projectId, row);
        }
    }

    private static LoginAccount? unlock(string root, string project, Profile row)
    {
        try
        {
            if (row.Secret != null && !OperatingSystem.IsWindows()) { return null; }
            var password = row.Secret == null ? "" : Protector(root, project, row.Url, row.Id).Unprotect(row.Secret);
            return new LoginAccount(row.Name, row.Role, row.Username, password, row.Note) { Id = row.Id };
        }
        catch (CryptographicException) { return null; }
    }
}
