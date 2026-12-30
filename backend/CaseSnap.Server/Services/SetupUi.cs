using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CaseSnap.Server.Services;

internal static class SetupUi
{
    private sealed record ApplyRequest(List<string>? Clients, bool Autostart = true, bool SkipModel = false, string? ServerName = null);
    private sealed record RetryRequest(string ClientId, string? ServerName = null);

    public static async Task<int> RunTerminalInteractiveAsync(
        SetupCliOptions opts,
        SetupRuntime runtime,
        string dataRoot,
        CancellationToken ct)
    {
        var existingState = await Setup.LoadStateAsync(dataRoot, ct);
        var detections = SetupClients.DetectAll(runtime, opts.ServerName);

        runtime.Output.WriteLine("=== CaseSnap MCP · Install & Connect ===");
        runtime.Output.WriteLine($"Platform  : {runtime.Platform} ({runtime.Architecture})");
        runtime.Output.WriteLine($"Binary    : {runtime.BinaryPath}");
        runtime.Output.WriteLine($"Data root : {dataRoot}");
        runtime.Output.WriteLine();
        runtime.Output.WriteLine("Detected AI clients:");
        foreach (var d in detections)
        {
            var mark = d.IsInstalled ? "[x]" : "[ ]";
            runtime.Output.WriteLine($"  {mark} {d.Id,-8} {d.DisplayName,-18} ({d.Status}) {d.Detail}");
        }

        var defaultClients = detections.Where(d => d.IsInstalled).Select(d => d.Id).ToList();
        var defaultHint = defaultClients.Count > 0 ? string.Join(",", defaultClients) : "none";
        runtime.Output.Write($"Clients to connect (comma-separated, 'all', or 'none') [{defaultHint}]: ");
        var clientInput = runtime.Input.ReadLine()?.Trim();
        List<string> selectedClients;
        if (string.IsNullOrEmpty(clientInput))
        {
            selectedClients = defaultClients;
        }
        else if (clientInput.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            selectedClients = [];
        }
        else if (clientInput.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            selectedClients = detections.Where(d => d.IsInstalled).Select(d => d.Id).ToList();
        }
        else
        {
            selectedClients = clientInput
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var defaultAutostart = existingState?.AutostartEnabled ?? true;
        runtime.Output.Write($"Start casesnap-mcp at sign-in? [{(defaultAutostart ? "Y/n" : "y/N")}]: ");
        var autostartInput = runtime.Input.ReadLine()?.Trim();
        var enableAutostart = string.IsNullOrEmpty(autostartInput)
            ? defaultAutostart
            : autostartInput.StartsWith("y", StringComparison.OrdinalIgnoreCase);

        runtime.Output.Write("Install local semantic model (multilingual-e5-small)? [Y/n]: ");
        var modelInput = runtime.Input.ReadLine()?.Trim();
        var skipModel = !string.IsNullOrEmpty(modelInput) && modelInput.StartsWith("n", StringComparison.OrdinalIgnoreCase);

        runtime.Output.Write("Proceed with Install & Connect? [Y/n]: ");
        var confirm = runtime.Input.ReadLine()?.Trim();
        if (!string.IsNullOrEmpty(confirm) && confirm.StartsWith("n", StringComparison.OrdinalIgnoreCase))
        {
            runtime.Output.WriteLine("Setup cancelled.");
            return 0;
        }

        var result = await Setup.ExecuteWorkflowAsync(
            opts.Command,
            opts.ServerName,
            dataRoot,
            selectedClients,
            enableAutostart,
            skipModel,
            noOpen: true,
            runtime,
            ct);

        Setup.PrintSummary(runtime.Output, result);
        return result.ExitCode;
    }

    public static async Task<int> RunDesktopWebSetupAsync(
        SetupCliOptions opts,
        SetupRuntime runtime,
        string dataRoot,
        CancellationToken ct)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var doneTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        SetupExecutionResult? lastResult = null;
        var currentServerName = opts.ServerName;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        await using var app = builder.Build();

        bool IsAuthorized(HttpRequest req)
        {
            var provided = req.Query["token"].ToString();
            if (string.IsNullOrEmpty(provided)) return false;
            var a = Encoding.UTF8.GetBytes(provided);
            var b = Encoding.UTF8.GetBytes(token);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        app.MapGet("/", (HttpRequest req) =>
        {
            if (!IsAuthorized(req)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Content(RenderHtml(opts.Command, token), "text/html; charset=utf-8");
        });

        app.MapGet("/api/state", async (HttpRequest req) =>
        {
            if (!IsAuthorized(req)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var saved = await Setup.LoadStateAsync(dataRoot, ct);
            var clients = SetupClients.DetectAll(runtime, currentServerName);
            return Results.Json(new
            {
                command = opts.Command,
                platform = runtime.Platform.ToString(),
                architecture = runtime.Architecture.ToString(),
                binaryPath = Path.GetFullPath(runtime.BinaryPath),
                dataDirectory = dataRoot,
                serverName = currentServerName,
                autostartDefault = saved?.AutostartEnabled ?? true,
                samplePrompt = Setup.SamplePrompt,
                clients
            }, Setup.JsonOptions);
        });

        app.MapPost("/api/apply", async (HttpRequest req) =>
        {
            if (!IsAuthorized(req)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var body = await JsonSerializer.DeserializeAsync<ApplyRequest>(req.Body, Setup.JsonOptions, ct)
                ?? new ApplyRequest([]);
            if (!string.IsNullOrWhiteSpace(body.ServerName))
            {
                currentServerName = PathSafety.ValidateSafeId(body.ServerName, "serverName");
            }

            lastResult = await Setup.ExecuteWorkflowAsync(
                opts.Command,
                currentServerName,
                dataRoot,
                body.Clients ?? [],
                body.Autostart,
                body.SkipModel,
                noOpen: true,
                runtime,
                ct);

            return Results.Json(lastResult, Setup.JsonOptions);
        });

        app.MapPost("/api/retry", async (HttpRequest req) =>
        {
            if (!IsAuthorized(req)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var body = await JsonSerializer.DeserializeAsync<RetryRequest>(req.Body, Setup.JsonOptions, ct);
            if (body is null || string.IsNullOrWhiteSpace(body.ClientId))
            {
                return Results.BadRequest(new { error = "clientId is required." });
            }
            var serverName = string.IsNullOrWhiteSpace(body.ServerName)
                ? currentServerName
                : PathSafety.ValidateSafeId(body.ServerName, "serverName");

            var detection = SetupClients.DetectAll(runtime, serverName)
                .FirstOrDefault(c => c.Id.Equals(body.ClientId, StringComparison.OrdinalIgnoreCase));
            if (detection is null)
            {
                return Results.NotFound(new { error = $"Unknown client '{body.ClientId}'." });
            }

            var smoke = lastResult?.StdioSmoke ?? await runtime.RunStdioSmokeAsync(Path.GetFullPath(runtime.BinaryPath), dataRoot, ct);
            var retry = await SetupClients.RegisterClientAsync(detection, serverName, Path.GetFullPath(runtime.BinaryPath), dataRoot, smoke, runtime, ct);
            return Results.Json(retry, Setup.JsonOptions);
        });

        app.MapPost("/api/done", (HttpRequest req) =>
        {
            if (!IsAuthorized(req)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            doneTcs.TrySetResult(lastResult?.ExitCode ?? 0);
            return Results.Ok(new { closed = true });
        });

        await app.StartAsync(ct);

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        var baseUrl = addresses?.Addresses.FirstOrDefault() ?? "http://127.0.0.1:0";
        var setupUrl = $"{baseUrl}/?token={token}";

        runtime.Output.WriteLine($"CaseSnap MCP Setup UI running at: {setupUrl}");
        runtime.OpenBrowser(setupUrl);

        using var reg = ct.Register(() => doneTcs.TrySetCanceled(ct));
        var exitCode = await doneTcs.Task;
        await app.StopAsync(CancellationToken.None);
        return exitCode;
    }

    private static string RenderHtml(string command, string token)
    {
        var heading = command == "repair" ? "Repair &amp; Connect" : "Install &amp; Connect";
        return $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8" />
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <title>CaseSnap MCP — {{heading}}</title>
        <style>
          :root { color-scheme: light dark; font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif; }
          body { max-width: 720px; margin: 32px auto; padding: 0 20px; line-height: 1.5; }
          h1 { margin: 0 0 6px; font-size: 1.6rem; }
          .muted { opacity: 0.75; font-size: 0.92rem; }
          .card { border: 1px solid rgba(128,128,128,.3); border-radius: 12px; padding: 16px 18px; margin: 16px 0; }
          .row { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 8px 0; border-bottom: 1px solid rgba(128,128,128,.16); }
          .row:last-child { border-bottom: 0; }
          .badge { font-size: 0.8rem; padding: 2px 8px; border-radius: 999px; border: 1px solid currentColor; }
          button { cursor: pointer; padding: 10px 16px; border-radius: 8px; border: 0; font-weight: 600; background: #2563eb; color: #fff; }
          button.secondary { background: transparent; color: inherit; border: 1px solid rgba(128,128,128,.4); }
          button:disabled { opacity: 0.5; cursor: not-allowed; }
          pre { padding: 12px; border-radius: 8px; background: rgba(128,128,128,.12); white-space: pre-wrap; }
        </style>
        </head>
        <body>
          <h1>CaseSnap MCP · {{heading}}</h1>
          <div id="env" class="muted">Detecting environment...</div>

          <div class="card">
            <strong>AI Clients</strong>
            <div id="clients"></div>
          </div>

          <div class="card">
            <label style="display:block;margin-bottom:8px;">
              <input id="autostart" type="checkbox" checked /> Start casesnap-mcp at sign-in
            </label>
            <label style="display:block;">
              <input id="installModel" type="checkbox" checked /> Download local semantic model (multilingual-e5-small)
            </label>
          </div>

          <div style="display:flex;gap:10px;">
            <button id="applyBtn">{{heading}}</button>
            <button id="doneBtn" class="secondary">Close Setup</button>
          </div>

          <div id="results" class="card" style="display:none;"></div>
          <button id="retryBtn" class="secondary" style="display:none;">Retry failed client</button>

          <script>
            const token = "{{token}}";
            const api = (path, opts) => fetch(`${path}?token=${encodeURIComponent(token)}`, opts);

            async function load() {
              const s = await (await api("/api/state")).json();
              document.getElementById("env").textContent = `${s.platform} (${s.architecture}) · ${s.dataDirectory}`;
              document.getElementById("autostart").checked = !!s.autostartDefault;
              const container = document.getElementById("clients");
              while (container.firstChild) container.removeChild(container.firstChild);
              for (const c of s.clients) {
                const row = document.createElement("div");
                row.className = "row";
                const label = document.createElement("label");
                const input = document.createElement("input");
                input.type = "checkbox";
                input.dataset.client = c.id;
                input.checked = !!c.isInstalled;
                input.disabled = !c.isInstalled;
                label.append(input, " ");
                const name = document.createElement("strong");
                name.textContent = c.displayName;
                label.append(name);
                const badge = document.createElement("span");
                badge.className = "badge";
                badge.textContent = c.status;
                row.append(label, badge);
                container.appendChild(row);
              }
            }

            document.getElementById("applyBtn").addEventListener("click", async () => {
              const btn = document.getElementById("applyBtn");
              btn.disabled = true;
              const selected = [...document.querySelectorAll("input[data-client]:checked")].map(x => x.dataset.client);
              const resp = await api("/api/apply", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({
                  clients: selected,
                  autostart: document.getElementById("autostart").checked,
                  skipModel: !document.getElementById("installModel").checked
                })
              });
              const r = await resp.json();
              const failed = r.clients.find(c => c.status === "Failed" || c.status === "Conflict");
              const retry = document.getElementById("retryBtn");
              retry.style.display = failed ? "inline-block" : "none";
              retry.dataset.client = failed?.id || "";
              const box = document.getElementById("results");
              box.style.display = "block";
              while (box.firstChild) box.removeChild(box.firstChild);
              const heading = document.createElement("strong");
              heading.textContent = `Status: ${r.exitCode === 0 ? "Ready" : "Completed with warnings"}`;
              const health = document.createElement("div");
              health.className = "muted";
              health.textContent = `Autostart: ${r.autostart.status} · Chromium: ${r.chromium.status} · Model: ${r.model.status} · MCP Smoke: ${r.stdioSmoke.succeeded ? "OK" : r.stdioSmoke.error}`;
              box.append(heading, health);
              for (const c of r.clients) {
                const row = document.createElement("div");
                row.className = "row";
                const message = document.createElement("span");
                const clientName = document.createElement("strong");
                clientName.textContent = c.displayName;
                message.append(clientName, ` — ${c.message}`);
                const badge = document.createElement("span");
                badge.className = "badge";
                badge.textContent = c.status;
                row.append(message, badge);
                box.appendChild(row);
              }
              if (r.pairUrl) {
                const p = document.createElement("p");
                const link = document.createElement("a");
                link.href = r.pairUrl;
                link.target = "_blank";
                link.rel = "noopener noreferrer";
                link.textContent = "Open Pipeline & Evidence";
                p.appendChild(link);
                box.appendChild(p);
              }
              const prompt = document.createElement("pre");
              prompt.textContent = "Sử dụng casesnap-mcp để test ticket AUTH-123 trên localhost:5173, tạo test case và thu thập evidence.";
              box.appendChild(prompt);
              btn.disabled = false;
            });

            document.getElementById("retryBtn").addEventListener("click", async (event) => {
              const clientId = event.currentTarget.dataset.client;
              if (!clientId) return;
              event.currentTarget.disabled = true;
              const response = await api("/api/retry", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({ clientId })
              });
              const result = await response.json();
              event.currentTarget.textContent = result.status === "Registered" ? "Client connected" : `Retry: ${result.message || result.detail || "failed"}`;
              event.currentTarget.disabled = false;
            });

            document.getElementById("doneBtn").addEventListener("click", async () => {
              await api("/api/done", { method: "POST" });
              while (document.body.firstChild) document.body.removeChild(document.body.firstChild);
              const done = document.createElement("h2");
              done.textContent = "Setup complete. You can close this tab.";
              document.body.appendChild(done);
            });

            load();
          </script>
        </body>
        </html>
        """;
    }
}
