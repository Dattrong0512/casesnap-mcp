using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CaseSnap.Server.Models;
using Microsoft.Playwright;

namespace CaseSnap.Server.Services;

internal sealed record ScannedDomComponent(
    string StableId,
    string Name,
    string UiRole,
    string Locator,
    string NormalizedText,
    string ContentHash);

internal sealed record PageScanResult(
    bool Succeeded,
    List<ScannedDomComponent> Components,
    string? Error);

internal sealed partial class ContextDomScanner : IAsyncDisposable
{
    private const string ProfileHeader = "CASESNAP-PROFILE-V1:";
    private readonly string _profilesRoot;
    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?)?\b", RegexOptions.Compiled)]
    private static partial Regex IsoTimestampRegex();

    [GeneratedRegex(@"\b\d{1,2}:\d{2}(?::\d{2})?(?:\s?[APap][Mm])?\b", RegexOptions.Compiled)]
    private static partial Regex TimeOfDayRegex();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.Compiled)]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"^(?:css|sc|jsx|emotion|tw|chakra|mui|ant|ng|v)[-_][a-zA-Z0-9]{4,}$", RegexOptions.Compiled)]
    private static partial Regex DynamicClassRegex();

    private const string ExtractDomScript = """
        () => {
          const isVisible = (el) => {
            if (!el || el.nodeType !== 1) return false;
            const style = window.getComputedStyle(el);
            if (!style || style.display === 'none' || style.visibility === 'hidden') return false;
            if (el.hasAttribute('hidden') || el.getAttribute('aria-hidden') === 'true') return false;
            return true;
          };

          const getLabelText = (el) => {
            const ariaLabel = el.getAttribute('aria-label');
            if (ariaLabel && ariaLabel.trim()) return ariaLabel.trim();
            const labelledBy = el.getAttribute('aria-labelledby');
            if (labelledBy) {
              const txt = labelledBy.split(/\s+/)
                .map(id => document.getElementById(id)?.innerText?.trim() || '')
                .filter(Boolean).join(' ');
              if (txt) return txt;
            }
            if (el.id) {
              const lbl = document.querySelector(`label[for="${CSS.escape(el.id)}"]`);
              if (lbl && lbl.innerText.trim()) return lbl.innerText.trim();
            }
            const wrapLabel = el.closest('label');
            if (wrapLabel) {
              const clone = wrapLabel.cloneNode(true);
              clone.querySelectorAll('input,select,textarea,button').forEach(n => n.remove());
              const t = (clone.textContent || '').trim();
              if (t) return t;
            }
            const ph = el.getAttribute('placeholder');
            if (ph && ph.trim()) return ph.trim();
            const title = el.getAttribute('title');
            if (title && title.trim()) return title.trim();
            const tag = el.tagName.toLowerCase();
            if (tag !== 'input' && tag !== 'textarea' && tag !== 'select') {
              const txt = (el.innerText || el.textContent || '').trim();
              if (txt) return txt.slice(0, 160);
            }
            return (el.getAttribute('name') || '').trim();
          };

          const getParentRegion = (el) => {
            let cur = el.parentElement;
            while (cur && cur !== document.body) {
              const tag = cur.tagName.toLowerCase();
              const role = (cur.getAttribute('role') || '').toLowerCase();
              if (['form', 'dialog', 'table', 'nav', 'main', 'section', 'aside'].includes(tag) ||
                  ['form', 'dialog', 'table', 'navigation', 'menu', 'region', 'main'].includes(role)) {
                const name = cur.getAttribute('aria-label') ||
                  cur.querySelector(':scope > h1, :scope > h2, :scope > h3, :scope > legend, :scope > caption')?.innerText?.trim() ||
                  cur.getAttribute('data-testid') ||
                  cur.id ||
                  role || tag;
                return `${role || tag}:${name}`.slice(0, 100);
              }
              cur = cur.parentElement;
            }
            return 'page';
          };

          const inferRole = (el) => {
            const explicit = (el.getAttribute('role') || '').toLowerCase();
            if (explicit) return explicit;
            const tag = el.tagName.toLowerCase();
            if (tag === 'button') return 'button';
            if (tag === 'a') return 'link';
            if (tag === 'select') return 'combobox';
            if (tag === 'textarea') return 'textbox';
            if (tag === 'form') return 'form';
            if (tag === 'dialog') return 'dialog';
            if (tag === 'table') return 'table';
            if (tag === 'nav') return 'navigation';
            if (tag === 'input') {
              const t = (el.getAttribute('type') || 'text').toLowerCase();
              if (t === 'checkbox') return 'checkbox';
              if (t === 'radio') return 'radio';
              if (t === 'submit' || t === 'button' || t === 'reset') return 'button';
              return 'textbox';
            }
            if (tag === 'h1' || tag === 'h2' || tag === 'h3') return 'heading';
            return tag;
          };

          const selector = [
            'input:not([type="hidden"])',
            'textarea',
            'select',
            'button',
            'a[href]',
            '[role="button"]',
            '[role="textbox"]',
            '[role="combobox"]',
            '[role="checkbox"]',
            '[role="radio"]',
            '[role="tab"]',
            '[role="menuitem"]',
            '[role="alert"]',
            '[role="dialog"]',
            'dialog',
            '[data-testid]'
          ].join(',');

          const seen = new Set();
          const items = [];
          for (const el of document.querySelectorAll(selector)) {
            if (seen.has(el) || !isVisible(el)) continue;
            seen.add(el);
            const tag = el.tagName.toLowerCase();
            const uiRole = inferRole(el);
            const controlType = (el.getAttribute('type') || (tag === 'select' ? 'select' : tag)).toLowerCase();
            const testId = (el.getAttribute('data-testid') || '').trim();
            const nameAttr = (el.getAttribute('name') || '').trim();
            const idAttr = (el.id || '').trim();
            const label = getLabelText(el);
            const hasExplicitLabel = Boolean(
              el.getAttribute('aria-label') ||
              (el.id && document.querySelector(`label[for="${CSS.escape(el.id)}"]`)) ||
              el.closest('label')
            );
            const constraints = [];
            if (el.hasAttribute('required') || el.getAttribute('aria-required') === 'true') constraints.push('required');
            if (el.hasAttribute('disabled') || el.getAttribute('aria-disabled') === 'true') constraints.push('disabled');
            if (el.hasAttribute('readonly')) constraints.push('readonly');
            for (const attr of ['min', 'max', 'minlength', 'maxlength', 'pattern']) {
              const v = el.getAttribute(attr);
              if (v !== null && v !== '') constraints.push(`${attr}=${v}`);
            }
            const actions = [];
            if (uiRole === 'textbox') actions.push('fill');
            else if (uiRole === 'combobox') actions.push('select');
            else if (['button', 'link', 'checkbox', 'radio', 'tab', 'menuitem'].includes(uiRole)) actions.push('click');
            else actions.push('visible');

            items.push({
              tag,
              uiRole,
              controlType,
              parentRegion: getParentRegion(el),
              label,
              hasExplicitLabel,
              testId,
              nameAttr,
              idAttr,
              constraints,
              actions
            });
          }
          return items;
        }
        """;

    public ContextDomScanner(string dataRoot)
    {
        _profilesRoot = Path.Combine(dataRoot, "profiles");
        Directory.CreateDirectory(_profilesRoot);
    }

    public async Task<string> SaveProtectedProfileAsync(
        string projectId,
        string role,
        string? profileName,
        string storageStateJson,
        CancellationToken ct = default)
    {
        var path = ResolveProfilePath(projectId, role, profileName, ".profile");
        var key = await GetOrCreateProfileKeyAsync(ct);

        var plaintext = Encoding.UTF8.GetBytes(storageStateJson);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[plaintext.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        var payload = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, payload, nonce.Length + tag.Length, ciphertext.Length);

        var encoded = ProfileHeader + Convert.ToBase64String(payload);
        var tmp = PathSafety.EnsurePathInsideRoot(_profilesRoot, $"{path}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(tmp, encoded, Encoding.UTF8, ct);
        File.Move(tmp, path, overwrite: true);
        TryRestrictPermissions(path);
        return path;
    }

    public async Task<string?> LoadProtectedProfileJsonAsync(
        string projectId,
        string role,
        string? profileName,
        CancellationToken ct = default)
    {
        var encryptedPath = ResolveProfilePath(projectId, role, profileName, ".profile");
        if (File.Exists(encryptedPath))
        {
            var raw = (await File.ReadAllTextAsync(encryptedPath, Encoding.UTF8, ct)).Trim();
            if (!raw.StartsWith(ProfileHeader, StringComparison.Ordinal))
            {
                throw new DomainValidationException("Corrupted protected role profile format.");
            }

            var payload = Convert.FromBase64String(raw[ProfileHeader.Length..]);
            if (payload.Length < 28)
            {
                throw new DomainValidationException("Truncated protected role profile.");
            }

            var key = await GetOrCreateProfileKeyAsync(ct);
            var nonce = payload.AsSpan(0, 12);
            var tag = payload.AsSpan(12, 16);
            var ciphertext = payload.AsSpan(28);
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
            return Encoding.UTF8.GetString(plaintext);
        }

        var plainFallback = ResolveProfilePath(projectId, role, profileName, ".json");
        if (File.Exists(plainFallback))
        {
            return await File.ReadAllTextAsync(plainFallback, Encoding.UTF8, ct);
        }

        return null;
    }

    public async Task<PageScanResult> ScanPageAsync(
        PageDefinition pageDef,
        HashSet<string> allowedOrigins,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(pageDef.Url, UriKind.Absolute, out var targetUri) ||
            (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps))
        {
            return new PageScanResult(false, [], $"Invalid URL '{pageDef.Url}' for page '{pageDef.PageId}'.");
        }

        var targetOrigin = targetUri.GetLeftPart(UriPartial.Authority);
        if (!allowedOrigins.Contains(targetOrigin))
        {
            return new PageScanResult(false, [], $"Page '{pageDef.PageId}' URL origin '{targetOrigin}' is outside allowed origins.");
        }

        string? storageStateJson = null;
        try
        {
            storageStateJson = await LoadProtectedProfileJsonAsync(pageDef.ProjectId, pageDef.Role, pageDef.ProfileName, ct);
        }
        catch (Exception ex)
        {
            return new PageScanResult(false, [], $"Failed to load role profile for '{pageDef.PageId}' ({pageDef.Role}): {ex.Message}");
        }

        await _browserLock.WaitAsync(ct);
        IBrowserContext? context = null;
        try
        {
            var browser = await EnsureBrowserLockedAsync();
            var ctxOptions = new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
                IgnoreHTTPSErrors = false
            };
            if (!string.IsNullOrWhiteSpace(storageStateJson))
            {
                ctxOptions.StorageState = storageStateJson;
            }

            // Always create an isolated context per page + role so cookies/storage never leak across roles.
            context = await browser.NewContextAsync(ctxOptions);

            string? blockedOriginUrl = null;
            await context.RouteAsync("**/*", async route =>
            {
                var reqUrl = route.Request.Url;
                if (Uri.TryCreate(reqUrl, UriKind.Absolute, out var u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    var reqOrigin = u.GetLeftPart(UriPartial.Authority);
                    if (route.Request.IsNavigationRequest && !allowedOrigins.Contains(reqOrigin))
                    {
                        blockedOriginUrl ??= reqUrl;
                        await route.AbortAsync("blockedbyclient");
                        return;
                    }
                }
                await route.ContinueAsync();
            });

            var page = await context.NewPageAsync();
            IResponse? response;
            try
            {
                response = await page.GotoAsync(pageDef.Url, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 15000
                });
            }
            catch (PlaywrightException ex)
            {
                if (blockedOriginUrl is not null)
                {
                    return new PageScanResult(false, [], $"Blocked out-of-origin redirect to '{blockedOriginUrl}' on page '{pageDef.PageId}'.");
                }
                return new PageScanResult(false, [], $"Navigation failed for '{pageDef.PageId}': {ex.Message}");
            }

            if (blockedOriginUrl is not null)
            {
                return new PageScanResult(false, [], $"Blocked out-of-origin redirect to '{blockedOriginUrl}' on page '{pageDef.PageId}'.");
            }

            if (response is null || response.Status >= 400)
            {
                var status = response?.Status ?? 0;
                return new PageScanResult(false, [], $"HTTP {status} while scanning page '{pageDef.PageId}'.");
            }

            var finalUrl = page.Url;
            if (!Uri.TryCreate(finalUrl, UriKind.Absolute, out var finalUri) ||
                !allowedOrigins.Contains(finalUri.GetLeftPart(UriPartial.Authority)))
            {
                return new PageScanResult(false, [], $"Final URL '{finalUrl}' escaped allowed origins on page '{pageDef.PageId}'.");
            }

            if (!IsGuestLikeRole(pageDef.Role) &&
                !LooksLikeLoginPath(targetUri.AbsolutePath) &&
                LooksLikeLoginPath(finalUri.AbsolutePath))
            {
                return new PageScanResult(false, [], $"Authenticated role '{pageDef.Role}' redirected to login '{finalUri.AbsolutePath}' on page '{pageDef.PageId}'.");
            }

            if (!string.IsNullOrWhiteSpace(pageDef.ReadyCondition))
            {
                try
                {
                    var readyLocator = ResolveLocator(page, pageDef.ReadyCondition);
                    await readyLocator.First.WaitForAsync(new LocatorWaitForOptions
                    {
                        State = WaitForSelectorState.Visible,
                        Timeout = 5000
                    });
                }
                catch (Exception ex)
                {
                    return new PageScanResult(false, [], $"ReadyCondition '{pageDef.ReadyCondition}' not met for '{pageDef.PageId}': {ex.Message}");
                }
            }

            var rawJson = await page.EvaluateAsync<JsonElement>(ExtractDomScript);
            var components = NormalizeExtractedDom(rawJson);
            return new PageScanResult(true, components, null);
        }
        finally
        {
            if (context is not null)
            {
                try { await context.CloseAsync(); } catch { }
            }
            _browserLock.Release();
        }
    }

    private async Task<IBrowser> EnsureBrowserLockedAsync()
    {
        if (_browser is { IsConnected: true })
        {
            return _browser;
        }

        _playwright ??= await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
        return _browser;
    }

    private static ILocator ResolveLocator(IPage page, string syntax)
    {
        var s = syntax.Trim();
        if (s.StartsWith("testid:", StringComparison.OrdinalIgnoreCase))
            return page.GetByTestId(s["testid:".Length..].Trim());
        if (s.StartsWith("label:", StringComparison.OrdinalIgnoreCase))
            return page.GetByLabel(s["label:".Length..].Trim());
        if (s.StartsWith("text:", StringComparison.OrdinalIgnoreCase))
            return page.GetByText(s["text:".Length..].Trim());
        if (s.StartsWith("css:", StringComparison.OrdinalIgnoreCase))
            return page.Locator(s["css:".Length..].Trim());
        if (s.StartsWith("role:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = s["role:".Length..].Split(':', 2);
            if (Enum.TryParse<AriaRole>(parts[0].Trim(), ignoreCase: true, out var ariaRole))
            {
                var name = parts.Length > 1 ? parts[1].Trim() : null;
                return string.IsNullOrWhiteSpace(name)
                    ? page.GetByRole(ariaRole)
                    : page.GetByRole(ariaRole, new PageGetByRoleOptions { Name = name });
            }
        }
        return page.Locator(s);
    }

    private static List<ScannedDomComponent> NormalizeExtractedDom(JsonElement array)
    {
        var result = new List<ScannedDomComponent>();
        if (array.ValueKind != JsonValueKind.Array) return result;

        var usedStableIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var el in array.EnumerateArray())
        {
            var tag = GetStr(el, "tag");
            var uiRole = GetStr(el, "uiRole");
            var controlType = GetStr(el, "controlType");
            var parentRegion = NormalizeDynamicText(GetStr(el, "parentRegion"));
            var rawLabel = GetStr(el, "label");
            var normalizedLabel = NormalizeDynamicText(rawLabel);
            var hasExplicitLabel = el.TryGetProperty("hasExplicitLabel", out var hel) && hel.GetBoolean();
            var testId = GetStr(el, "testId");
            var nameAttr = GetStr(el, "nameAttr");
            var idAttr = CleanStableIdAttr(GetStr(el, "idAttr"));

            var constraints = el.TryGetProperty("constraints", out var cEl) && cEl.ValueKind == JsonValueKind.Array
                ? cEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : [];
            var actions = el.TryGetProperty("actions", out var aEl) && aEl.ValueKind == JsonValueKind.Array
                ? aEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : [];

            if (string.IsNullOrWhiteSpace(normalizedLabel) && string.IsNullOrWhiteSpace(testId) && string.IsNullOrWhiteSpace(nameAttr))
            {
                continue;
            }

            // Build preferred locator (testid > label > role > text > css)
            var locator = BuildLocator(testId, hasExplicitLabel, normalizedLabel, uiRole, nameAttr, idAttr, tag);

            // Build stable semantic ID: prefer name/id so label edits update the same component,
            // and prefer semantic role+label over testid so testid-only locator swaps keep the same component & vector.
            string baseStableId;
            if (!string.IsNullOrWhiteSpace(nameAttr))
            {
                baseStableId = $"{parentRegion}|{uiRole}|name:{nameAttr}";
            }
            else if (!string.IsNullOrWhiteSpace(idAttr))
            {
                baseStableId = $"{parentRegion}|{uiRole}|id:{idAttr}";
            }
            else if (!string.IsNullOrWhiteSpace(normalizedLabel))
            {
                baseStableId = $"{parentRegion}|{uiRole}|{controlType}|{normalizedLabel}";
            }
            else
            {
                baseStableId = $"{parentRegion}|{uiRole}|testid:{testId}";
            }

            usedStableIds.TryGetValue(baseStableId, out var count);
            usedStableIds[baseStableId] = count + 1;
            var stableId = count == 0 ? baseStableId : $"{baseStableId}#{count + 1}";

            var displayName = !string.IsNullOrWhiteSpace(normalizedLabel)
                ? normalizedLabel
                : (!string.IsNullOrWhiteSpace(nameAttr) ? nameAttr : testId);

            // Semantic normalized text intentionally excludes locator/testId so locator-only changes reuse the cached vector.
            var normalizedText = string.Join(" | ", new[]
            {
                $"region:{parentRegion}",
                $"label:{displayName}",
                $"role:{uiRole}",
                $"type:{controlType}",
                constraints.Count > 0 ? $"constraints:{string.Join(",", constraints)}" : "",
                actions.Count > 0 ? $"actions:{string.Join(",", actions)}" : ""
            }.Where(x => !string.IsNullOrEmpty(x)));

            var (safeNormalized, _) = PathSafety.RedactSensitiveText(normalizedText);
            var contentHash = PathSafety.ComputeSha256Hex(safeNormalized);

            result.Add(new ScannedDomComponent(
                stableId,
                displayName,
                uiRole,
                locator,
                safeNormalized,
                contentHash));
        }

        return result;
    }

    private static string BuildLocator(
        string testId,
        bool hasExplicitLabel,
        string label,
        string uiRole,
        string nameAttr,
        string idAttr,
        string tag)
    {
        if (!string.IsNullOrWhiteSpace(testId))
            return $"testid:{testId}";
        if (hasExplicitLabel && !string.IsNullOrWhiteSpace(label))
            return $"label:{label}";
        if (uiRole is "button" or "link" or "checkbox" or "radio" or "combobox" or "textbox" or "tab" or "menuitem" &&
            !string.IsNullOrWhiteSpace(label))
            return $"role:{uiRole}:{label}";
        if (!string.IsNullOrWhiteSpace(label))
            return $"text:{label}";
        if (!string.IsNullOrWhiteSpace(idAttr))
            return $"css:#{idAttr}";
        if (!string.IsNullOrWhiteSpace(nameAttr))
            return $"css:{tag}[name=\"{nameAttr}\"]";
        return $"css:{tag}";
    }

    public static string NormalizeDynamicText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var s = IsoTimestampRegex().Replace(input, "");
        s = TimeOfDayRegex().Replace(s, "");
        s = UuidRegex().Replace(s, "");
        var (redacted, _) = PathSafety.RedactSensitiveText(s);
        s = MultiSpaceRegex().Replace(redacted, " ").Trim();
        return s;
    }

    private static string CleanStableIdAttr(string idAttr)
    {
        if (string.IsNullOrWhiteSpace(idAttr)) return string.Empty;
        if (UuidRegex().IsMatch(idAttr) || DynamicClassRegex().IsMatch(idAttr)) return string.Empty;
        return idAttr;
    }

    private static bool IsGuestLikeRole(string role) =>
        string.IsNullOrWhiteSpace(role) ||
        role.Equals("guest", StringComparison.OrdinalIgnoreCase) ||
        role.Equals("default", StringComparison.OrdinalIgnoreCase) ||
        role.Equals("anonymous", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeLoginPath(string path) =>
        path.Contains("/login", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/signin", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/sign-in", StringComparison.OrdinalIgnoreCase);

    private static string GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private string ResolveProfilePath(string projectId, string role, string? profileName, string ext)
    {
        var safeProj = PathSafety.ValidateSafeId(projectId, nameof(projectId));
        var safeRole = PathSafety.ValidateSafeId(string.IsNullOrWhiteSpace(role) ? "default" : role, nameof(role));
        var safeProfile = string.IsNullOrWhiteSpace(profileName)
            ? "default"
            : PathSafety.ValidateSafeId(profileName, nameof(profileName));

        Directory.CreateDirectory(_profilesRoot);
        var fileName = $"{safeProj}__{safeRole}__{safeProfile}{ext}";
        return PathSafety.EnsurePathInsideRoot(_profilesRoot, Path.Combine(_profilesRoot, fileName));
    }

    private async Task<byte[]> GetOrCreateProfileKeyAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_profilesRoot);
        var keyPath = PathSafety.EnsurePathInsideRoot(_profilesRoot, Path.Combine(_profilesRoot, ".profile.key"));
        if (File.Exists(keyPath))
        {
            var existing = await File.ReadAllBytesAsync(keyPath, ct);
            if (existing.Length == 32) return existing;
        }

        var key = RandomNumberGenerator.GetBytes(32);
        var tmp = PathSafety.EnsurePathInsideRoot(_profilesRoot, $"{keyPath}.{Guid.NewGuid():N}.tmp");
        await File.WriteAllBytesAsync(tmp, key, ct);
        File.Move(tmp, keyPath, overwrite: true);
        TryRestrictPermissions(keyPath);
        return key;
    }

    private static void TryRestrictPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _browserLock.WaitAsync();
        try
        {
            if (_browser is not null)
            {
                try { await _browser.CloseAsync(); } catch { }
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
}
