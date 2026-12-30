using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaseSnap.Server.Models;
using CaseSnap.Server.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CaseSnap.Server.Services;

public sealed class UpdateActivityTracker : IUpdateActivityProbe
{
    private readonly JsonDataStore _store;
    private int _activeOperations;

    public UpdateActivityTracker(JsonDataStore store)
    {
        _store = store;
    }

    public IDisposable BeginActivity()
    {
        Interlocked.Increment(ref _activeOperations);
        return new ActivityLease(this);
    }

    public async Task<bool> IsBusyAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _activeOperations) > 0)
        {
            return true;
        }

        return await _store.ReadAsync(
            state => state.Runs.Values.Any(r =>
                string.Equals(r.Status, RunStatuses.Planning, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(r.Status, RunStatuses.Running, StringComparison.OrdinalIgnoreCase)),
            ct);
    }

    private sealed class ActivityLease(UpdateActivityTracker owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner._activeOperations);
            }
        }
    }
}

public sealed class LocalWebSessionAuthValidator : IUpdateLocalAuthValidator
{
    public const string SessionCookieName = "casesnap_session";
    private readonly string _dataRoot;
    private readonly UpdateOptions _options;
    private readonly IConfiguration? _configuration;

    public LocalWebSessionAuthValidator(string dataRoot, UpdateOptions options, IConfiguration? configuration)
    {
        _dataRoot = dataRoot;
        _options = options;
        _configuration = configuration;
    }

    public async Task<LocalAuthResult> ValidateAsync(
        HttpContext context,
        bool requireAuthenticatedSession,
        CancellationToken ct)
    {
        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp is not null && !IsLoopback(remoteIp))
        {
            return new LocalAuthResult(LocalAuthOutcome.Forbidden, "Updates are restricted to loopback local requests.");
        }

        if (!IsLoopbackHost(context.Request.Host.Host))
        {
            return new LocalAuthResult(LocalAuthOutcome.Forbidden, "Invalid non-loopback Host header.");
        }

        if (HasForbiddenOriginOrReferer(context.Request))
        {
            return new LocalAuthResult(LocalAuthOutcome.Forbidden, "Cross-origin update requests are forbidden.");
        }

        if (IsEmbeddedOrAgentCaller(context.Request))
        {
            return new LocalAuthResult(
                LocalAuthOutcome.Forbidden,
                "Software updates require explicit confirmation in the local web UI, not from MCP agents or embedded views.");
        }

        if (!requireAuthenticatedSession)
        {
            return new LocalAuthResult(LocalAuthOutcome.Allowed);
        }

        if (await HasValidLocalWebSessionAsync(context, ct))
        {
            return new LocalAuthResult(LocalAuthOutcome.Allowed);
        }

