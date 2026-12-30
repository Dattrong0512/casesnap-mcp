using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CaseSnap.Server.Services;

public static partial class HostSecurityExtensions
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]{8,128}$", RegexOptions.Compiled)]
    private static partial Regex SafeNonceRegex();

    public static IApplicationBuilder UseCaseSnapSecurity(this IApplicationBuilder app)
    {
        var env = app.ApplicationServices.GetRequiredService<IHostEnvironment>();
        var lifetime = app.ApplicationServices.GetRequiredService<IHostApplicationLifetime>();
        var state = app.ApplicationServices.GetService<HostRuntimeState>()
            ?? new HostRuntimeState(app.ApplicationServices.GetRequiredService<IConfiguration>());

        return app.Use(async (context, next) =>
        {
            // In-memory WebApplicationFactory Testing environment only; real Kestrel always has RemoteIpAddress.
            if (env.IsEnvironment("Testing") && context.Connection.RemoteIpAddress is null)
            {
                await next(context);
                return;
            }

            if (!IsLoopbackRemoteIp(context.Connection.RemoteIpAddress))
            {
                await WriteJsonErrorAsync(context, StatusCodes.Status403Forbidden, "Loopback access only.");
                return;
            }

            if (!IsAllowedLoopbackHost(context.Request.Host, state.BoundPort))
            {
                await WriteJsonErrorAsync(context, StatusCodes.Status403Forbidden, "Invalid Host header.");
                return;
            }

            if (!IsAllowedOrigin(context.Request))
            {
                await WriteJsonErrorAsync(context, StatusCodes.Status403Forbidden, "Origin is not allowed.");
                return;
            }

            var path = context.Request.Path.Value ?? "/";

            if (IsProtectedFetchPath(path) && !IsAllowedSecFetchSite(context.Request))
            {
                await WriteJsonErrorAsync(context, StatusCodes.Status403Forbidden, "Cross-site requests are not allowed.");
                return;
            }

            // Internal loopback host verification & admin endpoints.
            if (path.StartsWith("/internal/host/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleInternalHostEndpointAsync(context, path, state, lifetime);
                return;
            }

            // Public health check (still protected by loopback + Host + Origin).
            if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }

            // One-time browser pairing endpoint.
            if (path.Equals("/pair", StringComparison.OrdinalIgnoreCase))
            {
                await HandlePairEndpointAsync(context, state);
                return;
            }

            // MCP endpoint uses separate Bearer auth (never accepts web cookie or admin token).
            if (path.Equals("/mcp", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase))
            {
                if (!HasValidBearerToken(context.Request, state.McpToken))
                {
                    context.Response.Headers.WWWAuthenticate = "Bearer realm=\"casesnap-mcp\"";
                    await WriteJsonErrorAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized MCP request.");
                    return;
                }

                await next(context);
                return;
            }

            // Browser API routes require persistent web session cookie + mutation guard.
            if (path.Equals("/api", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                var sessionCookie = context.Request.Cookies[HostRuntimeState.SessionCookieName];
                if (!await state.ValidateSessionAsync(sessionCookie, context.RequestAborted))
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = "Authentication required.",
                        repairCommand = "CaseSnap.Server pair",
                        message = "Run `CaseSnap.Server pair` to generate a one-time pairing link and open it in your browser."
                    }, HostRuntimePaths.JsonOptions, context.RequestAborted);
                    return;
                }

                if (IsMutationMethod(context.Request.Method) && !HasValidBrowserMutationGuard(context.Request))
                {
                    await WriteJsonErrorAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "Browser API mutations require Content-Type: application/json or X-CaseSnap: 1.");
                    return;
                }

                await next(context);
                return;
            }

            // Web UI & static files require persistent web session cookie; show helpful re-pair instructions if missing.
            var uiCookie = context.Request.Cookies[HostRuntimeState.SessionCookieName];
            if (!await state.ValidateSessionAsync(uiCookie, context.RequestAborted))
            {
                await WriteUnauthenticatedUiAsync(context, expiredOrInvalidPair: false);
                return;
            }

            await next(context);
        });
    }

    private static async Task HandleInternalHostEndpointAsync(
        HttpContext context,
        string path,
        HostRuntimeState state,
        IHostApplicationLifetime lifetime)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (path.Equals("/internal/host/identity", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsGet(context.Request.Method))
        {
            var nonce = context.Request.Query["nonce"].ToString();
            if (!SafeNonceRegex().IsMatch(nonce))
            {
                await WriteJsonErrorAsync(context, StatusCodes.Status400BadRequest, "Valid nonce is required.");
                return;
            }

            var proof = state.ComputeIdentityProof(nonce);
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new
            {
                service = "casesnap-mcp",
                instanceId = state.InstanceId,
                pid = state.Pid,
                port = state.BoundPort,
                proof
            }, HostRuntimePaths.JsonOptions, context.RequestAborted);
            return;
        }

        if (path.Equals("/internal/host/pair", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsPost(context.Request.Method))
        {
            if (!HasValidBearerToken(context.Request, state.AdminToken))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer realm=\"casesnap-admin\"";
                await WriteJsonErrorAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized host admin request.");
                return;
            }

            var (code, expiresAt) = state.CreatePairingCode();
            var pairUrl = $"{state.BaseUrl}/pair?code={Uri.EscapeDataString(code)}";
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new
            {
                pairUrl,
                expiresAt
            }, HostRuntimePaths.JsonOptions, context.RequestAborted);
            return;
        }

        if (path.Equals("/internal/host/stop", StringComparison.OrdinalIgnoreCase) &&
            HttpMethods.IsPost(context.Request.Method))
        {
            if (!HasValidBearerToken(context.Request, state.AdminToken))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer realm=\"casesnap-admin\"";
                await WriteJsonErrorAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized host admin request.");
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new { stopping = true }, HostRuntimePaths.JsonOptions, context.RequestAborted);
            await context.Response.CompleteAsync();
            _ = Task.Run(() => lifetime.StopApplication());
            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }

    private static async Task HandlePairEndpointAsync(HttpContext context, HostRuntimeState state)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.XContentTypeOptions = "nosniff";

        if (!HttpMethods.IsGet(context.Request.Method))
        {
            await WriteJsonErrorAsync(context, StatusCodes.Status405MethodNotAllowed, "Use GET to redeem a pairing link.");
            return;
        }

        var code = context.Request.Query["code"].ToString();
        if (!state.TryConsumePairingCode(code))
        {
            await WriteUnauthenticatedUiAsync(context, expiredOrInvalidPair: true);
            return;
        }

        var (sessionToken, expiresAt) = await state.IssueSessionAsync(context.RequestAborted);
        context.Response.Cookies.Append(
            HostRuntimeState.SessionCookieName,
            sessionToken,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
                Path = "/",
                IsEssential = true,
                Expires = expiresAt
            });

        var nextTarget = ResolveSafeLocalRedirect(context.Request.Query["next"].ToString());
        context.Response.StatusCode = StatusCodes.Status303SeeOther;
        context.Response.Headers.Location = nextTarget;
    }

    private static string ResolveSafeLocalRedirect(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return "/";
        }

        var trimmed = candidate.Trim();
        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//", StringComparison.Ordinal) ||
            trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            return "/";
        }

        return trimmed;
    }

    private static bool IsLoopbackRemoteIp(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return IPAddress.IsLoopback(normalized);
    }

    private static bool IsAllowedLoopbackHost(HostString host, int boundPort)
    {
        if (!host.HasValue || string.IsNullOrWhiteSpace(host.Host))
        {
            return false;
        }

        if (!IsLoopbackHostName(host.Host))
        {
            return false;
        }

        if (boundPort > 0 && host.Port is { } reqPort && reqPort != boundPort)
        {
            return false;
        }

        return true;
    }

    private static bool IsLoopbackHostName(string hostName) =>
        hostName.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
        hostName.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        hostName.Equals("::1", StringComparison.OrdinalIgnoreCase) ||
        hostName.Equals("[::1]", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedOrigin(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Origin", out var originValues) || originValues.Count == 0)
        {
            return true;
        }

        var rawOrigin = originValues.ToString().Trim();
        if (string.IsNullOrEmpty(rawOrigin) || rawOrigin.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(rawOrigin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        if (!string.Equals(originUri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IsLoopbackHostName(originUri.Host))
        {
            return false;
        }

        var expectedPort = request.Host.Port ?? (request.IsHttps ? 443 : 80);
        return originUri.Port == expectedPort;
    }

    private static bool IsProtectedFetchPath(string path) =>
        path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/internal", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedSecFetchSite(HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Sec-Fetch-Site", out var values) || values.Count == 0)
        {
            return true;
        }

        var site = values.ToString().Trim();
        return site.Equals("same-origin", StringComparison.OrdinalIgnoreCase) ||
               site.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasValidBearerToken(HttpRequest request, string expectedToken)
    {
        if (!request.Headers.TryGetValue("Authorization", out var headerValues) || headerValues.Count == 0)
        {
            return false;
        }

        if (!AuthenticationHeaderValue.TryParse(headerValues.ToString(), out var parsed))
        {
            return false;
        }

        return parsed.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) &&
               HostCrypto.FixedTimeEquals(parsed.Parameter, expectedToken);
    }

    private static bool IsMutationMethod(string method) =>
        !HttpMethods.IsGet(method) &&
        !HttpMethods.IsHead(method) &&
        !HttpMethods.IsOptions(method);

    private static bool HasValidBrowserMutationGuard(HttpRequest request)
    {
        if (request.Headers.TryGetValue("X-CaseSnap", out var customHeader) &&
            string.Equals(customHeader.ToString().Trim(), "1", StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.ContentType) &&
            MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType) &&
            string.Equals(mediaType.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static async Task WriteJsonErrorAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(new { error = message }, HostRuntimePaths.JsonOptions, context.RequestAborted);
    }

    private static async Task WriteUnauthenticatedUiAsync(HttpContext context, bool expiredOrInvalidPair)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;

        var accept = context.Request.Headers.Accept.ToString();
        if (accept.Contains("application/json", StringComparison.OrdinalIgnoreCase) &&
            !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            await context.Response.WriteAsJsonAsync(new
            {
                error = expiredOrInvalidPair ? "Pairing link is invalid or already used." : "Browser pairing required.",
                repairCommand = "CaseSnap.Server pair",
                message = "Run `CaseSnap.Server pair` to generate a new one-time pairing URL and open it in this browser."
            }, HostRuntimePaths.JsonOptions, context.RequestAborted);
            return;
        }

        var heading = expiredOrInvalidPair
            ? "Pairing link expired or already used"
            : "Pair this browser to open CaseSnap";
        var detail = expiredOrInvalidPair
            ? "Pairing links are single-use and expire after 5 minutes. Generate a fresh link below."
            : "CaseSnap runs locally on loopback and requires a paired browser session cookie to view runs and evidence.";

        var html = $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>CaseSnap · Browser Pairing Required</title>
  <style>
    body { font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; background: #0f172a; color: #e2e8f0; margin: 0; padding: 32px; }
    main { max-width: 640px; margin: 48px auto; background: #1e293b; border: 1px solid #334155; border-radius: 12px; padding: 28px; }
    h1 { margin: 0 0 12px; font-size: 1.4rem; color: #f8fafc; }
    p { line-height: 1.6; color: #cbd5e1; }
    pre { background: #020617; border: 1px solid #334155; border-radius: 8px; padding: 12px 14px; overflow-x: auto; color: #38bdf8; }
    ol { padding-left: 20px; line-height: 1.8; color: #e2e8f0; }
    .note { font-size: 0.9rem; color: #94a3b8; margin-top: 16px; }
  </style>
</head>
<body>
  <main>
    <h1>{{heading}}</h1>
    <p>{{detail}}</p>
    <ol>
      <li>Run the launcher pairing command on this machine:</li>
    </ol>
    <pre>CaseSnap.Server pair</pre>
    <p>Or, if installed via the CLI shim:</p>
    <pre>casesnap-mcp pair</pre>
    <ol start="2">
      <li>Open the generated one-time <code>http://127.0.0.1:.../pair?code=...</code> URL in this browser.</li>
      <li>A persistent local session cookie will be saved so old run links keep working across restarts.</li>
    </ol>
    <p class="note">Long-lived tokens are never placed in URLs, chat messages, or MCP tool output.</p>
  </main>
</body>
</html>
""";

        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(html, context.RequestAborted);
    }
}
