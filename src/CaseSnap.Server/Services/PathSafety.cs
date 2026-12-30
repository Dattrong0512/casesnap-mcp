using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CaseSnap.Server.Services;

public static partial class PathSafety
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux()
        ? StringComparison.Ordinal
        : StringComparison.OrdinalIgnoreCase;

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly Regex SafeIdRegex = CreateSafeIdRegex();
    private static readonly Regex SafeFileNameRegex = CreateSafeFileNameRegex();
    private static readonly Regex PemPrivateKeyRegex = CreatePemPrivateKeyRegex();
    private static readonly Regex AuthSchemeRegex = CreateAuthSchemeRegex();
    private static readonly Regex CookieHeaderRegex = CreateCookieHeaderRegex();
    private static readonly Regex JsonDoubleQuotedSecretRegex = CreateJsonDoubleQuotedSecretRegex();
    private static readonly Regex JsonSingleQuotedSecretRegex = CreateJsonSingleQuotedSecretRegex();
    private static readonly Regex UrlCredentialsRegex = CreateUrlCredentialsRegex();
    private static readonly Regex DoubleQuotedSecretKeyValueRegex = CreateDoubleQuotedSecretKeyValueRegex();
    private static readonly Regex SingleQuotedSecretKeyValueRegex = CreateSingleQuotedSecretKeyValueRegex();
    private static readonly Regex UnquotedSecretKeyValueRegex = CreateUnquotedSecretKeyValueRegex();
    private static readonly Regex JwtRegex = CreateJwtRegex();
    private static readonly Regex KnownTokenRegex = CreateKnownTokenRegex();

    private const string SensitiveKeyPattern =
        "password|passwd|pwd|passphrase|secret|client[_-]?secret|token|access[_-]?token|refresh[_-]?token|" +
        "id[_-]?token|auth[_-]?token|session[_-]?token|csrf[_-]?token|api[_-]?key|x[-_]?api[-_]?key|" +
        "x[-_]?auth[-_]?token|private[_-]?key|authorization|cookie|set[-_]?cookie|jwt|session[_-]?id|credentials?";

    [GeneratedRegex(@"^[\p{L}\p{M}\p{Nd}][\p{L}\p{M}\p{Nd}._-]{0,63}$", RegexOptions.Compiled)]
    private static partial Regex CreateSafeIdRegex();

    [GeneratedRegex(@"^[\p{L}\p{M}\p{Nd}][\p{L}\p{M}\p{Nd}._ ()\[\]-]{0,127}$", RegexOptions.Compiled)]
    private static partial Regex CreateSafeFileNameRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled)]
    private static partial Regex CreatePemPrivateKeyRegex();

    [GeneratedRegex(@"(?i)\b(Bearer|Basic)(\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.Compiled)]
    private static partial Regex CreateAuthSchemeRegex();

    [GeneratedRegex(@"(?i)\b(Cookie|Set-Cookie)\s*:\s*[^\r\n]+", RegexOptions.Compiled)]
    private static partial Regex CreateCookieHeaderRegex();

    [GeneratedRegex(@"(?i)(""(?:" + SensitiveKeyPattern + @")""\s*:\s*)""(?:\\.|[^""\\])*""", RegexOptions.Compiled)]
    private static partial Regex CreateJsonDoubleQuotedSecretRegex();

    [GeneratedRegex(@"(?i)('(?:" + SensitiveKeyPattern + @")'\s*:\s*)'(?:\\.|[^'\\])*'", RegexOptions.Compiled)]
    private static partial Regex CreateJsonSingleQuotedSecretRegex();

    [GeneratedRegex(@"(?i)(https?://[^/\s:@]+:)([^/\s@]+)(@)", RegexOptions.Compiled)]
    private static partial Regex CreateUrlCredentialsRegex();

    [GeneratedRegex(@"(?i)\b(" + SensitiveKeyPattern + @")\s*([:=])\s*""(?:\\.|[^""\\])*""", RegexOptions.Compiled)]
    private static partial Regex CreateDoubleQuotedSecretKeyValueRegex();

    [GeneratedRegex(@"(?i)\b(" + SensitiveKeyPattern + @")\s*([:=])\s*'(?:\\.|[^'\\])*'", RegexOptions.Compiled)]
    private static partial Regex CreateSingleQuotedSecretKeyValueRegex();

    [GeneratedRegex(@"(?i)\b(" + SensitiveKeyPattern + @")\s*([:=])\s*([^\s,;""'&}\]]+)", RegexOptions.Compiled)]
    private static partial Regex CreateUnquotedSecretKeyValueRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{4,}\.eyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\b", RegexOptions.Compiled)]
    private static partial Regex CreateJwtRegex();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,}|sk-(?:proj-|live-|test-)?[A-Za-z0-9_-]{16,})\b", RegexOptions.Compiled)]
    private static partial Regex CreateKnownTokenRegex();

    public static string ValidateSafeId(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainValidationException($"{fieldName} is required.");
        }

        var trimmed = value.Trim();
        if (HasForbiddenPathChars(trimmed) ||
            trimmed.EndsWith('.') ||
            IsWindowsReservedName(trimmed) ||
            !SafeIdRegex.IsMatch(trimmed))
        {
            throw new DomainValidationException(
                $"{fieldName} '{value}' contains invalid or unsafe path characters.");
        }

        return trimmed;
    }

    public static string ValidateSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new DomainValidationException("fileName is required.");
        }

        var trimmed = fileName.Trim();
        if (HasForbiddenPathChars(trimmed) ||
            trimmed.EndsWith('.') ||
            Path.IsPathRooted(trimmed) ||
            !string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal) ||
            IsWindowsReservedName(trimmed) ||
            !SafeFileNameRegex.IsMatch(trimmed))
        {
            throw new DomainValidationException(
                $"fileName '{fileName}' is invalid or attempts path traversal.");
        }

        return trimmed;
    }

    public static string EnsurePathInsideRoot(string rootDirectory, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) ||
            string.IsNullOrWhiteSpace(candidatePath) ||
            rootDirectory.Contains('\0') ||
            candidatePath.Contains('\0'))
        {
            throw new DomainValidationException("Invalid storage path.");
        }

        var fullRoot = Path.GetFullPath(rootDirectory);
        var fullCandidate = Path.GetFullPath(candidatePath);

        if (!IsStrictlyInsideRoot(fullRoot, fullCandidate))
        {
            throw new DomainValidationException("Resolved path escapes the allowed storage root.");
        }

        var realRoot = ResolveRealPath(fullRoot);
        ValidateNoSymlinkEscape(fullRoot, realRoot, fullCandidate);

        var realCandidate = ResolveRealPath(fullCandidate);
        if (!IsStrictlyInsideRoot(realRoot, realCandidate))
        {
            throw new DomainValidationException("Resolved path escapes the allowed storage root.");
        }

        return fullCandidate;
    }

    public static void EnsurePrivateDirectory(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                directoryPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public static void ApplyPrivateFilePermissions(string filePath)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(filePath))
        {
            File.SetUnixFileMode(
                filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static (string RedactedText, bool WasRedacted) RedactSensitiveText(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return (string.Empty, false);
        }

        var result = PemPrivateKeyRegex.Replace(input, "[REDACTED]");
        result = AuthSchemeRegex.Replace(result, "$1$2[REDACTED]");
        result = CookieHeaderRegex.Replace(result, "$1: [REDACTED]");
        result = JsonDoubleQuotedSecretRegex.Replace(result, "$1\"[REDACTED]\"");
        result = JsonSingleQuotedSecretRegex.Replace(result, "$1'[REDACTED]'");
        result = UrlCredentialsRegex.Replace(result, "$1[REDACTED]$3");
        result = DoubleQuotedSecretKeyValueRegex.Replace(result, "$1$2\"[REDACTED]\"");
        result = SingleQuotedSecretKeyValueRegex.Replace(result, "$1$2'[REDACTED]'");
        result = UnquotedSecretKeyValueRegex.Replace(result, "$1$2[REDACTED]");
        result = JwtRegex.Replace(result, "[REDACTED]");
        result = KnownTokenRegex.Replace(result, "[REDACTED]");

        return (result, !string.Equals(result, input, StringComparison.Ordinal));
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeSha256Hex(string text) =>
        ComputeSha256Hex(Encoding.UTF8.GetBytes(text));

    private static bool HasForbiddenPathChars(string value)
    {
        if (value.Contains("..", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var ch in value)
        {
            if (char.IsControl(ch) || ch is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWindowsReservedName(string value)
    {
        var dotIdx = value.IndexOf('.');
        var stem = dotIdx >= 0 ? value[..dotIdx] : value;
        return WindowsReservedNames.Contains(stem);
    }

    private static bool IsStrictlyInsideRoot(string rootPath, string candidatePath)
    {
        var normalizedRoot = EnsureTrailingSeparator(Path.GetFullPath(rootPath));
        var normalizedCandidate = Path.GetFullPath(candidatePath);
        return normalizedCandidate.StartsWith(normalizedRoot, PathComparison) &&
               normalizedCandidate.Length > normalizedRoot.Length;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static void ValidateNoSymlinkEscape(string fullRoot, string realRoot, string fullCandidate)
    {
        var relative = Path.GetRelativePath(fullRoot, fullCandidate);
        if (string.IsNullOrEmpty(relative) || relative == ".")
        {
            throw new DomainValidationException("Resolved path escapes the allowed storage root.");
        }

        var segments = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        var current = fullRoot;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            var resolvedLink = TryResolveLinkTarget(current);
            if (resolvedLink is null)
            {
                continue;
            }

            // Recombine any remaining segments after the link target and verify containment
            var recombined = resolvedLink;
            for (var j = i + 1; j < segments.Length; j++)
            {
                recombined = Path.Combine(recombined, segments[j]);
            }

            var realTarget = ResolveRealPath(recombined);
            if (!IsStrictlyInsideRoot(realRoot, realTarget))
            {
                throw new DomainValidationException("Resolved path escapes the allowed storage root.");
            }
        }
    }

    private static string ResolveRealPath(string fullPath)
    {
        var normalized = Path.GetFullPath(fullPath);
        var pending = new Stack<string>();
        var probe = normalized;

        while (!string.IsNullOrEmpty(probe))
        {
            var resolved = TryResolveLinkTarget(probe);
            if (resolved is not null)
            {
                var basePath = Path.GetFullPath(resolved);
                while (pending.Count > 0)
                {
                    basePath = Path.Combine(basePath, pending.Pop());
                }

                return Path.GetFullPath(basePath);
            }

            if (File.Exists(probe) || Directory.Exists(probe))
            {
                // Keep walking up to resolve any symlinked ancestor (e.g. macOS /var -> /private/var)
                var parent = Path.GetDirectoryName(probe);
                if (parent is null || string.Equals(parent, probe, PathComparison))
                {
                    break;
                }

                pending.Push(Path.GetFileName(probe));
                probe = parent;
                continue;
            }

            var nextParent = Path.GetDirectoryName(probe);
            if (nextParent is null || string.Equals(nextParent, probe, PathComparison))
            {
                break;
            }

            pending.Push(Path.GetFileName(probe));
            probe = nextParent;
        }

        return normalized;
    }

    private static string? TryResolveLinkTarget(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            var linkTarget = fi.LinkTarget;
            if (linkTarget is null)
            {
                var di = new DirectoryInfo(path);
                linkTarget = di.LinkTarget;
                if (linkTarget is null)
                {
                    return null;
                }

                var resolvedDir = di.ResolveLinkTarget(returnFinalTarget: true);
                if (resolvedDir is not null)
                {
                    return resolvedDir.FullName;
                }
            }
            else
            {
                var resolvedFile = fi.ResolveLinkTarget(returnFinalTarget: true);
                if (resolvedFile is not null)
                {
                    return resolvedFile.FullName;
                }
            }

            var parent = Path.GetDirectoryName(path) ?? Path.GetPathRoot(path) ?? string.Empty;
            return Path.GetFullPath(linkTarget, parent);
        }
        catch (IOException)
        {
            // Symlink loop or unresolvable link target is treated as unsafe escape
            throw new DomainValidationException("Resolved path escapes the allowed storage root.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new DomainValidationException("Resolved path escapes the allowed storage root.");
        }
    }
}

public sealed class DomainValidationException : Exception
{
    public int StatusCode { get; }

    public DomainValidationException(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }
}
