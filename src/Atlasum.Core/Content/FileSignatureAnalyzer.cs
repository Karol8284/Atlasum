using Atlasum.Core.Inventory;

namespace Atlasum.Core.Content;

/// <summary>
/// Detects selected common file formats from a short local binary signature.
/// </summary>
public sealed class FileSignatureAnalyzer
{
    private const int SignatureLength = 16;

    /// <summary>
    /// Reads at most sixteen bytes per file and reports known content-type extension mismatches.
    /// </summary>
    public IReadOnlyList<ContentTypeFinding> Analyze(string rootPath, IEnumerable<FileRecord> files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(files);

        var fullRootPath = Path.GetFullPath(rootPath);
        var findings = new List<ContentTypeFinding>();

        foreach (var file in files)
        {
            var fullPath = ResolveInsideRoot(fullRootPath, file.RelativePath);

            try
            {
                var signature = ReadSignature(fullPath);
                var detectedType = Detect(signature);
                var mismatch = detectedType is not null && !MatchesExtension(file.Extension, detectedType.Extension);

                findings.Add(new ContentTypeFinding(
                    file.RelativePath,
                    file.Extension,
                    detectedType?.ContentType,
                    detectedType?.Extension,
                    mismatch,
                    null));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new ContentTypeFinding(
                    file.RelativePath,
                    file.Extension,
                    null,
                    null,
                    false,
                    exception.Message));
            }
        }

        return findings;
    }

    private static string ResolveInsideRoot(string rootPath, string relativePath)
    {
        var fullPath = Path.GetFullPath(Path.Combine(rootPath, relativePath));
        var pathFromRoot = Path.GetRelativePath(rootPath, fullPath);

        if (Path.IsPathRooted(pathFromRoot)
            || string.Equals(pathFromRoot, "..", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || pathFromRoot.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new IOException("The stored relative path escapes the scanned root directory.");
        }

        return fullPath;
    }

    private static byte[] ReadSignature(string path)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[SignatureLength];
        var readCount = stream.Read(buffer, 0, buffer.Length);
        return buffer[..readCount];
    }

    private static DetectedType? Detect(IReadOnlyList<byte> signature)
    {
        if (StartsWith(signature, 0xFF, 0xD8, 0xFF))
        {
            return new DetectedType("JPEG image", ".jpg");
        }

        if (StartsWith(signature, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        {
            return new DetectedType("PNG image", ".png");
        }

        if (StartsWithAscii(signature, "GIF87a") || StartsWithAscii(signature, "GIF89a"))
        {
            return new DetectedType("GIF image", ".gif");
        }

        if (StartsWithAscii(signature, "%PDF-"))
        {
            return new DetectedType("PDF document", ".pdf");
        }

        if (StartsWith(signature, 0x50, 0x4B, 0x03, 0x04)
            || StartsWith(signature, 0x50, 0x4B, 0x05, 0x06)
            || StartsWith(signature, 0x50, 0x4B, 0x07, 0x08))
        {
            return new DetectedType("ZIP archive", ".zip");
        }

        if (StartsWith(signature, 0x1F, 0x8B))
        {
            return new DetectedType("GZip archive", ".gz");
        }

        if (StartsWithAscii(signature, "ID3") || StartsWith(signature, 0xFF, 0xFB))
        {
            return new DetectedType("MP3 audio", ".mp3");
        }

        if (signature.Count >= 12 && StartsWithAscii(signature, "RIFF") && AsciiAt(signature, 8, "WAVE"))
        {
            return new DetectedType("WAV audio", ".wav");
        }

        if (signature.Count >= 8 && AsciiAt(signature, 4, "ftyp"))
        {
            return new DetectedType("ISO base media", ".mp4");
        }

        return null;
    }

    private static bool MatchesExtension(string extension, string suggestedExtension)
    {
        return string.Equals(extension, suggestedExtension, StringComparison.OrdinalIgnoreCase)
            || (suggestedExtension == ".jpg" && extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase));
    }

    private static bool StartsWith(IReadOnlyList<byte> bytes, params byte[] expected)
    {
        return bytes.Count >= expected.Length && expected.SequenceEqual(bytes.Take(expected.Length));
    }

    private static bool StartsWithAscii(IReadOnlyList<byte> bytes, string expected)
    {
        return AsciiAt(bytes, 0, expected);
    }

    private static bool AsciiAt(IReadOnlyList<byte> bytes, int startIndex, string expected)
    {
        return bytes.Count >= startIndex + expected.Length
            && expected.Select(character => (byte)character).SequenceEqual(bytes.Skip(startIndex).Take(expected.Length));
    }

    private sealed record DetectedType(string ContentType, string Extension);
}