using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using CaseSnap.Server.Services;
using Microsoft.Extensions.Options;

if (await Launcher.HandleAsync(args))
{
    return;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
Launcher.Configure(builder);

builder.Services.Configure<CaseSnapOptions>(builder.Configuration.GetSection(CaseSnapOptions.SectionName));
builder.Services.AddSingleton<JsonDataStore>();
builder.Services.AddSingleton<BrowserRunner>();
builder.Services.AddSingleton<ReproduceService>();
builder.Services.AddSingleton<ContextService>();
builder.Services.AddSingleton<BrowserQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BrowserQueue>());

var app = builder.Build();

app.UseCaseSnapSecurity();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", (IOptions<CaseSnapOptions> options) =>
    Results.Ok(new
    {
        status = "ok",
        service = "casesnap-mcp",
        version = options.Value.Version
    }));

app.MapGet("/api/runs", async (JsonDataStore store) =>
    Results.Ok(new
    {
        runs = await store.ReadAsync(state => state.Runs.Values
            .OrderByDescending(r => r.CreatedAt)
            .Select(PipelineService.Summary)
            .ToList())
    }));

app.MapPost("/api/runs", async (CreateRunRequest request, JsonDataStore store, HttpRequest http) =>
    await PipelineService.Safe(async () =>
    {
        var baseUrl = $"{http.Scheme}://{http.Host}";
        var created = await PipelineService.Create(request, store, baseUrl);
        return Results.Created($"/api/runs/{created.RunId}", created);
    }));

app.MapGet("/api/runs/{id}/pipeline", async (string id, int? afterSeq, JsonDataStore store) =>
{
    var view = await store.ReadAsync(state => state.Runs.ContainsKey(id) ? PipelineService.Pipeline(state, id, afterSeq) : null);
    return view is null ? Results.NotFound() : Results.Ok(view);
});

app.MapPost("/api/runs/{id}/coverage-preference", async (string id, CoveragePreferenceRequest request, JsonDataStore store) =>
    await PipelineService.Safe(async () => Results.Ok(await store.WriteAsync(state =>
        CoverageService.SetPreference(state, PipelineService.Need(state, id), request.CoveragePreference)))));

app.MapPost("/api/runs/{id}/cases", async (string id, RegisterTestsRequest request, JsonDataStore store) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Tests(id, request, store))));

app.MapPost("/api/runs/{id}/tests", async (string id, RegisterTestsRequest request, JsonDataStore store) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Tests(id, request, store))));

app.MapPost("/api/runs/{id}/browser/run", async (string id, RunBrowserTestRequest request, JsonDataStore store, BrowserQueue queue) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Browser(id, request, store, queue))));

app.MapPost("/api/runs/{id}/unit/result", async (string id, UpdateUnitResultRequest request, JsonDataStore store) =>
    await PipelineService.Safe(async () => Results.Ok(await store.WriteAsync(state => PipelineService.Unit(id, request, state)))));

app.MapPost("/api/runs/{id}/cancel", async (string id, JsonDataStore store, BrowserQueue queue) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Cancel(id, store, queue))));

app.MapPost("/api/runs/{id}/retry", async (string id, RetryRunRequest? request, JsonDataStore store, BrowserQueue queue) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Retry(id, request ?? new RetryRunRequest(), store, queue))));

app.MapPost("/api/runs/{id}/finish", async (string id, FinishRunRequest? request, JsonDataStore store, BrowserQueue queue) =>
    await PipelineService.Safe(async () => Results.Ok(await PipelineService.Finish(id, request, store, queue))));

app.MapCaseSnapContext();
app.MapCaseSnapEvidence();
app.MapReproduce();
app.MapCaseSnapMcp();
app.MapLoginProfiles();
app.MapCaseSnapUpdates();

app.MapFallbackToFile("/runs/{**slug}", "index.html");
app.MapFallbackToFile("/pipeline/{**slug}", "index.html");
app.MapFallbackToFile("/evidence/{**slug}", "index.html");

await Launcher.ReadyAsync(app);
await app.RunAsync();

public partial class Program;
