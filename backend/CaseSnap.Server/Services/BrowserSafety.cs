using System.Text.Json;
using System.Text.RegularExpressions;
using CaseSnap.Server.Models;
using Microsoft.Playwright;

namespace CaseSnap.Server.Services;

public readonly record struct ParsedLocator(
    string Kind,
    string Value,
    AriaRole? AriaRole = null,
    string? Name = null);

public static partial class BrowserSafety
{
    public const string SensitiveMaskSelector =
        "input[type='password'], input[autocomplete*='password' i], input[autocomplete*='one-time-code' i], " +
        "input[name*='secret' i], input[name*='token' i], input[name*='api_key' i], input[name*='apikey' i], " +
        "[data-sensitive='true'], [data-casesnap-redact]";

    private static readonly HashSet<string> InteractionActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "fill", "click", "select", "press"
    };

    private static readonly HashSet<string> AssertionActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "text", "visible", "hidden", "count", "enabled", "disabled", "checked"
    };

    private static readonly Regex UrlUserInfoRegex = CreateUrlUserInfoRegex();

    [GeneratedRegex(@"(?i)(https?://)([^/\s@]+)@", RegexOptions.Compiled)]
    private static partial Regex CreateUrlUserInfoRegex();

    public static bool IsInteractionAction(string? action) =>
        !string.IsNullOrWhiteSpace(action) && InteractionActions.Contains(action.Trim());

    public static bool IsAssertionAction(string? action) =>
        !string.IsNullOrWhiteSpace(action) && AssertionActions.Contains(action.Trim());

    public static bool IsKnownAction(string? action) =>
        IsInteractionAction(action) || IsAssertionAction(action);

    public static string NormalizeRole(string? role) =>
        string.IsNullOrWhiteSpace(role) ? "default" : role.Trim();

    public static bool IsLocalhostDevelopmentUrl(string? rawUrl)
    {
        return Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static PageDefinition? FindPage(IReadOnlyList<PageDefinition> pages, string pageId, string role)
    {
        var normalizedRole = NormalizeRole(role);
        return pages.FirstOrDefault(p =>
            string.Equals(p.PageId, pageId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(NormalizeRole(p.Role), normalizedRole, StringComparison.OrdinalIgnoreCase));
    }

    public static Uri ValidateRegisteredPageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new DomainValidationException("Registered page URL is required.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            throw new DomainValidationException($"Registered page URL '{url}' must be an absolute HTTP/HTTPS URL.");
        }

        if (!IsAllowedScheme(uri))
        {
            throw new DomainValidationException($"Registered page URL scheme '{uri.Scheme}' is not allowed; only http and https are permitted.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new DomainValidationException("Registered page URL must not contain embedded credentials.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new DomainValidationException("Registered page URL must contain a valid host.");
        }

        return uri;
    }

    public static string GetCanonicalOrigin(Uri uri)
    {
        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.IdnHost.ToLowerInvariant();
        return uri.IsDefaultPort ? $"{scheme}://{host}" : $"{scheme}://{host}:{uri.Port}";
    }

    public static HashSet<string> BuildAllowedOrigins(IEnumerable<PageDefinition> pages)
    {
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages)
        {
            if (Uri.TryCreate(page.Url?.Trim(), UriKind.Absolute, out var uri) &&
                IsAllowedScheme(uri) &&
                string.IsNullOrEmpty(uri.UserInfo) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                origins.Add(GetCanonicalOrigin(uri));
            }
        }

        return origins;
    }

    public static bool TryValidateAllowedUrl(
        string? rawUrl,
        IReadOnlySet<string> allowedOrigins,
        out Uri? uri,
        out string reason)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            reason = "empty URL";
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            reason = "malformed URL";
            return false;
        }

        if (!IsAllowedScheme(parsed))
        {
            reason = $"disallowed scheme '{parsed.Scheme}'";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            reason = "embedded credentials in URL";
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host))
        {
            reason = "missing host";
            return false;
        }

        var origin = GetCanonicalOrigin(parsed);
        if (!allowedOrigins.Contains(origin))
        {
            reason = $"origin '{origin}' is outside registered project origins";
            return false;
        }

        uri = parsed;
        reason = string.Empty;
        return true;
    }

    public static bool TryValidateRedirectTarget(
        Uri requestUri,
        string? locationHeader,
        IReadOnlySet<string> allowedOrigins,
        out Uri? targetUri,
        out string reason)
    {
        targetUri = null;
        if (string.IsNullOrWhiteSpace(locationHeader))
        {
            reason = "empty redirect Location header";
            return false;
        }

        if (!Uri.TryCreate(requestUri, locationHeader.Trim(), out var resolved))
        {
            reason = "malformed redirect Location";
            return false;
        }

        return TryValidateAllowedUrl(resolved.AbsoluteUri, allowedOrigins, out targetUri, out reason);
    }

    public static void ValidateUrlAssertionValue(string? value, IReadOnlySet<string> allowedOrigins)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainValidationException("url assertion requires a non-empty value.");
        }

        var trimmed = value.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            throw new DomainValidationException("url assertion value must not contain line breaks.");
        }

        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new DomainValidationException("Protocol-relative URLs are not allowed in url assertions.");
        }

        if (trimmed.StartsWith('/'))
        {
            return;
        }

        if (!TryValidateAllowedUrl(trimmed, allowedOrigins, out _, out var reason))
        {
            throw new DomainValidationException($"Invalid url assertion value '{trimmed}': {reason}.");
        }
    }

    public static bool UrlMatches(string actualPageUrl, string expectedValue)
    {
        if (!Uri.TryCreate(actualPageUrl, UriKind.Absolute, out var actualUri))
        {
            return false;
        }

        var expected = expectedValue.Trim();
        if (expected.StartsWith('/'))
        {
            return expected.Contains('?')
                ? string.Equals(actualUri.PathAndQuery, expected, StringComparison.Ordinal)
                : string.Equals(actualUri.AbsolutePath, expected, StringComparison.Ordinal);
        }

        if (!Uri.TryCreate(expected, UriKind.Absolute, out var expectedUri))
        {
            return false;
        }

        return string.Equals(GetCanonicalOrigin(actualUri), GetCanonicalOrigin(expectedUri), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(actualUri.PathAndQuery, expectedUri.PathAndQuery, StringComparison.Ordinal);
    }

    public static ParsedLocator ParseLocator(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new DomainValidationException("Locator is required.");
        }

        var trimmed = raw.Trim();
        var colonIndex = trimmed.IndexOf(':');
        if (colonIndex <= 0)
        {
            throw new DomainValidationException(
                $"Invalid locator '{raw}'. Expected prefix testid:, label:, role:, text:, or css:.");
        }

        var prefix = trimmed[..colonIndex].Trim().ToLowerInvariant();
        var body = trimmed[(colonIndex + 1)..];

        switch (prefix)
        {
            case "testid":
            case "label":
            case "text":
            {
                var value = body.Trim();
                if (string.IsNullOrEmpty(value))
                {
                    throw new DomainValidationException($"Locator '{raw}' requires a value after '{prefix}:'.");
                }

                return new ParsedLocator(prefix, value);
            }
            case "css":
            {
                var selector = body.Trim();
                if (string.IsNullOrEmpty(selector))
                {
                    throw new DomainValidationException($"Locator '{raw}' requires a CSS selector after 'css:'.");
                }

                if (selector.Contains(">>", StringComparison.Ordinal) ||
                    selector.Contains("javascript:", StringComparison.OrdinalIgnoreCase) ||
                    selector.Contains("xpath=", StringComparison.OrdinalIgnoreCase) ||
                    selector.Contains("internal:", StringComparison.OrdinalIgnoreCase))
                {
                    throw new DomainValidationException($"CSS locator '{raw}' contains disallowed selector syntax.");
                }

                return new ParsedLocator("css", selector);
            }
            case "role":
            {
                var nameColon = body.IndexOf(':');
                string rolePart;
                string? namePart = null;

                if (nameColon < 0)
                {
                    rolePart = body.Trim();
                }
                else
                {
                    rolePart = body[..nameColon].Trim();
                    namePart = body[(nameColon + 1)..].Trim();
                    if (string.IsNullOrEmpty(namePart))
                    {
                        throw new DomainValidationException($"Role locator '{raw}' has an empty accessible name after ':'.");
                    }
                }

                if (string.IsNullOrEmpty(rolePart) ||
                    int.TryParse(rolePart, out _) ||
                    !Enum.TryParse<AriaRole>(rolePart, ignoreCase: true, out var ariaRole))
                {
                    throw new DomainValidationException($"Role locator '{raw}' specifies an unsupported ARIA role '{rolePart}'.");
                }

                return new ParsedLocator("role", rolePart.ToLowerInvariant(), ariaRole, namePart);
            }
            default:
                throw new DomainValidationException(
                    $"Unsupported locator prefix '{prefix}:'. Expected testid:, label:, role:, text:, or css:.");
        }
    }

    public static ILocator ResolveLocator(IPage page, string rawLocator)
    {
        var parsed = ParseLocator(rawLocator);
        return parsed.Kind switch
        {
            "testid" => page.GetByTestId(parsed.Value),
            "label" => page.GetByLabel(parsed.Value),
            "text" => page.GetByText(parsed.Value),
            "role" => parsed.Name is null
                ? page.GetByRole(parsed.AriaRole!.Value)
                : page.GetByRole(parsed.AriaRole!.Value, new PageGetByRoleOptions { Name = parsed.Name }),
            "css" => page.Locator($"css={parsed.Value}"),
            _ => throw new DomainValidationException($"Unsupported locator kind '{parsed.Kind}'.")
        };
    }

    public static string? ResolveLocalSecret(string dataRoot, string secretRef)
    {
        var safeRef = PathSafety.ValidateSafeId(secretRef, nameof(secretRef));

        var secretsJsonPath = PathSafety.EnsurePathInsideRoot(dataRoot, Path.Combine(dataRoot, "secrets.json"));
        if (File.Exists(secretsJsonPath))
        {
            try
            {
                var json = File.ReadAllText(secretsJsonPath);
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (map is not null)
                {
                    if (map.TryGetValue(safeRef, out var exact))
                    {
                        return exact;
                    }

                    foreach (var kv in map)
                    {
                        if (string.Equals(kv.Key, safeRef, StringComparison.OrdinalIgnoreCase))
                        {
                            return kv.Value;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        string[] candidates =
        [
            Path.Combine(dataRoot, "secrets", safeRef),
            Path.Combine(dataRoot, "secrets", $"{safeRef}.secret"),
            Path.Combine(dataRoot, "secrets", $"{safeRef}.txt")
        ];

        foreach (var candidate in candidates)
        {
            var fullPath = PathSafety.EnsurePathInsideRoot(dataRoot, candidate);
            if (File.Exists(fullPath))
            {
                return File.ReadAllText(fullPath).TrimEnd('\r', '\n');
            }
        }

        return null;
    }

    public static string? ResolveLocalProfilePath(string dataRoot, string profileName)
    {
        var safeName = PathSafety.ValidateSafeId(profileName, nameof(profileName));
        var profilePath = PathSafety.EnsurePathInsideRoot(dataRoot, Path.Combine(dataRoot, "profiles", $"{safeName}.json"));
        return File.Exists(profilePath) ? profilePath : null;
    }

    public static string Redact(string? text, IReadOnlyCollection<string>? knownSecrets = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var (redacted, _) = PathSafety.RedactSensitiveText(text);
        redacted = UrlUserInfoRegex.Replace(redacted, "$1[REDACTED]@");

        if (knownSecrets is not null)
        {
            foreach (var secret in knownSecrets)
            {
                if (!string.IsNullOrEmpty(secret))
                {
                    redacted = redacted.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
                }
            }
        }

        return redacted;
    }

    public static string SanitizeUrlForLogs(string? url, IReadOnlyCollection<string>? knownSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var sanitized = UrlUserInfoRegex.Replace(url.Trim(), "$1[REDACTED]@");
        return Redact(sanitized, knownSecrets);
    }

    public static string FormatStepForLog(BrowserStep step)
    {
        var action = step.Action.Trim().ToLowerInvariant();
        return action switch
        {
            "open" => $"open page={step.PageId}" + (string.IsNullOrWhiteSpace(step.Role) ? "" : $" role={step.Role}"),
            "fill" => step.SecretRef is not null
                ? $"fill {step.Locator} = secret:{step.SecretRef}"
                : $"fill {step.Locator}",
            "click" => $"click {step.Locator}",
            "select" => $"select {step.Locator} = '{Redact(step.Value)}'",
            "press" => string.IsNullOrWhiteSpace(step.Locator)
                ? $"press '{step.Value}'"
                : $"press {step.Locator} '{step.Value}'",
            "url" => $"assert url == '{Redact(step.Value)}'",
            "text" => $"assert text {step.Locator} contains '{Redact(step.Value)}'",
            "count" => $"assert count {step.Locator} == {step.Count}",
            "checked" => $"assert checked({(step.Value ?? "true")}) {step.Locator}",
            _ => $"assert {action} {step.Locator}"
        };
    }

    private static bool IsAllowedScheme(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}
