using System.Text.Json;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public static class ContextEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static IEndpointRouteBuilder MapCaseSnapContext(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/pages", async (HttpRequest httpRequest, JsonElement body, ContextService context) =>
            await ExecuteSafeAsync(async () =>
            {
                var req = body.Deserialize<RegisterPagesRequest>(JsonOptions)
                    ?? throw new DomainValidationException("Invalid register pages payload.");
                var requestId = ExtractRequestId(httpRequest, body);
                var result = await context.RegisterAsync(req, requestId);
                return Results.Ok(result);
            }));

        app.MapPost("/api/pages/sync", async (HttpRequest httpRequest, JsonElement body, ContextService context) =>
            await ExecuteSafeAsync(async () =>
            {
                var req = body.Deserialize<SyncPagesRequest>(JsonOptions)
                    ?? throw new DomainValidationException("Invalid sync pages payload.");
                var requestId = ExtractRequestId(httpRequest, body);
                var environment = TryGetOptionalString(body, "environment");
                var result = await context.SyncAsync(req, requestId, environment);
                return Results.Ok(result);
            }));

        app.MapPost("/api/pages/search", async (JsonElement body, ContextService context) =>
            await ExecuteSafeAsync(async () =>
            {
                var req = body.Deserialize<SearchContextRequest>(JsonOptions)
                    ?? throw new DomainValidationException("Invalid search context payload.");
                var environment = TryGetOptionalString(body, "environment");
                var result = await context.SearchAsync(req, environment);
                return Results.Ok(result);
            }));

        app.MapGet("/api/pages/jobs/{jobId}", async (string jobId, ContextService context) =>
            await ExecuteSafeAsync(async () => Results.Ok(await context.GetJobAsync(jobId))));

        return app;
    }

    private static string? ExtractRequestId(HttpRequest httpRequest, JsonElement body)
    {
        var fromBody = TryGetOptionalString(body, "requestId");
        if (!string.IsNullOrWhiteSpace(fromBody)) return fromBody;
        if (httpRequest.Headers.TryGetValue("X-Request-Id", out var headerVal) &&
            !string.IsNullOrWhiteSpace(headerVal.ToString()))
        {
            return headerVal.ToString().Trim();
        }
        return null;
    }

    private static string? TryGetOptionalString(JsonElement body, string propertyName)
    {
        if (body.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in body.EnumerateObject())
        {
            if (prop.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }
        return null;
    }

    private static async Task<IResult> ExecuteSafeAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (DomainValidationException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
        catch (JsonException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (FormatException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }
}
