using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CaseSnap.Server.Models;

namespace CaseSnap.Server.Services;

public sealed record ValidatedUnitEvidence(
    string Kind,
    string FileName,
    string ContentType,
    string DecodedText);

public static partial class EvidenceRedactor
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly HashSet<string> AllowedUnitKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "log", "report", "diagnostics", "note"
    };

    private static readonly HashSet<string> ForbiddenBrowserKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "screenshot", "trace", "video"
    };

    private static readonly HashSet<string> AllowedUnitExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".log", ".txt", ".json", ".xml", ".trx", ".junit", ".tap", ".out", ".md", ".csv"
    };

    private static readonly Regex BasicAuthRegex = CreateBasicAuthRegex();
    private static readonly Regex JsonSecretRegex = CreateJsonSecretRegex();
    private static readonly Regex XmlSecretRegex = CreateXmlSecretRegex();
    private static readonly Regex QuerySecretRegex = CreateQuerySecretRegex();
    private static readonly Regex JwtRegex = CreateJwtRegex();
    private static readonly Regex PemPrivateKeyRegex = CreatePemPrivateKeyRegex();
    private static readonly Regex KnownTokenPrefixRegex = CreateKnownTokenPrefixRegex();

    [GeneratedRegex(@"(?i)\b(Basic\s+)[A-Za-z0-9+/]{8,}={0,2}", RegexOptions.Compiled)]
    private static partial Regex CreateBasicAuthRegex();

    [GeneratedRegex(@"(?i)""(password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?token|refresh[_-]?token|client[_-]?secret|session[_-]?id|auth[_-]?token|cookie|authorization)""\s*:\s*""([^""\r\n]+)""", RegexOptions.Compiled)]
    private static partial Regex CreateJsonSecretRegex();

    [GeneratedRegex(@"(?i)<(password|passwd|secret|token|apikey|api_key|authorization|cookie)\b([^>]*)>([^<]+)</\1>", RegexOptions.Compiled)]
    private static partial Regex CreateXmlSecretRegex();

    [GeneratedRegex(@"(?i)([?&](?:token|api_key|apikey|access_token|refresh_token|secret|password|passwd|auth|session)=)([^&#\s""'<>]+)", RegexOptions.Compiled)]
    private static partial Regex CreateQuerySecretRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.Compiled)]
    private static partial Regex CreateJwtRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.Compiled)]
    private static partial Regex CreatePemPrivateKeyRegex();

    [GeneratedRegex(@"\b(?:AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{20,}|sk-[A-Za-z0-9_-]{12,}|xox[baprs]-[A-Za-z0-9-]{10,})\b", RegexOptions.Compiled)]
    private static partial Regex CreateKnownTokenPrefixRegex();

    public static (string RedactedText, bool WasRedacted) RedactText(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return (string.Empty, false);
        }

        var (result, changed) = PathSafety.RedactSensitiveText(input);
        var updated = PemPrivateKeyRegex.Replace(result, "[REDACTED_PRIVATE_KEY]");
        updated = BasicAuthRegex.Replace(updated, "$1[REDACTED]");
        updated = JsonSecretRegex.Replace(updated, "\"$1\": \"[REDACTED]\"");
        updated = XmlSecretRegex.Replace(updated, "<$1$2>[REDACTED]</$1>");
        updated = QuerySecretRegex.Replace(updated, "$1[REDACTED]");
        updated = JwtRegex.Replace(updated, "[REDACTED_JWT]");
        updated = KnownTokenPrefixRegex.Replace(updated, "[REDACTED]");

        return (updated, changed || !string.Equals(updated, result, StringComparison.Ordinal));
    }

    public static string Redact(string? input) => RedactText(input).RedactedText;

    public static string? RedactOrNull(string? input) => input is null ? null : Redact(input);

    public static bool IsTextArtifact(EvidenceArtifact artifact)
    {
        if (artifact.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
            artifact.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ||
            artifact.ContentType.StartsWith("application/xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return artifact.Kind.Equals("log", StringComparison.OrdinalIgnoreCase) ||
               artifact.Kind.Equals("report", StringComparison.OrdinalIgnoreCase) ||
               artifact.Kind.Equals("diagnostics", StringComparison.OrdinalIgnoreCase) ||
               artifact.Kind.Equals("note", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsImageArtifact(EvidenceArtifact artifact) =>
        artifact.Kind.Equals("screenshot", StringComparison.OrdinalIgnoreCase) ||
        artifact.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public static bool IsInherentlySensitiveKind(string kind) =>
        kind.Equals("trace", StringComparison.OrdinalIgnoreCase) ||
        kind.Equals("video", StringComparison.OrdinalIgnoreCase);

    public static ValidatedUnitEvidence SniffAndValidateUnitEvidence(
        string? requestedKind,
        string? requestedFileName,
        byte[] bytes)
    {
        var kind = (requestedKind ?? string.Empty).Trim().ToLowerInvariant();
        if (ForbiddenBrowserKinds.Contains(kind))
        {
            throw new DomainValidationException(
                $"Browser screenshots, traces and videos are captured by the casesnap-mcp browser runner. Add a log or diagnostics note instead.", 403);
        }

        if (!AllowedUnitKinds.Contains(kind))
        {
            throw new DomainValidationException(
                $"Unsupported unit evidence kind '{requestedKind}'. Allowed: log, report, diagnostics, note.");
        }

        var safeFileName = PathSafety.ValidateSafeFileName(requestedFileName);
        var ext = Path.GetExtension(safeFileName);
        if (!AllowedUnitExtensions.Contains(ext))
        {
            throw new DomainValidationException(
                $"File extension '{ext}' is not allowed for unit evidence. Allowed: text logs, JSON, XML, or TRX.");
        }

        if (HasDisallowedBinarySignature(bytes))
        {
            throw new DomainValidationException(
                "Binary or media payloads are not allowed for unit evidence; only UTF-8 text logs, JSON, XML, or TRX are accepted.");
        }

        string decoded;
        try
        {
            decoded = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new DomainValidationException(
                "Unit evidence payload must be valid UTF-8 text, JSON, XML, or TRX.");
        }

        var trimmed = decoded.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException(
                "HTML/SVG documents are not accepted as unit evidence.");
        }

        string canonicalContentType;
        string canonicalKind;

        if ((trimmed.StartsWith('{') || trimmed.StartsWith('[')) && TryParseJson(trimmed))
        {
            canonicalContentType = "application/json; charset=utf-8";
            canonicalKind = "report";
            if (string.IsNullOrEmpty(ext))
            {
                safeFileName += ".json";
            }
        }
        else if (trimmed.StartsWith('<') && TryParseSafeXml(trimmed))
        {
            canonicalContentType = "application/xml; charset=utf-8";
            canonicalKind = "report";
            if (string.IsNullOrEmpty(ext))
            {
                safeFileName += ".xml";
            }
        }
        else
        {
            canonicalContentType = "text/plain; charset=utf-8";
            canonicalKind = kind is "report" or "diagnostics" ? kind : "log";
            if (string.IsNullOrEmpty(ext))
            {
                safeFileName += ".log";
            }
        }

        return new ValidatedUnitEvidence(canonicalKind, safeFileName, canonicalContentType, decoded);
    }

    private static bool HasDisallowedBinarySignature(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IndexOf((byte)0) >= 0)
        {
            return true;
        }

        if (bytes.Length >= 8 &&
            bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71 &&
            bytes[4] == 13 && bytes[5] == 10 && bytes[6] == 26 && bytes[7] == 10)
        {
            return true; // PNG
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return true; // JPEG
        }

        if (bytes.Length >= 4 &&
            ((bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 0x03 || bytes[2] == 0x05)) || // ZIP
             (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38) || // GIF
             (bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3) || // WebM/EBML
             (bytes[0] == 0x25 && bytes[1] == 0x50 && bytes[2] == 0x44 && bytes[3] == 0x46) || // PDF
             (bytes[0] == 0x7F && bytes[1] == 0x45 && bytes[2] == 0x4C && bytes[3] == 0x46)))  // ELF
        {
            return true;
        }

        if (bytes.Length >= 2 &&
            ((bytes[0] == 0x1F && bytes[1] == 0x8B) || // GZIP
             (bytes[0] == 0x4D && bytes[1] == 0x5A)))  // PE/MZ
        {
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return true; // WebP
        }

        if (bytes.Length >= 8 &&
            bytes[4] == (byte)'f' && bytes[5] == (byte)'t' && bytes[6] == (byte)'y' && bytes[7] == (byte)'p')
        {
            return true; // MP4
        }

        return false;
    }

    private static bool TryParseJson(string text)
    {
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseSafeXml(string text)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var reader = XmlReader.Create(new StringReader(text), settings);
            _ = XDocument.Load(reader, LoadOptions.None);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryMaskScreenshotForExport(
        byte[] rawBytes,
        out byte[] maskedBytes,
        out string mimeType)
    {
        maskedBytes = [];
        mimeType = string.Empty;

        if (IsPng(rawBytes))
        {
            if (TryMaskPng(rawBytes, out maskedBytes))
            {
                mimeType = "image/png";
                return true;
            }
            return false;
        }

        if (rawBytes.Length >= 4 && rawBytes[0] == 0xFF && rawBytes[1] == 0xD8)
        {
            if (TryStripJpegMetadata(rawBytes, out maskedBytes))
            {
                mimeType = "image/jpeg";
                return true;
            }
            return false;
        }

        return false;
    }

    private static bool IsPng(ReadOnlySpan<byte> data) =>
        data.Length >= 8 &&
        data[0] == 137 && data[1] == 80 && data[2] == 78 && data[3] == 71 &&
        data[4] == 13 && data[5] == 10 && data[6] == 26 && data[7] == 10;

    private static bool TryMaskPng(byte[] rawBytes, out byte[] output)
    {
        output = [];
        try
        {
            var pos = 8;
            int width = 0, height = 0;
            byte bitDepth = 0, colorType = 0, interlace = 0;
            var hasIhdr = false;
            using var idatStream = new MemoryStream();

            while (pos + 12 <= rawBytes.Length)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(rawBytes.AsSpan(pos, 4));
                if (length < 0 || pos + 12L + length > rawBytes.Length)
                {
                    return false;
                }

                var chunkType = Encoding.ASCII.GetString(rawBytes, pos + 4, 4);
                var dataOffset = pos + 8;

                if (chunkType == "IHDR")
                {
                    if (length != 13) return false;
                    width = BinaryPrimitives.ReadInt32BigEndian(rawBytes.AsSpan(dataOffset, 4));
                    height = BinaryPrimitives.ReadInt32BigEndian(rawBytes.AsSpan(dataOffset + 4, 4));
                    bitDepth = rawBytes[dataOffset + 8];
                    colorType = rawBytes[dataOffset + 9];
                    interlace = rawBytes[dataOffset + 12];
                    hasIhdr = true;
                }
                else if (chunkType == "IDAT")
                {
                    idatStream.Write(rawBytes, dataOffset, length);
                }
                else if (chunkType == "IEND")
                {
                    break;
                }
                // All other chunks (tEXt, iTXt, zTXt, eXIf, etc.) are intentionally stripped.

                pos += 12 + length;
            }

            if (!hasIhdr || width <= 0 || height <= 0 || width > 16384 || height > 16384)
            {
                return false;
            }

            var bpp = colorType switch
            {
                0 => 1,
                2 => 3,
                4 => 2,
                6 => 4,
                _ => 0
            };

            if (bitDepth != 8 || interlace != 0 || bpp == 0 || idatStream.Length == 0)
            {
                return false;
            }

            var stride = width * bpp;
            var totalPixelBytes = (long)stride * height;
            if (totalPixelBytes > 64L * 1024 * 1024)
            {
                return false;
            }

            // Decompress IDAT scanlines
            idatStream.Position = 0;
            using var inflated = new MemoryStream();
            using (var zlib = new ZLibStream(idatStream, CompressionMode.Decompress, leaveOpen: true))
            {
                zlib.CopyTo(inflated);
            }

            var scanlines = inflated.ToArray();
            var expectedRawLen = (long)(stride + 1) * height;
            if (scanlines.Length < expectedRawLen)
            {
                return false;
            }

            var pixels = new byte[totalPixelBytes];
            var prevRow = new byte[stride];
            var currRow = new byte[stride];

            for (var y = 0; y < height; y++)
            {
                var rowStart = y * (stride + 1);
                var filter = scanlines[rowStart];
                for (var i = 0; i < stride; i++)
                {
                    var raw = scanlines[rowStart + 1 + i];
                    var a = i >= bpp ? currRow[i - bpp] : 0;
                    var b = y > 0 ? prevRow[i] : 0;
                    var c = (y > 0 && i >= bpp) ? prevRow[i - bpp] : 0;

                    currRow[i] = filter switch
                    {
                        0 => raw,
                        1 => (byte)((raw + a) & 0xFF),
                        2 => (byte)((raw + b) & 0xFF),
                        3 => (byte)((raw + ((a + b) >> 1)) & 0xFF),
                        4 => (byte)((raw + PaethPredictor(a, b, c)) & 0xFF),
                        _ => raw
                    };
                }

                Buffer.BlockCopy(currRow, 0, pixels, y * stride, stride);
                Buffer.BlockCopy(currRow, 0, prevRow, 0, stride);
            }

            // Downscale large screenshots to thumbnail width (max 960px) for lightweight offline HTML
            int outW = width, outH = height;
            byte[] outPixels = pixels;
            if (width > 960)
            {
                outW = 960;
                outH = Math.Max(1, (int)Math.Round(height * (960.0 / width)));
                outPixels = DownscaleNearest(pixels, width, height, outW, outH, bpp);
            }

            // Mask top chrome/auth header strip (~12%) and bottom status/token strip (~8%)
            var outStride = outW * bpp;
            var topMaskRows = Math.Max(1, (int)Math.Ceiling(outH * 0.12));
            var bottomMaskRows = outH >= 4 ? Math.Max(1, (int)Math.Ceiling(outH * 0.08)) : 0;

            for (var y = 0; y < outH; y++)
            {
                if (y < topMaskRows || y >= outH - bottomMaskRows)
                {
                    for (var x = 0; x < outW; x++)
                    {
                        var offset = y * outStride + x * bpp;
                        var stripe = ((x + y) / 4) % 2 == 0;
                        if (bpp == 1)
                        {
                            outPixels[offset] = stripe ? (byte)36 : (byte)48;
                        }
                        else if (bpp == 2)
                        {
                            outPixels[offset] = stripe ? (byte)36 : (byte)48;
                            outPixels[offset + 1] = 255;
                        }
                        else if (bpp == 3)
                        {
                            outPixels[offset] = stripe ? (byte)30 : (byte)42;
                            outPixels[offset + 1] = stripe ? (byte)41 : (byte)54;
                            outPixels[offset + 2] = stripe ? (byte)59 : (byte)74;
                        }
                        else if (bpp == 4)
                        {
                            outPixels[offset] = stripe ? (byte)30 : (byte)42;
                            outPixels[offset + 1] = stripe ? (byte)41 : (byte)54;
                            outPixels[offset + 2] = stripe ? (byte)59 : (byte)74;
                            outPixels[offset + 3] = 255;
                        }
                    }
                }
            }

            output = EncodeCleanPng(outW, outH, colorType, bpp, outPixels);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] DownscaleNearest(byte[] src, int srcW, int srcH, int dstW, int dstH, int bpp)
    {
        var dst = new byte[dstW * dstH * bpp];
        for (var y = 0; y < dstH; y++)
        {
            var sy = Math.Min(srcH - 1, (int)((long)y * srcH / dstH));
            for (var x = 0; x < dstW; x++)
            {
                var sx = Math.Min(srcW - 1, (int)((long)x * srcW / dstW));
                Buffer.BlockCopy(src, (sy * srcW + sx) * bpp, dst, (y * dstW + x) * bpp, bpp);
            }
        }
        return dst;
    }

    private static byte[] EncodeCleanPng(int width, int height, byte colorType, int bpp, byte[] pixels)
    {
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = colorType;
        WritePngChunk(ms, "IHDR", ihdr);

        var stride = width * bpp;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // filter: None
                zlib.Write(pixels, y * stride, stride);
            }
        }

        WritePngChunk(ms, "IDAT", compressed.ToArray());
        WritePngChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);

        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, ComputeCrc32(typeBytes, data));
        stream.Write(crcBytes);
    }

    private static int PaethPredictor(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static uint ComputeCrc32(byte[] a, byte[] b)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var arr in new[] { a, b })
        {
            foreach (var bt in arr)
            {
                crc ^= bt;
                for (var i = 0; i < 8; i++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }
        }
        return ~crc;
    }

    private static bool TryStripJpegMetadata(byte[] rawBytes, out byte[] output)
    {
        output = [];
        try
        {
            using var ms = new MemoryStream(rawBytes.Length);
            ms.WriteByte(0xFF);
            ms.WriteByte(0xD8);
            var i = 2;

            while (i + 1 < rawBytes.Length)
            {
                if (rawBytes[i] != 0xFF)
                {
                    return false;
                }

                while (i < rawBytes.Length && rawBytes[i] == 0xFF) i++;
                if (i >= rawBytes.Length) break;

                var marker = rawBytes[i++];
                if (marker == 0xD9) // EOI
                {
                    ms.WriteByte(0xFF);
                    ms.WriteByte(0xD9);
                    break;
                }

                if (marker == 0xDA) // SOS: copy remainder verbatim
                {
                    ms.WriteByte(0xFF);
                    ms.WriteByte(marker);
                    ms.Write(rawBytes, i, rawBytes.Length - i);
                    break;
                }

                if (i + 2 > rawBytes.Length) return false;
                var segLen = (rawBytes[i] << 8) | rawBytes[i + 1];
                if (segLen < 2 || i + segLen > rawBytes.Length) return false;

                // Strip APP1..APP15 (EXIF/XMP/IPTC) and COM (comments)
                var isMetadata = (marker >= 0xE1 && marker <= 0xEF) || marker == 0xFE;
                if (!isMetadata)
                {
                    ms.WriteByte(0xFF);
                    ms.WriteByte(marker);
                    ms.Write(rawBytes, i, segLen);
                }

                i += segLen;
            }

            output = ms.ToArray();
            return output.Length > 4;
        }
        catch
        {
            return false;
        }
    }
}