        return new LocalAuthResult(
            LocalAuthOutcome.Unauthorized,
            "Authenticated local web session is required to apply or cancel updates.");
    }

    private async Task<bool> HasValidLocalWebSessionAsync(HttpContext context, CancellationToken ct)
    {
        var identity = context.User?.Identity;
        if (identity?.IsAuthenticated == true &&
            !(identity.AuthenticationType ?? string.Empty).Contains("mcp", StringComparison.OrdinalIgnoreCase) &&
            !(identity.AuthenticationType ?? string.Empty).Contains("agent", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var token = context.Request.Cookies[SessionCookieName];
        if (string.IsNullOrWhiteSpace(token))
        {
            token = context.Request.Headers["X-CaseSnap-Session"].ToString();
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var configuredToken = !string.IsNullOrWhiteSpace(_options.SessionToken)
            ? _options.SessionToken
            : _configuration?["CaseSnap:WebSessionToken"];

        if (!string.IsNullOrWhiteSpace(configuredToken) && FixedTimeEquals(token, configuredToken))
        {
            return true;
        }

        // Validate against persisted host web sessions in {DataRoot}/runtime/sessions.json
        var sessionsPath = Path.Combine(_dataRoot, "runtime", "sessions.json");
        if (!File.Exists(sessionsPath))
        {
            return false;
        }

        try
        {
            await using var stream = File.OpenRead(sessionsPath);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var tokenHash = PathSafety.ComputeSha256Hex(token);
            var now = _options.Clock();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (!entry.TryGetProperty("tokenHash", out var hashProp))
                {
                    continue;
                }

                var storedHash = hashProp.GetString();
                if (!FixedTimeEquals(tokenHash, storedHash))
                {
                    continue;
                }

                if (entry.TryGetProperty("expiresAt", out var expProp) &&
                    expProp.TryGetDateTimeOffset(out var expiresAt) &&
                    expiresAt <= now)
                {
                    continue;
                }

                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static bool IsLoopback(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return IPAddress.IsLoopback(ip);
    }

    private static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim().Trim('[', ']');
        return trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasForbiddenOriginOrReferer(HttpRequest request)
    {
        var secFetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (!string.IsNullOrWhiteSpace(secFetchSite) &&
            !secFetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase) &&
            !secFetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri) || !IsLoopbackHost(originUri.Host))
            {
                return true;
            }
        }

        var referer = request.Headers.Referer.ToString();
        if (!string.IsNullOrWhiteSpace(referer))
        {
            if (!Uri.TryCreate(referer, UriKind.Absolute, out var refUri) || !IsLoopbackHost(refUri.Host))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEmbeddedOrAgentCaller(HttpRequest request)
    {
        if (request.Headers.ContainsKey("X-CaseSnap-Mcp-Token"))
        {
            return true;
        }

        var embedded = request.Headers["X-CaseSnap-Embedded"].ToString();
        if (embedded.Equals("true", StringComparison.OrdinalIgnoreCase) || embedded == "1")
        {
            return true;
        }

        var source = request.Headers["X-CaseSnap-Source"].ToString();
        if (source.Contains("mcp", StringComparison.OrdinalIgnoreCase) ||
            source.Contains("agent", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var auth = request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool FixedTimeEquals(string? left, string? right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return false;
        }

        var l = Encoding.UTF8.GetBytes(left);
        var r = Encoding.UTF8.GetBytes(right);
        return l.Length == r.Length && CryptographicOperations.FixedTimeEquals(l, r);
    }
}

public sealed class UpdateService : IDisposable
{
    private static readonly JsonSerializerOptions StateJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly JsonDataStore _store;
    private readonly UpdateOptions _options;
    private readonly IUpdateReleaseClient _releaseClient;
    private readonly IUpdateNotifier _notifier;
    private readonly IUpdateUpgradeExecutor _upgradeExecutor;
    private readonly IUpdateActivityProbe _activityProbe;
    private readonly IUpdateLocalAuthValidator _authValidator;
    private readonly ILogger<UpdateService>? _logger;
    private readonly string _stateFilePath;
    private readonly bool _configured;

    private string _currentVersion;
    private UpdatePersistedState? _cachedState;
    private bool _scheduled;
    private bool _applying;
    private bool _monitoringStarted;
    private CancellationTokenSource? _deferredWatcherCts;
    private CancellationTokenSource? _shutdownCts;

    public bool IsApplyingUpdate => Volatile.Read(ref _applying);
    public IUpdateLocalAuthValidator AuthValidator => _authValidator;

    public UpdateService(
        JsonDataStore store,
        UpdateOptions options,
        IUpdateReleaseClient releaseClient,
        IUpdateNotifier notifier,
        IUpdateUpgradeExecutor upgradeExecutor,
        IUpdateActivityProbe activityProbe,
        IUpdateLocalAuthValidator authValidator,
        ILogger<UpdateService>? logger = null)
    {
        _store = store;
        _options = options;
        _releaseClient = releaseClient;
        _notifier = notifier;
        _upgradeExecutor = upgradeExecutor;
        _activityProbe = activityProbe;
        _authValidator = authValidator;
        _logger = logger;
        _currentVersion = string.IsNullOrWhiteSpace(options.CurrentVersion) ? "1.0.0" : options.CurrentVersion.Trim().TrimStart('v', 'V');
        _stateFilePath = Path.Combine(store.DataRoot, "update-state.json");
        _configured = UpdateTrust.IsConfigured(options.Repository, options.PublicKeyPem);
    }

    public static UpdateService CreateDefault(IServiceProvider services, IHostApplicationLifetime lifetime)
    {
        var store = services.GetRequiredService<JsonDataStore>();
        var configuration = services.GetService<IConfiguration>();
        var caseSnapOptions = services.GetService<IOptions<CaseSnapOptions>>()?.Value;
        var options = services.GetService<UpdateOptions>() ?? new UpdateOptions
        {
            CurrentVersion = caseSnapOptions?.Version ?? "1.0.0"
        };

        if (string.IsNullOrWhiteSpace(options.CurrentVersion))
        {
            options.CurrentVersion = caseSnapOptions?.Version ?? "1.0.0";
        }

        var releaseClient = services.GetService<IUpdateReleaseClient>() ?? new GitHubUpdateReleaseClient(options);
        var notifier = services.GetService<IUpdateNotifier>() ?? new PlatformUpdateNotifier();
        var upgradeExecutor = services.GetService<IUpdateUpgradeExecutor>() ?? new SafeUpdateUpgradeExecutor(releaseClient, options, store);
        var activityProbe = services.GetService<IUpdateActivityProbe>() ?? new UpdateActivityTracker(store);
        var authValidator = services.GetService<IUpdateLocalAuthValidator>() ?? new LocalWebSessionAuthValidator(store.DataRoot, options, configuration);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<UpdateService>();

        var service = new UpdateService(
            store,
            options,
            releaseClient,
            notifier,
            upgradeExecutor,
            activityProbe,
            authValidator,
            logger);

        service.AttachLifetime(lifetime);
        return service;
    }

    public void AttachLifetime(IHostApplicationLifetime lifetime)
    {
        if (_monitoringStarted)
        {
            return;
        }

        _monitoringStarted = true;
        _shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);

        lifetime.ApplicationStarted.Register(() =>
        {
            var token = _shutdownCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await RunBackgroundCheckIfDueAsync(token);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Background update check failed.");
                }
            }, token);
        });

        lifetime.ApplicationStopping.Register(() =>
        {
            CancelDeferredWatcherInternal();
        });
    }

    public async Task<UpdateStatusResponse> GetStatusAsync(CancellationToken ct)
    {
        var busy = await IsBusyOrApplyingAsync(ct);
        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateLockedAsync(ct);
            return BuildStatusResponse(state, busy, manualCheck: false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UpdateStatusResponse> CheckForUpdatesAsync(bool manual, CancellationToken ct)
    {
        if (!_configured) return await GetStatusAsync(ct);
        var now = _options.Clock();
        if (!manual)
        {
            await _stateLock.WaitAsync(ct);
            try
            {
                var existing = await LoadStateLockedAsync(ct);
                if (existing.LastCheckedAt is not null && (now - existing.LastCheckedAt.Value) < _options.CheckInterval)
                {
                    var busyNow = await IsBusyOrApplyingAsync(ct);
                    return BuildStatusResponse(existing, busyNow, manualCheck: false);
                }
            }
            finally
            {
                _stateLock.Release();
            }
        }

        VerifiedUpdateAsset? verifiedAsset = null;
        UpdateReleaseCandidate? matchedCandidate = null;
        string? checkError = null;

        try
        {
            var candidates = await _releaseClient.FetchReleaseCandidatesAsync(ct);
            foreach (var candidate in candidates)
            {
                if (!UpdateVerification.IsNewerStable(candidate.Version, _currentVersion))
                {
                    continue;
                }

                var manifestBytes = await _releaseClient.DownloadBytesAsync(candidate.ManifestUrl, ct);
                var sigBytes = await _releaseClient.DownloadBytesAsync(candidate.SignatureUrl, ct);
                var sigBase64 = Encoding.UTF8.GetString(sigBytes).Trim();

                var verification = UpdateVerification.VerifySignedManifest(
                    manifestBytes,
                    sigBase64,
                    _options.PublicKeyPem,
                    candidate.Version,
                    _currentVersion,
                    _options.Os,
                    _options.Arch);

                if (!verification.IsValid || verification.Asset is null)
                {
                    continue;
                }

                if (!candidate.AssetUrls.TryGetValue(verification.Asset.Name, out _))
                {
                    continue;
                }

                verifiedAsset = verification.Asset;
                matchedCandidate = candidate;
                break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            checkError = $"Unable to check for updates right now ({ex.Message}). Please retry.";
            _logger?.LogWarning(ex, "Update check failed.");
        }

        bool shouldNotify = false;
        string notifyVersion = "";
        string notifyNotes = "";

        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateLockedAsync(ct);
            state.LastCheckedAt = now;
            state.UpdatedAt = now;

            if (checkError is not null)
            {
                state.LastError = checkError;
                if (!UpdateVerification.IsNewerStable(state.LatestVersion, _currentVersion))
                {
                    ClearAvailableFields(state);
                }

                await SaveStateLockedAsync(state, ct);
                var busyErr = await IsBusyOrApplyingAsync(ct);
                return new UpdateStatusResponse(
                    _currentVersion,
                    null,
                    false,
                    busyErr,
                    _scheduled,
                    checkError,
                    null,
                    null,
                    false);
            }

            state.LastError = null;
            if (verifiedAsset is not null && matchedCandidate is not null)
            {
                var isDifferentVersion = !string.Equals(state.LatestVersion, verifiedAsset.Version, StringComparison.OrdinalIgnoreCase);
                state.LatestVersion = verifiedAsset.Version;
                state.LatestNotes = matchedCandidate.Notes;
                state.LatestUrl = matchedCandidate.HtmlUrl;
                state.ManifestUrl = matchedCandidate.ManifestUrl;
                state.SignatureUrl = matchedCandidate.SignatureUrl;
                state.AssetName = verifiedAsset.Name;
                state.AssetSha256 = verifiedAsset.Sha256;
                state.AssetUrl = matchedCandidate.AssetUrls[verifiedAsset.Name];

                if (isDifferentVersion)
                {
                    state.PopupClaimedVersion = null;
                    state.PopupClaimedTabId = null;
                    state.FallbackPopupPending = false;
                }

                if (!manual &&
                    !IsSnoozedForVersion(state, verifiedAsset.Version, now) &&
                    !string.Equals(state.PopupClaimedVersion, verifiedAsset.Version, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(state.NotificationSentVersion, verifiedAsset.Version, StringComparison.OrdinalIgnoreCase))
                {
                    shouldNotify = true;
                    notifyVersion = verifiedAsset.Version;
                    notifyNotes = matchedCandidate.Notes ?? string.Empty;
                }
            }
            else
            {
                ClearAvailableFields(state);
            }

            await SaveStateLockedAsync(state, ct);
        }
        finally
        {
            _stateLock.Release();
        }

        if (shouldNotify)
        {
            var notified = false;
            try
            {
                notified = await _notifier.NotifyUpdateAvailableAsync(notifyVersion, notifyNotes, "/?update=1", ct);
            }
            catch
            {
                notified = false;
            }

            await _stateLock.WaitAsync(ct);
            try
            {
                var state = await LoadStateLockedAsync(ct);
                state.NotificationSentVersion = notifyVersion;
                state.FallbackPopupPending = !notified;
                state.UpdatedAt = _options.Clock();
                await SaveStateLockedAsync(state, ct);
            }
            finally
            {
                _stateLock.Release();
            }
        }

        var busy = await IsBusyOrApplyingAsync(ct);
        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateLockedAsync(ct);
            return BuildStatusResponse(state, busy, manualCheck: manual);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UpdateStatusResponse> ClaimPopupAsync(UpdateClaimRequest? request, CancellationToken ct)
    {
        var busy = await IsBusyOrApplyingAsync(ct);
        var now = _options.Clock();
        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateLockedAsync(ct);
            var available = HasAvailableUpdate(state);
            var showPopupForThisTab = false;

            if (available &&
                !IsSnoozedForVersion(state, state.LatestVersion!, now) &&
                (!string.Equals(state.PopupClaimedVersion, state.LatestVersion, StringComparison.OrdinalIgnoreCase) ||
                 state.FallbackPopupPending))
            {
                state.PopupClaimedVersion = state.LatestVersion;
                state.PopupClaimedTabId = string.IsNullOrWhiteSpace(request?.TabId) ? Guid.NewGuid().ToString("N") : request.TabId.Trim();
                state.FallbackPopupPending = false;
                state.UpdatedAt = now;
                await SaveStateLockedAsync(state, ct);
                showPopupForThisTab = true;
            }

            return BuildStatusResponse(state, busy, manualCheck: false, showPopupOverride: showPopupForThisTab);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<UpdateStatusResponse> DeferAsync(UpdateDeferRequest? request, CancellationToken ct)
    {
        var busy = await IsBusyOrApplyingAsync(ct);
        var now = _options.Clock();
        await _stateLock.WaitAsync(ct);
        try
        {
            var state = await LoadStateLockedAsync(ct);
            var targetVersion = !string.IsNullOrWhiteSpace(request?.Version)
                ? request.Version.Trim().TrimStart('v', 'V')
                : state.LatestVersion;

            if (!string.IsNullOrWhiteSpace(targetVersion))
            {
                var duration = request?.Hours is > 0 and <= 168
                    ? TimeSpan.FromHours(request.Hours.Value)
                    : _options.SnoozeDuration;

                state.SnoozedVersion = targetVersion;
                state.SnoozedUntil = now + duration;
                state.PopupClaimedVersion = null;
                state.PopupClaimedTabId = null;
                state.NotificationSentVersion = null;
                state.FallbackPopupPending = false;
                state.UpdatedAt = now;
                await SaveStateLockedAsync(state, ct);
            }

            return BuildStatusResponse(state, busy, manualCheck: false, showPopupOverride: false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<(int StatusCode, UpdateStatusResponse Payload)> ApplyAsync(UpdateApplyRequest? request, CancellationToken ct)
    {
        if (request?.Confirm != true)
        {
            throw new DomainValidationException("Explicit user confirmation (confirm: true) is required to apply an update.", 400);
        }

        UpdatePersistedState snapshot;
        await _stateLock.WaitAsync(ct);
        try
        {
            snapshot = await LoadStateLockedAsync(ct);
            if (!HasAvailableUpdate(snapshot))
            {
                var busyEmpty = await IsBusyOrApplyingAsync(ct);
                return (StatusCodes.Status400BadRequest, new UpdateStatusResponse(
                    _currentVersion,
                    null,
                    false,
                    busyEmpty,
                    _scheduled,
                    "No compatible newer update is currently available.",
                    null,
                    null,
                    false));
            }
        }
        finally
        {
            _stateLock.Release();
        }

        if (await _activityProbe.IsBusyAsync(ct))
        {
            await _stateLock.WaitAsync(ct);
            try
            {
                _scheduled = true;
                StartDeferredWatcherLocked();
                var state = await LoadStateLockedAsync(ct);
                return (StatusCodes.Status200OK, BuildStatusResponse(
                    state,
                    busy: true,
                    manualCheck: false,
                    showPopupOverride: false,
                    messageOverride: $"Update v{state.LatestVersion} scheduled and will install automatically once active runs and exports finish."));
            }
            finally
            {
                _stateLock.Release();
            }
        }

        return await ExecuteApplyNowAsync(ct);
    }

    public async Task<UpdateStatusResponse> CancelScheduledAsync(CancellationToken ct)
    {
        var busy = await IsBusyOrApplyingAsync(ct);
        await _stateLock.WaitAsync(ct);
        try
        {
            _scheduled = false;
            CancelDeferredWatcherInternal();
            var state = await LoadStateLockedAsync(ct);
            return BuildStatusResponse(
                state,
                busy,
                manualCheck: false,
                showPopupOverride: false,
                messageOverride: "Scheduled update was cancelled.");
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private async Task RunBackgroundCheckIfDueAsync(CancellationToken ct)
    {
        await CheckForUpdatesAsync(manual: false, ct);
    }

    private void StartDeferredWatcherLocked()
    {
        CancelDeferredWatcherInternal();
        var linked = _shutdownCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token)
            : new CancellationTokenSource();
        _deferredWatcherCts = linked;
        var token = linked.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(_options.ActivityPollInterval, token);
                    if (!_scheduled)
                    {
                        return;
                    }

                    if (!await _activityProbe.IsBusyAsync(token))
                    {
                        if (!_scheduled)
                        {
                            return;
                        }

                        var (statusCode, _) = await ExecuteApplyNowAsync(token, recheckBusy: true);
                        if (statusCode == StatusCodes.Status202Accepted)
                        {
                            continue;
                        }
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Deferred update watcher failed.");
            }
        }, token);
    }

    private async Task<(int StatusCode, UpdateStatusResponse Payload)> ExecuteApplyNowAsync(
        CancellationToken ct,
        bool recheckBusy = false)
    {
        if (!await _applyLock.WaitAsync(0, ct))
        {
            throw new DomainValidationException("An update is already in progress.", 409);
        }

        Volatile.Write(ref _applying, true);
        try
        {
            if (recheckBusy && await _activityProbe.IsBusyAsync(ct))
            {
                await _stateLock.WaitAsync(ct);
                try
                {
                    var busyState = await LoadStateLockedAsync(ct);
                    return (StatusCodes.Status202Accepted, BuildStatusResponse(busyState, busy: true, manualCheck: false));
                }
                finally
                {
                    _stateLock.Release();
                }
            }
            string version;
            string manifestUrl;
            string signatureUrl;
            string assetUrl;

            await _stateLock.WaitAsync(ct);
            try
            {
                var state = await LoadStateLockedAsync(ct);
                if (!HasAvailableUpdate(state) ||
                    string.IsNullOrWhiteSpace(state.ManifestUrl) ||
                    string.IsNullOrWhiteSpace(state.SignatureUrl) ||
                    string.IsNullOrWhiteSpace(state.AssetUrl))
                {
                    _scheduled = false;
                    return (StatusCodes.Status400BadRequest, new UpdateStatusResponse(
                        _currentVersion,
                        null,
                        false,
                        false,
                        false,
                        "No verified update package is ready to apply.",
                        null,
                        null,
                        false));
                }

                version = state.LatestVersion!;
                manifestUrl = state.ManifestUrl!;
                signatureUrl = state.SignatureUrl!;
                assetUrl = state.AssetUrl!;
            }
            finally
            {
                _stateLock.Release();
            }

            // Re-verify signed manifest fresh right before downloading/installing (fail closed)
            var manifestBytes = await _releaseClient.DownloadBytesAsync(manifestUrl, ct);
            var sigBytes = await _releaseClient.DownloadBytesAsync(signatureUrl, ct);
            var sigBase64 = Encoding.UTF8.GetString(sigBytes).Trim();
            var verification = UpdateVerification.VerifySignedManifest(
                manifestBytes,
                sigBase64,
                _options.PublicKeyPem,
                version,
                _currentVersion,
                _options.Os,
                _options.Arch);

            if (!verification.IsValid || verification.Asset is null)
            {
                throw new DomainValidationException(
                    verification.Error ?? "Signed update manifest verification failed.",
                    400);
            }

            var result = await _upgradeExecutor.ApplyVerifiedUpdateAsync(
                verification.Asset,
                assetUrl,
                _store.DataRoot,
                _options.InstallRoot,
                ct);

            await _stateLock.WaitAsync(ct);
            try
            {
                _scheduled = false;
                CancelDeferredWatcherInternal();
                var state = await LoadStateLockedAsync(ct);
                state.UpdatedAt = _options.Clock();

                if (result.Succeeded && !string.IsNullOrWhiteSpace(result.InstalledVersion))
                {
                    _currentVersion = result.InstalledVersion;
                    ClearAvailableFields(state);
                    state.SnoozedVersion = null;
                    state.SnoozedUntil = null;
                    state.PopupClaimedVersion = null;
                    state.PopupClaimedTabId = null;
                    state.FallbackPopupPending = false;
                    state.LastError = null;
                    await SaveStateLockedAsync(state, ct);

                    return (StatusCodes.Status200OK, new UpdateStatusResponse(
                        _currentVersion,
                        null,
                        false,
                        false,
                        false,
                        result.Message,
                        null,
                        null,
                        false));
                }

                state.LastError = result.Message;
                await SaveStateLockedAsync(state, ct);
                return (StatusCodes.Status500InternalServerError, BuildStatusResponse(
                    state,
                    busy: false,
                    manualCheck: false,
                    showPopupOverride: false,
                    messageOverride: result.Message));
            }
            finally
            {
                _stateLock.Release();
            }
        }
        finally
        {
            Volatile.Write(ref _applying, false);
            _applyLock.Release();
        }
    }

    private async Task<bool> IsBusyOrApplyingAsync(CancellationToken ct) =>
        Volatile.Read(ref _applying) || await _activityProbe.IsBusyAsync(ct);

    private bool HasAvailableUpdate(UpdatePersistedState state) =>
        _configured && !string.IsNullOrWhiteSpace(state.LatestVersion) &&
        UpdateVerification.IsNewerStable(state.LatestVersion, _currentVersion);

    private static bool IsSnoozedForVersion(UpdatePersistedState state, string version, DateTimeOffset now) =>
        string.Equals(state.SnoozedVersion, version, StringComparison.OrdinalIgnoreCase) &&
        state.SnoozedUntil is not null &&
        state.SnoozedUntil.Value > now;

    private UpdateStatusResponse BuildStatusResponse(
        UpdatePersistedState state,
        bool busy,
        bool manualCheck,
        bool? showPopupOverride = null,
        string? messageOverride = null)
    {
        var now = _options.Clock();
        var available = HasAvailableUpdate(state);
        var version = available ? state.LatestVersion : null;

        bool showPopup;
        if (showPopupOverride.HasValue)
        {
            showPopup = showPopupOverride.Value;
        }
        else if (!available || string.IsNullOrWhiteSpace(version))
        {
            showPopup = false;
        }
        else if (IsSnoozedForVersion(state, version, now))
        {
            showPopup = false;
        }
        else
        {
            showPopup = !string.Equals(state.PopupClaimedVersion, version, StringComparison.OrdinalIgnoreCase) ||
                        state.FallbackPopupPending;
        }

        string message;
        if (!_configured)
        {
            message = "Updates are not configured for this build.";
        }
        else if (!string.IsNullOrWhiteSpace(messageOverride))
        {
            message = messageOverride;
        }
        else if (_scheduled && available)
        {
            message = $"Update v{version} is scheduled after current activity finishes.";
        }
        else if (available)
        {
            message = $"Update v{version} is available (current v{_currentVersion}).";
        }
        else if (!string.IsNullOrWhiteSpace(state.LastError) && manualCheck)
        {
            message = state.LastError;
        }
        else
        {
            message = $"You are on the latest version (v{_currentVersion}).";
        }

        return new UpdateStatusResponse(
            _currentVersion,
            version,
            available,
            busy,
            _scheduled,
            message,
            available ? state.LatestNotes : null,
            available ? state.LatestUrl : null,
            showPopup);
    }

    private static void ClearAvailableFields(UpdatePersistedState state)
    {
        state.LatestVersion = null;
        state.LatestNotes = null;
        state.LatestUrl = null;
        state.ManifestUrl = null;
        state.SignatureUrl = null;
        state.AssetUrl = null;
        state.AssetName = null;
        state.AssetSha256 = null;
        state.FallbackPopupPending = false;
    }

    private async Task<UpdatePersistedState> LoadStateLockedAsync(CancellationToken ct)
    {
        if (_cachedState is not null)
        {
            return _cachedState;
        }

        if (!File.Exists(_stateFilePath))
        {
            _cachedState = new UpdatePersistedState();
            return _cachedState;
        }

        try
        {
            await using var stream = File.OpenRead(_stateFilePath);
            _cachedState = await JsonSerializer.DeserializeAsync<UpdatePersistedState>(stream, StateJsonOptions, ct)
                ?? new UpdatePersistedState();
        }
        catch
        {
            _cachedState = new UpdatePersistedState();
        }

        return _cachedState;
    }

    private async Task SaveStateLockedAsync(UpdatePersistedState state, CancellationToken ct)
    {
        _cachedState = state;
        Directory.CreateDirectory(Path.GetDirectoryName(_stateFilePath)!);
        var tempPath = $"{_stateFilePath}.{Guid.NewGuid():N}.tmp";
        await using (var fs = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(fs, state, StateJsonOptions, ct);
        }

        File.Move(tempPath, _stateFilePath, overwrite: true);
    }

    private void CancelDeferredWatcherInternal()
    {
        var cts = Interlocked.Exchange(ref _deferredWatcherCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        CancelDeferredWatcherInternal();
        _shutdownCts?.Dispose();
        _stateLock.Dispose();
        _applyLock.Dispose();
        if (_releaseClient is IDisposable d)
        {
            d.Dispose();
        }
    }
}

public static class UpdateEndpointExtensions
{
    public static WebApplication MapCaseSnapUpdates(this WebApplication app)
    {
        var service = app.Services.GetService<UpdateService>()
            ?? UpdateService.CreateDefault(app.Services, app.Lifetime);
        return app.MapCaseSnapUpdates(service);
    }

    public static WebApplication MapCaseSnapUpdates(this WebApplication app, UpdateService service)
    {
        service.AttachLifetime(app.Lifetime);

        app.MapGet("/api/update", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: false, async ct =>
                Results.Ok(await service.GetStatusAsync(ct))));

        app.MapPost("/api/update/check", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: false, async ct =>
                Results.Ok(await service.CheckForUpdatesAsync(manual: true, ct))));

        app.MapPost("/api/update/claim", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: false, async ct =>
            {
                var body = await ReadOptionalJsonAsync<UpdateClaimRequest>(ctx, ct);
                return Results.Ok(await service.ClaimPopupAsync(body, ct));
            }));

        app.MapPost("/api/update/defer", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: false, async ct =>
            {
                var body = await ReadOptionalJsonAsync<UpdateDeferRequest>(ctx, ct);
                return Results.Ok(await service.DeferAsync(body, ct));
            }));

        app.MapPost("/api/update/apply", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: true, async ct =>
            {
                var body = await ReadOptionalJsonAsync<UpdateApplyRequest>(ctx, ct);
                var (statusCode, payload) = await service.ApplyAsync(body, ct);
                return Results.Json(payload, statusCode: statusCode);
            }));

        app.MapPost("/api/update/cancel", (HttpContext ctx, CancellationToken _) =>
            ExecuteGuardedAsync(ctx, service, requireAuth: true, async ct =>
                Results.Ok(await service.CancelScheduledAsync(ct))));

        return app;
    }

    private static async Task<IResult> ExecuteGuardedAsync(
        HttpContext ctx,
        UpdateService service,
        bool requireAuth,
        Func<CancellationToken, Task<IResult>> action)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var auth = await service.AuthValidator.ValidateAsync(ctx, requireAuth, ctx.RequestAborted);
        if (auth.Outcome == LocalAuthOutcome.Forbidden)
        {
            return Results.Json(new { error = auth.Reason ?? "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (auth.Outcome == LocalAuthOutcome.Unauthorized)
        {
            return Results.Json(new { error = auth.Reason ?? "Unauthorized." }, statusCode: StatusCodes.Status401Unauthorized);
        }

        try
        {
            return await action(ctx.RequestAborted);
        }
        catch (DomainValidationException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
        }
    }

    private static async Task<T?> ReadOptionalJsonAsync<T>(HttpContext ctx, CancellationToken ct)
    {
        if (ctx.Request.ContentLength is 0)
        {
            return default;
        }

        if (ctx.Request.ContentLength is null && string.IsNullOrWhiteSpace(ctx.Request.ContentType))
        {
            return default;
        }

        try
        {
            return await ctx.Request.ReadFromJsonAsync<T>(ct);
        }
        catch (JsonException)
        {
            throw new DomainValidationException("Invalid JSON request body.", StatusCodes.Status400BadRequest);
        }
    }
}
