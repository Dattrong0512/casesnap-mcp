using System.Diagnostics;
using CaseSnap.Server.Models;
using Microsoft.Playwright;

namespace CaseSnap.Server.Services;

public sealed class BrowserRunner(JsonDataStore store) : IAsyncDisposable
{
    private const int StepTimeoutMs = 10_000;
    private const int AssertionTimeoutMs = 5_000;
    private const int PollDelayMs = 50;

    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public static void Validate(RunCase test, IReadOnlyList<PageDefinition> pages)
    {
        if (test is null)
        {
            throw new DomainValidationException("Browser test case is required.");
        }

        if (!string.Equals(test.Type, "browser", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException($"Case '{test.CaseId}' is not a browser case.");
        }

        if (pages is null || pages.Count == 0)
        {
            throw new DomainValidationException("At least one registered page is required for browser tests.");
        }

        var pageId = PathSafety.ValidateSafeId(test.PageId, nameof(test.PageId));
        var currentRole = BrowserSafety.NormalizeRole(test.Role);
        var initialPage = BrowserSafety.FindPage(pages, pageId, currentRole)
            ?? throw new DomainValidationException(
                $"Page '{pageId}' for role '{currentRole}' is not registered.");

        ValidatePageDefinition(initialPage);

        var allowedOrigins = BrowserSafety.BuildAllowedOrigins(pages);

        if (test.Steps is not null)
        {
            for (var i = 0; i < test.Steps.Count; i++)
            {
                var step = test.Steps[i]
                    ?? throw new DomainValidationException($"Step #{i + 1} in case '{test.CaseId}' cannot be null.");
                ValidateStep(step, allowInteractions: true, pages, allowedOrigins, ref currentRole, $"step #{i + 1}");
            }
        }

        if (test.Assertions is null || test.Assertions.Count == 0)
        {
            throw new DomainValidationException(
                $"Browser case '{test.CaseId}' must define at least one structured assertion.");
        }

        for (var i = 0; i < test.Assertions.Count; i++)
        {
            var assertion = test.Assertions[i]
                ?? throw new DomainValidationException($"Assertion #{i + 1} in case '{test.CaseId}' cannot be null.");
            ValidateStep(assertion, allowInteractions: false, pages, allowedOrigins, ref currentRole, $"assertion #{i + 1}");
        }
    }

    public async Task RunAsync(
        TestRun run,
        RunCase test,
        TestAttempt attempt,
        IReadOnlyList<PageDefinition> pages,
        CancellationToken ct,
        Func<string, CancellationToken, Task>? beforeStep = null)
    {
        var sw = Stopwatch.StartNew();
        var knownSecrets = new HashSet<string>(StringComparer.Ordinal);
        var sessions = new Dictionary<(string Role, string Profile), RoleSession>();
        RoleSession? activeSession = null;
        IBrowser? visibleBrowser = null;
        test.LoginAccountName = null;
        test.LoginAccountId = null;
        test.LoginUrl = null;

        attempt.Source = "casesnap-mcp";
        attempt.Status = AttemptStatuses.Running;
        attempt.StartedAt = DateTimeOffset.UtcNow;
        attempt.Expected = test.Expected;
        attempt.Actual = null;
        attempt.Summary = null;
        attempt.FailedStep = null;
        attempt.Reproduction = BuildReproduction(test);
        attempt.Diagnostics.Clear();
        attempt.IsClosed = false;

        string? currentStepLabel = null;

        try
        {
            Validate(test, pages);
            ct.ThrowIfCancellationRequested();

            var allowedOrigins = BrowserSafety.BuildAllowedOrigins(pages);
            var browser = beforeStep == null
                ? await EnsureBrowserAsync(ct)
                : visibleBrowser = await EnsureBrowserAsync(ct, headed: true);

            var initialRole = BrowserSafety.NormalizeRole(test.Role);
            var initialPage = BrowserSafety.FindPage(pages, test.PageId!, initialRole)!;

            currentStepLabel = $"open page={initialPage.PageId} role={initialRole}";
            if (beforeStep != null) await beforeStep(currentStepLabel, ct);
            activeSession = await OpenPageAsync(
                browser, sessions, initialPage, initialRole, allowedOrigins, attempt, knownSecrets, ct);

            foreach (var step in test.Steps)
            {
                ct.ThrowIfCancellationRequested();
                currentStepLabel = BrowserSafety.FormatStepForLog(step);
                if (beforeStep != null) await beforeStep(currentStepLabel, ct);
                activeSession = await ExecuteStepAsync(
                    browser, sessions, activeSession, step, pages, allowedOrigins, attempt, knownSecrets, ct);
            }

            foreach (var assertion in test.Assertions)
            {
                ct.ThrowIfCancellationRequested();
                currentStepLabel = BrowserSafety.FormatStepForLog(assertion);
                if (beforeStep != null) await beforeStep(currentStepLabel, ct);
                await ExecuteAssertionAsync(activeSession, assertion, knownSecrets, ct);
            }

            // Capture mandatory redacted PNG before teardown.
            var screenshotSaved = await TryCaptureRedactedScreenshotAsync(
                activeSession, run, test, attempt, passed: true, knownSecrets);

            if (!screenshotSaved)
            {
                attempt.Status = AttemptStatuses.Failed;
                attempt.FailedStep = "capture mandatory screenshot";
                attempt.Actual = "Browser failed to capture mandatory redacted PNG before teardown.";
                attempt.Summary = "Missing mandatory screenshot artifact.";
            }
            else
            {
                var finalUrl = BrowserSafety.SanitizeUrlForLogs(activeSession.Page.Url, knownSecrets);
                attempt.Status = AttemptStatuses.Passed;
                attempt.Summary = $"All {test.Steps.Count} step(s) and {test.Assertions.Count} assertion(s) passed.";
                attempt.Actual = $"Verified {test.Assertions.Count} assertion(s) on {finalUrl}.";
                attempt.FailedStep = null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            attempt.Status = AttemptStatuses.Cancelled;
            attempt.FailedStep = currentStepLabel;
            attempt.Summary = "Browser execution was cancelled.";
            attempt.Actual = "Execution cancelled before completion.";
            AddDiagnostic(attempt, "Execution cancelled by caller.", knownSecrets);
        }
        catch (BrowserBlockedException ex)
        {
            attempt.Status = AttemptStatuses.Blocked;
            attempt.FailedStep = currentStepLabel;
            attempt.Summary = BrowserSafety.Redact(ex.Message, knownSecrets);
            attempt.Actual = BrowserSafety.Redact(ex.Message, knownSecrets);
            AddDiagnostic(attempt, ex.Message, knownSecrets);
        }
        catch (DomainValidationException ex)
        {
            attempt.Status = AttemptStatuses.Blocked;
            attempt.FailedStep = currentStepLabel ?? "validate";
            attempt.Summary = BrowserSafety.Redact(ex.Message, knownSecrets);
            attempt.Actual = BrowserSafety.Redact(ex.Message, knownSecrets);
            AddDiagnostic(attempt, ex.Message, knownSecrets);
        }
        catch (Exception ex)
        {
            var redactedMessage = BrowserSafety.Redact(ex.Message, knownSecrets);
            attempt.Status = AttemptStatuses.Failed;
            attempt.FailedStep = currentStepLabel;
            attempt.Actual = redactedMessage;
            attempt.Summary = $"Browser test failed at {currentStepLabel ?? "execution"}: {redactedMessage}";
            AddDiagnostic(attempt, $"Failure ({ex.GetType().Name}): {ex.Message}", knownSecrets);

        }
        finally
        {
            activeSession ??= sessions.Values.LastOrDefault();
            if (activeSession != null && attempt.Status != AttemptStatuses.Cancelled)
            {
                if (attempt.Status != AttemptStatuses.Passed)
                    await TryCaptureRedactedScreenshotAsync(activeSession, run, test, attempt, passed: false, knownSecrets);
                if (attempt.Status == AttemptStatuses.Failed && !activeSession.UsesAccount)
                    await PersistFailureTraceAsync(activeSession, run, test, attempt, knownSecrets);
                await PersistVideoAsync(activeSession, run, test, attempt, knownSecrets);
                if (attempt.Artifacts.All(a => a.Kind != "video") && attempt.Status == AttemptStatuses.Passed)
                {
                    attempt.Status = AttemptStatuses.Failed;
                    attempt.FailedStep = "capture mandatory video";
                    attempt.Summary = attempt.Actual = "The browser did not produce a playable video.";
                }
                if (attempt.Status == AttemptStatuses.Passed && activeSession.LoginSubmitted)
                {
                    test.LoginAccountName = activeSession.LoginAccountName;
                    test.LoginAccountId = activeSession.LoginAccountId;
                    test.LoginUrl = activeSession.LoginUrl;
                }
            }
            await CloseAllSessionsAsync(sessions);
            if (visibleBrowser != null)
            {
                try { await visibleBrowser.CloseAsync(); }
                catch (PlaywrightException) { /* Viewer closed the diagnostic browser manually. */ }
            }
            sw.Stop();
            attempt.DurationMs = Math.Max(0, sw.ElapsedMilliseconds);
            attempt.CompletedAt = DateTimeOffset.UtcNow;
            attempt.IsClosed = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _browserLock.WaitAsync();
        try
        {
            if (_browser is not null)
            {
                try
                {
                    await _browser.CloseAsync();
                }
                catch
                {
                    // Ignore shutdown errors.
                }

                _browser = null;
            }

            _playwright?.Dispose();
            _playwright = null;
        }
        finally
        {
            _browserLock.Release();
            _browserLock.Dispose();
        }
    }

    private async Task<IBrowser> EnsureBrowserAsync(CancellationToken ct, bool headed = false)
    {
        await _browserLock.WaitAsync(ct);
        try
        {
            if (!headed && _browser is not null && _browser.IsConnected)
            {
                return _browser;
            }

            _playwright ??= await Playwright.CreateAsync();
            if (headed)
            {
                return await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                {
                    Headless = false,
                    Channel = OperatingSystem.IsWindows() && !File.Exists(_playwright.Chromium.ExecutablePath)
                        ? "msedge" : null
                });
            }
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true
            });
            return _browser;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new BrowserBlockedException($"Failed to launch Chromium browser: {ex.Message}");
        }
        finally
        {
            _browserLock.Release();
        }
    }

