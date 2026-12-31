using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

internal static class ProjectDirectory
{
    private sealed record SaveProject(string ProjectId, string[] Urls, string? ActiveUrl);
    private sealed record SelectProject(string ProjectId, string? Url);
    internal sealed record Entry(string ProjectId, string[] Urls, string? ActiveUrl);

    public static void Map(WebApplication app)
    {
        const string path = "/api/projects";
        app.MapGet(path, (HttpContext ctx, JsonDataStore store) => handle(ctx, store));
        app.MapPost(path, (HttpContext ctx, SaveProject input, JsonDataStore store) =>
            handle(ctx, store, new SelectProject(input.ProjectId, input.ActiveUrl), input.Urls ?? []));
        app.MapPost(path + "/select", (HttpContext ctx, SelectProject input, JsonDataStore store) =>
            handle(ctx, store, input));
    }

    private static Task<IResult> handle(HttpContext ctx, JsonDataStore store, SelectProject? input = null, string[]? urls = null) =>
        PipelineService.Safe(async () =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.Request.Headers.ContainsKey("Authorization")) { return Results.Unauthorized(); }
            if (input == null) { return Results.Ok(await store.ReadAsync(s => list(s, store.DataRoot))); }

            var id = PathSafety.ValidateSafeId(input.ProjectId, "projectId");
            var selected = input.Url == null ? null : ValidateUrl(input.Url);
            if (urls?.Length > 100) { throw new DomainValidationException("A project supports up to 100 URLs."); }
            var normalized = urls?.Select(ValidateUrl).Distinct().ToList();
            return Results.Ok(await store.WriteAsync(state =>
            {
                if (!state.Projects.TryGetValue(id, out var project))
                {
                    if (normalized == null) { throw new DomainValidationException("Project not found.", 404); }
                    project = new ProjectProfile { ProjectId = id };
                    state.Projects.Add(id, project);
                }
                if (normalized != null)
                {
                    if (LoginProfiles.SavedUrls(store.DataRoot, id).Except(normalized).Any())
                    {
                        throw new DomainValidationException("Remove the saved accounts before removing their URL.", 409);
                    }
                    project.Urls = normalized;
                    project.AllowedOrigins = normalized.Select(u => PipelineService.ValidateSafeOrigin(u, "url")).Distinct().ToList();
                }
                var entry = Describe(project, store.DataRoot);
                if (selected != null && !entry.Urls.Contains(selected))
                {
                    throw new DomainValidationException("Select a configured project URL.");
                }
                project.ActiveUrl = selected ?? entry.ActiveUrl;
                project.Environment = project.ActiveUrl ?? "";
                project.UpdatedAt = DateTimeOffset.UtcNow;
                foreach (var item in state.Projects.Values) { item.IsSelected = item == project; }
                return list(state, store.DataRoot);
            }));
        });

    internal static string ValidateUrl(string url)
    {
        PipelineService.ValidateSafeOrigin(url, "url");
        if (url.Length > 2048 || url.Contains('?') || url.Contains('#'))
        {
            throw new DomainValidationException("Use a project URL without a query or fragment.");
        }
        return LoginProfiles.Normalize(url);
    }

    internal static Entry Describe(ProjectProfile project, string root)
    {
        var configured = project.Urls ?? project.AllowedOrigins
            .Prepend(project.Environment).Where(u => !string.IsNullOrWhiteSpace(u)).Select(LoginProfiles.Normalize).ToList();
        var urls = configured.Concat(LoginProfiles.SavedUrls(root, project.ProjectId)).Distinct().ToArray();
        var activeUrl = urls.FirstOrDefault(u => u == project.ActiveUrl) ?? urls.FirstOrDefault();
        return new Entry(project.ProjectId, urls, activeUrl);
    }

    internal static ProjectProfile? Selected(CaseSnapStoreState state) =>
        state.Projects.Count == 1 ? state.Projects.Values.Single() : state.Projects.Values.FirstOrDefault(p => p.IsSelected);

    private static object list(CaseSnapStoreState state, string root) => new
    {
        activeProjectId = Selected(state)?.ProjectId,
        projects = state.Projects.Values.OrderBy(p => p.ProjectId).Select(p => Describe(p, root)).ToArray()
    };
}