    private async Task<RoleSession> OpenPageAsync(
        IBrowser browser,
        Dictionary<(string Role, string Profile), RoleSession> sessions,
        PageDefinition pageDef,
        string role,
        HashSet<string> allowedOrigins,
        TestAttempt attempt,
        HashSet<string> knownSecrets,
        CancellationToken ct)
    {
        var normalizedRole = BrowserSafety.NormalizeRole(role);
        var normalizedProfile = string.IsNullOrWhiteSpace(pageDef.ProfileName) ? string.Empty : pageDef.ProfileName.Trim();
        var key = (normalizedRole.ToLowerInvariant(), normalizedProfile.ToLowerInvariant());

        if (!sessions.TryGetValue(key, out var session))
        {
            string? storageStatePath = null;
            if (!string.IsNullOrEmpty(normalizedProfile))
            {
                storageStatePath = BrowserSafety.ResolveLocalProfilePath(store.DataRoot, normalizedProfile);
                if (storageStatePath is null)
                {
                    throw new BrowserBlockedException(
                        $"Browser profile '{normalizedProfile}' was not found in local profiles directory.");
                }
            }

            session = await CreateRoleSessionAsync(
                browser, normalizedRole, storageStatePath, pageDef, allowedOrigins, attempt, knownSecrets, ct);
            sessions[key] = session;
        }

        session.Definition = pageDef;
        await NavigateAndWaitReadyAsync(session, pageDef, allowedOrigins, knownSecrets, ct);
        return session;
    }

    private async Task<RoleSession> CreateRoleSessionAsync(
        IBrowser browser,
        string role,
        string? storageStatePath,
        PageDefinition pageDef,
        HashSet<string> allowedOrigins,
        TestAttempt attempt,
        HashSet<string> knownSecrets,
        CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "casesnap-browser", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        var contextOptions = new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 1280, Height = 720 },
            RecordVideoDir = tempDir,
            RecordVideoSize = new RecordVideoSize { Width = 1280, Height = 720 },
            ServiceWorkers = ServiceWorkerPolicy.Block,
            StorageStatePath = storageStatePath,
            IgnoreHTTPSErrors = BrowserSafety.IsLocalhostDevelopmentUrl(pageDef.Url)
        };

        IBrowserContext context;
        try
        {
            context = await browser.NewContextAsync(contextOptions);
        }
        catch (Exception ex) when (storageStatePath is not null)
        {
            TryDeleteDirectory(tempDir);
            throw new BrowserBlockedException($"Failed to load local browser profile: {ex.Message}");
        }

        await context.AddInitScriptAsync("""
            (() => {
              if ('serviceWorker' in navigator && navigator.serviceWorker) {
                const blocked = () => Promise.reject(new DOMException('Service workers are blocked by CaseSnap safety policy.', 'SecurityError'));
                try { Object.defineProperty(navigator.serviceWorker, 'register', { value: blocked, configurable: false }); } catch {}
              }
            })();
            """);

        await context.Tracing.StartAsync(new TracingStartOptions
        {
            Screenshots = true,
            Snapshots = true,
            Sources = false
        });

        var session = new RoleSession(role, context, tempDir);

        await context.RouteAsync("**/*", async route =>
        {
            var req = route.Request;
            if (string.Equals(req.ResourceType, "serviceworker", StringComparison.OrdinalIgnoreCase))
            {
                AddDiagnostic(attempt, $"Blocked service worker request: {BrowserSafety.SanitizeUrlForLogs(req.Url, knownSecrets)}", knownSecrets);
                await SafeAbortAsync(route);
                return;
            }

            if (!BrowserSafety.TryValidateAllowedUrl(req.Url, allowedOrigins, out var reqUri, out var reason))
            {
                var kind = req.IsNavigationRequest ? "navigation" : $"subrequest ({req.ResourceType})";
                var msg = $"Blocked unsafe {kind} to {BrowserSafety.SanitizeUrlForLogs(req.Url, knownSecrets)}: {reason}.";
                AddDiagnostic(attempt, msg, knownSecrets);
                if (req.IsNavigationRequest)
                {
                    session.SetNavigationSafetyError(msg);
                }

                await SafeAbortAsync(route);
                return;
            }

            try
            {
                var response = await route.FetchAsync(new RouteFetchOptions { MaxRedirects = 0 });
                try
                {
                    if (response.Status is >= 300 and < 400 &&
                        response.Headers.TryGetValue("location", out var location))
                    {
                        if (!BrowserSafety.TryValidateRedirectTarget(reqUri!, location, allowedOrigins, out _, out var redirReason))
                        {
                            var msg = $"Blocked unsafe redirect from {BrowserSafety.SanitizeUrlForLogs(reqUri!.AbsoluteUri, knownSecrets)} to {BrowserSafety.SanitizeUrlForLogs(location, knownSecrets)}: {redirReason}.";
                            AddDiagnostic(attempt, msg, knownSecrets);
                            if (req.IsNavigationRequest)
                            {
                                session.SetNavigationSafetyError(msg);
                            }

                            await SafeAbortAsync(route);
                            return;
                        }
                    }

                    await route.FulfillAsync(new RouteFulfillOptions { Response = response });
                }
                finally
                {
                    await response.DisposeAsync();
                }
            }
            catch
            {
                await SafeAbortAsync(route);
            }
        });

        ct.ThrowIfCancellationRequested();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(StepTimeoutMs);
        page.SetDefaultNavigationTimeout(StepTimeoutMs);
        session.AttachPage(page);

        page.Console += (_, msg) =>
        {
            if (msg.Type is "error" or "warning")
            {
                AddDiagnostic(attempt, $"console.{msg.Type}: {msg.Text}", knownSecrets);
            }
        };

        page.PageError += (_, error) =>
        {
            AddDiagnostic(attempt, $"pageerror: {error}", knownSecrets);
        };

        page.Crash += (_, _) =>
        {
            session.MarkCrashed();
            AddDiagnostic(attempt, "Browser page crashed unexpectedly.", knownSecrets);
        };

        page.FrameNavigated += (_, frame) =>
        {
            if (frame != page.MainFrame)
            {
                return;
            }

            if (string.Equals(frame.Url, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!BrowserSafety.TryValidateAllowedUrl(frame.Url, allowedOrigins, out Uri? _, out var reason))
            {
                var msg = $"Blocked unsafe navigation to {BrowserSafety.SanitizeUrlForLogs(frame.Url, knownSecrets)}: {reason}.";
                session.SetNavigationSafetyError(msg);
                AddDiagnostic(attempt, msg, knownSecrets);
            }
        };

        return session;
    }

    private static async Task NavigateAndWaitReadyAsync(
        RoleSession session,
        PageDefinition pageDef,
        HashSet<string> allowedOrigins,
        HashSet<string> knownSecrets,
        CancellationToken ct)
    {
        session.ClearNavigationSafetyError();
        if (!BrowserSafety.TryValidateAllowedUrl(pageDef.Url, allowedOrigins, out var targetUri, out var reason))
        {
            throw new BrowserFailureException($"Blocked unsafe navigation to page '{pageDef.PageId}': {reason}.");
        }

        try
        {
            await RunCancellableAsync(
                session.Page.GotoAsync(targetUri!.AbsoluteUri, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = StepTimeoutMs
                }),
                ct);
        }
        catch (PlaywrightException ex)
        {
            session.ThrowIfUnsafeNavigation();
            throw new BrowserFailureException($"Navigation to '{pageDef.PageId}' failed: {BrowserSafety.Redact(ex.Message, knownSecrets)}");
        }

        session.ThrowIfUnsafeNavigation();
        VerifyCurrentPageOrigin(session.Page, allowedOrigins, knownSecrets);

        if (!string.IsNullOrWhiteSpace(pageDef.ReadyCondition))
        {
            var readyLocator = BrowserSafety.ResolveLocator(session.Page, pageDef.ReadyCondition);
            await WaitForSingleElementAsync(readyLocator, pageDef.ReadyCondition, WaitForSelectorState.Visible, StepTimeoutMs, ct);
        }
    }

    private async Task<RoleSession> ExecuteStepAsync(
        IBrowser browser,
        Dictionary<(string Role, string Profile), RoleSession> sessions,
        RoleSession activeSession,
        BrowserStep step,
        IReadOnlyList<PageDefinition> pages,
        HashSet<string> allowedOrigins,
        TestAttempt attempt,
        HashSet<string> knownSecrets,
        CancellationToken ct)
    {
        var action = step.Action.Trim().ToLowerInvariant();
        if (BrowserSafety.IsAssertionAction(action))
        {
            await ExecuteAssertionAsync(activeSession, step, knownSecrets, ct);
            return activeSession;
        }

        activeSession.ThrowIfCrashed();
        activeSession.ThrowIfUnsafeNavigation();

        switch (action)
        {
            case "open":
            {
                var targetRole = string.IsNullOrWhiteSpace(step.Role)
                    ? activeSession.Role
                    : BrowserSafety.NormalizeRole(step.Role);
                var targetPage = BrowserSafety.FindPage(pages, step.PageId!, targetRole)
                    ?? throw new DomainValidationException($"Page '{step.PageId}' for role '{targetRole}' is not registered.");
                return await OpenPageAsync(
                    browser, sessions, targetPage, targetRole, allowedOrigins, attempt, knownSecrets, ct);
            }
            case "fill":
            {
                var locator = BrowserSafety.ResolveLocator(activeSession.Page, step.Locator!);
                await WaitForSingleElementAsync(locator, step.Locator!, WaitForSelectorState.Visible, StepTimeoutMs, ct);

                string valueToFill;
                if (step.SecretRef is not null)
                {
                    var resolved = step.SecretRef.StartsWith("account.", StringComparison.Ordinal)
                        ? await ResolveAccountAsync(activeSession, locator, step.SecretRef)
                        : BrowserSafety.ResolveLocalSecret(store.DataRoot, step.SecretRef);
                    if (string.IsNullOrEmpty(resolved))
                    {
                        throw new BrowserBlockedException(
                            $"Secret reference '{step.SecretRef}' was not found in local secret store.");
                    }

                    knownSecrets.Add(resolved);
                    activeSession.SecretLocators.Add(locator);
                    valueToFill = resolved;
                }
                else
                {
                    valueToFill = step.Value!;
                }

                await RunCancellableAsync(
                    locator.FillAsync(valueToFill, new LocatorFillOptions { Timeout = StepTimeoutMs }),
                    ct);
                break;
            }
            case "click":
            {
                var locator = BrowserSafety.ResolveLocator(activeSession.Page, step.Locator!);
                await WaitForSingleElementAsync(locator, step.Locator!, WaitForSelectorState.Visible, StepTimeoutMs, ct);
                await RunCancellableAsync(
                    locator.ClickAsync(new LocatorClickOptions { Timeout = StepTimeoutMs }),
                    ct);
                break;
            }
            case "select":
            {
                var locator = BrowserSafety.ResolveLocator(activeSession.Page, step.Locator!);
                await WaitForSingleElementAsync(locator, step.Locator!, WaitForSelectorState.Visible, StepTimeoutMs, ct);
                await RunCancellableAsync(
                    locator.SelectOptionAsync(step.Value!, new LocatorSelectOptionOptions { Timeout = StepTimeoutMs }),
                    ct);
                break;
            }
            case "press":
            {
                if (!string.IsNullOrWhiteSpace(step.Locator))
                {
                    var locator = BrowserSafety.ResolveLocator(activeSession.Page, step.Locator);
                    await WaitForSingleElementAsync(locator, step.Locator, WaitForSelectorState.Visible, StepTimeoutMs, ct);
                    await RunCancellableAsync(
                        locator.PressAsync(step.Value!, new LocatorPressOptions { Timeout = StepTimeoutMs }),
                        ct);
                }
                else
                {
                    await RunCancellableAsync(activeSession.Page.Keyboard.PressAsync(step.Value!), ct);
                }
                break;
            }
            default:
                throw new DomainValidationException($"Unsupported browser action '{step.Action}'.");
        }

        activeSession.ThrowIfUnsafeNavigation();
        VerifyCurrentPageOrigin(activeSession.Page, allowedOrigins, knownSecrets);
        if (activeSession.LoginAccountName != null && (action == "click" ||
            (action == "press" && step.Value == "Enter"))) activeSession.LoginSubmitted = true;
        return activeSession;
    }

    private async Task<string> ResolveAccountAsync(RoleSession session, ILocator locator, string reference)
    {
        var target = session.Definition;
        var current = new Uri(session.Page.Url);
        if (BrowserSafety.GetCanonicalOrigin(current) != BrowserSafety.GetCanonicalOrigin(new Uri(target.Url)))
        {
            throw new BrowserBlockedException("The current page is outside the account origin.");
        }
        var parts = reference.Split('.');
        if (parts is not ["account", "username" or "password"] &&
            !(parts is ["account", var id, "username" or "password"] && Guid.TryParseExact(id, "N", out _)))
        {
            throw new BrowserBlockedException("Use the account references from search_context.");
        }
        var accountId = parts.Length == 3 ? parts[1] : null;
        var urls = await store.ReadAsync(s => s.Projects.GetValueOrDefault(target.ProjectId)?.Urls);
        var account = LoginProfiles.Resolve(store.DataRoot, target.ProjectId, target.Url, accountId, urls);
        if (account == null || account.Password.Length == 0 ||
            (session.LoginAccountId != null && account.Id != session.LoginAccountId) ||
            account != LoginProfiles.Resolve(store.DataRoot, target.ProjectId, session.Page.Url, accountId, urls))
        {
            throw new BrowserBlockedException("Tell the user to select a valid account for this project and URL. Use matching account references.");
        }
        if (parts[^1] == "password" &&
            !await locator.EvaluateAsync<bool>("el => el instanceof HTMLInputElement && el.type === 'password'"))
        {
            throw new BrowserBlockedException("Account password requires a password field.");
        }

        // Native Playwright traces contain DOM snapshots and raw request bodies.
        if (!session.TracingStopped)
        {
            await session.Context.Tracing.StopAsync();
            session.TracingStopped = true;
        }
        session.UsesAccount = true;
        await locator.EvaluateAsync("el => el.style.setProperty('-webkit-text-security','disc','important')");
        session.LoginAccountId = account.Id;
        if (parts[^1] == "username") { return account.Username; }
        session.LoginAccountName = account.Name;
        session.LoginUrl = target.Url;
        return account.Password;
    }

    private static async Task ExecuteAssertionAsync(
        RoleSession session,
        BrowserStep assertion,
        HashSet<string> knownSecrets,
        CancellationToken ct)
    {
        var action = assertion.Action.Trim().ToLowerInvariant();
        var deadline = Stopwatch.StartNew();
        string lastMismatch = "Assertion did not match before timeout.";

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            session.ThrowIfCrashed();
            session.ThrowIfUnsafeNavigation();

            switch (action)
            {
                case "url":
                {
                    var actualUrl = session.Page.Url;
                    if (BrowserSafety.UrlMatches(actualUrl, assertion.Value!))
                    {
                        return;
                    }

                    lastMismatch = $"Expected URL '{assertion.Value}', actual was '{BrowserSafety.SanitizeUrlForLogs(actualUrl, knownSecrets)}'.";
                    break;
                }
                case "text":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 1)
                    {
                        var actualText = (await RunCancellableAsync(locator.InnerTextAsync(new LocatorInnerTextOptions { Timeout = 1000 }), ct)).Trim();
                        if (actualText.Contains(assertion.Value!, StringComparison.Ordinal))
                        {
                            return;
                        }

                        lastMismatch = $"Expected text containing '{assertion.Value}', actual was '{BrowserSafety.Redact(actualText, knownSecrets)}'.";
                    }
                    else
                    {
                        lastMismatch = $"Locator '{assertion.Locator}' matched 0 elements.";
                    }
                    break;
                }
                case "visible":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 1 && await RunCancellableAsync(locator.IsVisibleAsync(), ct))
                    {
                        return;
                    }

                    lastMismatch = count == 0
                        ? $"Locator '{assertion.Locator}' matched 0 elements (expected visible)."
                        : $"Locator '{assertion.Locator}' was not visible.";
                    break;
                }
                case "hidden":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 0 || !await RunCancellableAsync(locator.IsVisibleAsync(), ct))
                    {
                        return;
                    }

                    lastMismatch = $"Locator '{assertion.Locator}' was visible (expected hidden).";
                    break;
                }
                case "count":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var actualCount = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (actualCount == assertion.Count!.Value)
                    {
                        return;
                    }

                    lastMismatch = $"Expected count {assertion.Count.Value} for '{assertion.Locator}', actual was {actualCount}.";
                    break;
                }
                case "enabled":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 1 && await RunCancellableAsync(locator.IsEnabledAsync(), ct))
                    {
                        return;
                    }

                    lastMismatch = count == 0
                        ? $"Locator '{assertion.Locator}' matched 0 elements (expected enabled)."
                        : $"Locator '{assertion.Locator}' was disabled (expected enabled).";
                    break;
                }
                case "disabled":
                {
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 1 && await RunCancellableAsync(locator.IsDisabledAsync(), ct))
                    {
                        return;
                    }

                    lastMismatch = count == 0
                        ? $"Locator '{assertion.Locator}' matched 0 elements (expected disabled)."
                        : $"Locator '{assertion.Locator}' was enabled (expected disabled).";
                    break;
                }
                case "checked":
                {
                    var expectedChecked = !string.Equals(assertion.Value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
                    var locator = BrowserSafety.ResolveLocator(session.Page, assertion.Locator!);
                    var count = await RunCancellableAsync(locator.CountAsync(), ct);
                    if (count > 1)
                    {
                        throw new BrowserFailureException(
                            $"Ambiguous locator '{assertion.Locator}' matched {count} elements; expected a single unique element.");
                    }

                    if (count == 1)
                    {
                        var isChecked = await RunCancellableAsync(locator.IsCheckedAsync(), ct);
                        if (isChecked == expectedChecked)
                        {
                            return;
                        }

                        lastMismatch = $"Expected checked={expectedChecked} for '{assertion.Locator}', actual was {isChecked}.";
                    }
                    else
                    {
                        lastMismatch = $"Locator '{assertion.Locator}' matched 0 elements (expected checked={expectedChecked}).";
                    }
                    break;
                }
                default:
                    throw new DomainValidationException($"Unsupported browser assertion '{assertion.Action}'.");
            }

            if (deadline.ElapsedMilliseconds >= AssertionTimeoutMs)
            {
                throw new BrowserFailureException(lastMismatch);
            }

            await Task.Delay(PollDelayMs, ct);
        }
    }

    private static async Task WaitForSingleElementAsync(
        ILocator locator,
        string rawLocator,
        WaitForSelectorState state,
        int timeoutMs,
        CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var count = await RunCancellableAsync(locator.CountAsync(), ct);
            if (count > 1)
            {
                throw new BrowserFailureException(
                    $"Ambiguous locator '{rawLocator}' matched {count} elements; expected a single unique element.");
            }

            if (count == 1)
            {
                var visible = await RunCancellableAsync(locator.IsVisibleAsync(), ct);
                if (state == WaitForSelectorState.Attached ||
                    (state == WaitForSelectorState.Visible && visible) ||
                    (state == WaitForSelectorState.Hidden && !visible))
                {
                    return;
                }
            }

            if (deadline.ElapsedMilliseconds >= timeoutMs)
            {
                throw new BrowserFailureException(
                    count == 0
                        ? $"Locator '{rawLocator}' matched 0 elements within {timeoutMs}ms."
                        : $"Locator '{rawLocator}' did not reach state {state} within {timeoutMs}ms.");
            }

            await Task.Delay(PollDelayMs, ct);
        }
    }

    private async Task<bool> TryCaptureRedactedScreenshotAsync(
        RoleSession session,
        TestRun run,
        RunCase test,
        TestAttempt attempt,
        bool passed,
        HashSet<string> knownSecrets)
    {
        if (session.IsClosed || session.IsCrashed || session.Page.IsClosed)
        {
            AddDiagnostic(attempt, "missing_artifact:screenshot (page closed or crashed before capture).", knownSecrets);
            return false;
        }

        try
        {
            var masks = new List<ILocator>(1 + session.SecretLocators.Count)
            {
                session.Page.Locator(BrowserSafety.SensitiveMaskSelector)
            };
            masks.AddRange(session.SecretLocators);

            var pngBytes = await session.Page.ScreenshotAsync(new PageScreenshotOptions
            {
                Type = ScreenshotType.Png,
                Mask = masks,
                MaskColor = "#111827",
                Timeout = 5_000
            });

            var fileName = passed ? "final.png" : "failure.png";
            await PersistArtifactAsync(
                run, test, attempt,
                kind: "screenshot",
                fileName: fileName,
                contentType: "image/png",
                bytes: pngBytes,
                isSensitive: false,
                redacted: true,
                preview: passed
                    ? "Redacted PNG screenshot captured after final assertion."
                    : "Redacted PNG screenshot captured at failure step.");
            return true;
        }
        catch (Exception ex)
        {
            AddDiagnostic(attempt, $"missing_artifact:screenshot ({ex.Message})", knownSecrets);
            return false;
        }
    }

    private async Task PersistFailureTraceAsync(
        RoleSession session,
        TestRun run,
        RunCase test,
        TestAttempt attempt,
        HashSet<string> knownSecrets)
    {
        var traceTempPath = Path.Combine(session.TempDir, "trace.zip");

        // Stop tracing before closing context so trace.zip is flushed.
        if (!session.TracingStopped)
        {
            try
            {
                await session.Context.Tracing.StopAsync(new TracingStopOptions { Path = traceTempPath });
                session.TracingStopped = true;
            }
            catch (Exception ex)
            {
                session.TracingStopped = true;
                AddDiagnostic(attempt, $"missing_artifact:trace ({ex.Message})", knownSecrets);
            }
        }

        try
        {
            var traceBytes = await File.ReadAllBytesAsync(traceTempPath);
            await PersistArtifactAsync(
                run, test, attempt,
                kind: "trace",
                fileName: "trace.zip",
                contentType: "application/zip",
                bytes: traceBytes,
                isSensitive: true,
                redacted: false,
                preview: "Playwright failure trace (sensitive; excluded from default exports).");
        }
        catch (Exception ex)
        {
            AddDiagnostic(attempt, $"missing_artifact:trace ({ex.Message})", knownSecrets);
        }
    }

    private async Task PersistVideoAsync(
        RoleSession session, TestRun run, RunCase test, TestAttempt attempt, HashSet<string> knownSecrets)
    {
        var videoTempPath = Path.Combine(session.TempDir, "video.webm");
        var video = session.Page.Video;

        // Close page & context first so Playwright finalizes video.webm cleanly.
        await session.CloseAsync();

        if (video is not null)
        {
            try
            {
                await video.SaveAsAsync(videoTempPath);
                if (File.Exists(videoTempPath) && new FileInfo(videoTempPath).Length > 100)
                {
                    var videoBytes = await File.ReadAllBytesAsync(videoTempPath);
                    await PersistArtifactAsync(
                        run, test, attempt,
                        kind: "video",
                        fileName: "video.webm",
                        contentType: "video/webm",
                        bytes: videoBytes,
                        isSensitive: true,
                        redacted: false,
                        preview: "Playwright video (sensitive; excluded from default exports).");
                }
                else
                {
                    AddDiagnostic(attempt, "missing_artifact:video (video file not produced).", knownSecrets);
                }
            }
            catch (Exception ex)
            {
                AddDiagnostic(attempt, $"missing_artifact:video ({ex.Message})", knownSecrets);
            }
        }
        else
        {
            AddDiagnostic(attempt, "missing_artifact:video (video recorder unavailable).", knownSecrets);
        }
    }

    private async Task PersistArtifactAsync(
        TestRun run,
        RunCase test,
        TestAttempt attempt,
        string kind,
        string fileName,
        string contentType,
        byte[] bytes,
        bool isSensitive,
        bool redacted,
        string preview)
    {
        var artifactId = $"art-{Guid.NewGuid():N}";
        var relativePath = await store.WriteArtifactFileAtomicAsync(
            run.ProjectId,
            run.RunId,
            "browser",
            test.CaseId,
            attempt.AttemptNumber,
            artifactId,
            fileName,
            bytes,
            CancellationToken.None);

        attempt.Artifacts.Add(new EvidenceArtifact
        {
            ArtifactId = artifactId,
            RunId = run.RunId,
            CaseId = test.CaseId,
            AttemptId = attempt.AttemptId,
            Kind = kind,
            FileName = fileName,
            ContentType = contentType,
            RelativePath = relativePath,
            SizeBytes = bytes.LongLength,
            Sha256 = PathSafety.ComputeSha256Hex(bytes),
            IsSensitive = isSensitive,
            Redacted = redacted,
            Preview = preview
        });
    }

    private static void ValidatePageDefinition(PageDefinition page)
    {
        BrowserSafety.ValidateRegisteredPageUrl(page.Url);
        if (!string.IsNullOrWhiteSpace(page.ProfileName))
        {
            PathSafety.ValidateSafeId(page.ProfileName, nameof(page.ProfileName));
        }

        if (!string.IsNullOrWhiteSpace(page.ReadyCondition))
        {
            BrowserSafety.ParseLocator(page.ReadyCondition);
        }
    }

    private static void ValidateStep(
        BrowserStep step,
        bool allowInteractions,
        IReadOnlyList<PageDefinition> pages,
        HashSet<string> allowedOrigins,
        ref string currentRole,
        string label)
    {
        if (string.IsNullOrWhiteSpace(step.Action))
        {
            throw new DomainValidationException($"Browser {label} is missing an action.");
        }

        var action = step.Action.Trim().ToLowerInvariant();
        if (!BrowserSafety.IsKnownAction(action))
        {
            throw new DomainValidationException($"Browser {label} uses unsupported action '{step.Action}'.");
        }

        if (!allowInteractions && !BrowserSafety.IsAssertionAction(action))
        {
            throw new DomainValidationException(
                $"Browser {label} uses non-assertion action '{step.Action}' inside Assertions.");
        }

        switch (action)
        {
            case "open":
            {
                var targetPageId = PathSafety.ValidateSafeId(step.PageId, nameof(step.PageId));
                var targetRole = string.IsNullOrWhiteSpace(step.Role)
                    ? currentRole
                    : BrowserSafety.NormalizeRole(step.Role);
                var targetPage = BrowserSafety.FindPage(pages, targetPageId, targetRole)
                    ?? throw new DomainValidationException(
                        $"Browser {label} references unregistered page '{targetPageId}' for role '{targetRole}'.");
                ValidatePageDefinition(targetPage);
                currentRole = targetRole;
                break;
            }
            case "fill":
            {
                BrowserSafety.ParseLocator(step.Locator);
                var hasValue = step.Value is not null;
                var hasSecret = !string.IsNullOrWhiteSpace(step.SecretRef);
                if (hasValue == hasSecret)
                {
                    throw new DomainValidationException(
                        $"Browser {label} (fill) requires exactly one of Value or SecretRef.");
                }

                if (hasSecret)
                {
                    PathSafety.ValidateSafeId(step.SecretRef, nameof(step.SecretRef));
                }
                break;
            }
            case "click":
            case "visible":
            case "hidden":
            case "enabled":
            case "disabled":
                BrowserSafety.ParseLocator(step.Locator);
                break;
            case "select":
                BrowserSafety.ParseLocator(step.Locator);
                if (step.Value is null)
                {
                    throw new DomainValidationException($"Browser {label} (select) requires Value.");
                }
                break;
            case "press":
                if (string.IsNullOrWhiteSpace(step.Value))
                {
                    throw new DomainValidationException($"Browser {label} (press) requires a key name in Value.");
                }

                if (!string.IsNullOrWhiteSpace(step.Locator))
                {
                    BrowserSafety.ParseLocator(step.Locator);
                }
                break;
            case "url":
                BrowserSafety.ValidateUrlAssertionValue(step.Value, allowedOrigins);
                break;
            case "text":
                BrowserSafety.ParseLocator(step.Locator);
                if (string.IsNullOrEmpty(step.Value))
                {
                    throw new DomainValidationException($"Browser {label} (text) requires non-empty Value.");
                }
                break;
            case "count":
                BrowserSafety.ParseLocator(step.Locator);
                if (step.Count is null || step.Count < 0)
                {
                    throw new DomainValidationException($"Browser {label} (count) requires Count >= 0.");
                }
                break;
            case "checked":
                BrowserSafety.ParseLocator(step.Locator);
                if (!string.IsNullOrWhiteSpace(step.Value) &&
                    !string.Equals(step.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(step.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    throw new DomainValidationException(
                        $"Browser {label} (checked) Value must be 'true', 'false', or omitted.");
                }
                break;
        }
    }

    private static void VerifyCurrentPageOrigin(IPage page, HashSet<string> allowedOrigins, HashSet<string> knownSecrets)
    {
        if (string.Equals(page.Url, "about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!BrowserSafety.TryValidateAllowedUrl(page.Url, allowedOrigins, out _, out var reason))
        {
            throw new BrowserFailureException(
                $"Blocked unsafe page URL {BrowserSafety.SanitizeUrlForLogs(page.Url, knownSecrets)}: {reason}.");
        }
    }

    private static string BuildReproduction(RunCase test)
    {
        var lines = new List<string> { $"open page={test.PageId} role={BrowserSafety.NormalizeRole(test.Role)}" };
        lines.AddRange(test.Steps.Select(BrowserSafety.FormatStepForLog));
        lines.AddRange(test.Assertions.Select(BrowserSafety.FormatStepForLog));
        return string.Join(" -> ", lines);
    }

    private static void AddDiagnostic(TestAttempt attempt, string message, HashSet<string> knownSecrets)
    {
        var redacted = BrowserSafety.Redact(message, knownSecrets);
        if (!string.IsNullOrWhiteSpace(redacted))
        {
            attempt.Diagnostics.Add(redacted);
        }
    }

    private static async Task SafeAbortAsync(IRoute route)
    {
        try
        {
            await route.AbortAsync("blockedbyclient");
        }
        catch
        {
            // Ignore errors if request/context already closed.
        }
    }

    private static async Task CloseAllSessionsAsync(Dictionary<(string Role, string Profile), RoleSession> sessions)
    {
        foreach (var session in sessions.Values)
        {
            await session.CloseAndCleanupAsync();
        }

        sessions.Clear();
    }

    private static async Task RunCancellableAsync(Task task, CancellationToken ct)
    {
        if (!ct.CanBeCanceled)
        {
            await task;
            return;
        }

        await task.WaitAsync(ct);
    }

    private static async Task<T> RunCancellableAsync<T>(Task<T> task, CancellationToken ct)
    {
        if (!ct.CanBeCanceled)
        {
            return await task;
        }

        return await task.WaitAsync(ct);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup locks.
        }
    }

    private sealed class RoleSession(string role, IBrowserContext context, string tempDir)
    {
        private string? _navigationSafetyError;

        public string Role { get; } = role;
        public PageDefinition Definition { get; set; } = null!;
        public bool UsesAccount { get; set; }
        public string? LoginAccountId { get; set; }
        public string? LoginAccountName { get; set; }
        public string? LoginUrl { get; set; }
        public bool LoginSubmitted { get; set; }
        public IBrowserContext Context { get; } = context;
        public string TempDir { get; } = tempDir;
        public IPage Page { get; private set; } = null!;
        public List<ILocator> SecretLocators { get; } = [];
        public bool TracingStopped { get; set; }
        public bool IsClosed { get; private set; }
        public bool IsCrashed { get; private set; }

        public void AttachPage(IPage page) => Page = page;
        public void MarkCrashed() => IsCrashed = true;
        public void ClearNavigationSafetyError() => Volatile.Write(ref _navigationSafetyError, null);
        public void SetNavigationSafetyError(string message) => Interlocked.CompareExchange(ref _navigationSafetyError, message, null);

        public void ThrowIfCrashed()
        {
            if (IsCrashed || (Page is not null && Page.IsClosed))
            {
                throw new BrowserFailureException("Browser page crashed or closed unexpectedly.");
            }
        }

        public void ThrowIfUnsafeNavigation()
        {
            var err = Volatile.Read(ref _navigationSafetyError);
            if (err is not null)
            {
                throw new BrowserFailureException(err);
            }
        }

        public async Task CloseAsync()
        {
            if (IsClosed)
            {
                return;
            }

            IsClosed = true;
            if (!TracingStopped)
            {
                try
                {
                    await Context.Tracing.StopAsync();
                }
                catch
                {
                    // Ignore teardown errors.
                }

                TracingStopped = true;
            }

            if (Page is not null && !Page.IsClosed)
            {
                try
                {
                    await Page.CloseAsync();
                }
                catch
                {
                    // Ignore teardown errors.
                }
            }

            try
            {
                await Context.CloseAsync();
            }
            catch
            {
                // Ignore teardown errors.
            }
        }

        public async Task CloseAndCleanupAsync()
        {
            await CloseAsync();
            TryDeleteDirectory(TempDir);
        }
    }

    private sealed class BrowserFailureException(string message) : Exception(message);
    private sealed class BrowserBlockedException(string message) : Exception(message);
}
