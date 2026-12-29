using System.Buffers;
using System.Text;

namespace Atlasum.Vault;

/// <summary>
/// Detects supported media formats from a bounded binary signature.
/// </summary>
public static class MediaSignatureValidator
{
    private static readonly byte[] WebMDocType =
        [0x42, 0x82, 0x84, (byte)'w', (byte)'e', (byte)'b', (byte)'m'];

    /// <summary>
    /// Validates a signature and optional claimed MIME without inspecting an extension.
    /// </summary>
    public static MediaValidationResult Validate(
        ReadOnlySpan<byte> signature,
        long contentLength,
        string? claimedMimeType = null,
        MediaLimits? limits = null)
    {
        limits ??= MediaLimits.Default;
        if (contentLength <= 0 || contentLength > limits.MaximumObjectBytes)
        {
            return MediaValidationResult.Failure(MediaFailureState.ObjectSizeLimitExceeded);
        }

        if (signature.Length > contentLength)
        {
            return MediaValidationResult.Failure(MediaFailureState.Corrupted);
        }

        var detected = Detect(signature, contentLength);
        if (detected is null)
        {
            return MediaValidationResult.Failure(MediaFailureState.UnsupportedMediaType);
        }

        if (claimedMimeType is not null)
        {
            if (!MediaTypeAllowList.TryResolve(claimedMimeType, out var claimed))
            {
                return MediaValidationResult.Failure(MediaFailureState.UnsupportedMediaType);
            }

            if (claimed.Format != detected.Format)
            {
                return MediaValidationResult.Failure(MediaFailureState.SignatureMismatch);
            }
        }

        return MediaValidationResult.Success(detected);
    }

    /// <summary>
    /// Reads only the configured signature window after rejecting an oversized object.
    /// </summary>
    public static async ValueTask<MediaValidationResult> ValidateAsync(
        Stream content,
        long contentLength,
        string? claimedMimeType = null,
        MediaLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        limits ??= MediaLimits.Default;
        if (!content.CanRead)
        {
            return MediaValidationResult.Failure(MediaFailureState.Unavailable);
        }

        if (contentLength <= 0 || contentLength > limits.MaximumObjectBytes)
        {
            return MediaValidationResult.Failure(MediaFailureState.ObjectSizeLimitExceeded);
        }

        if (content.CanSeek && content.Length != contentLength)
        {
            return MediaValidationResult.Failure(MediaFailureState.Corrupted);
        }

        if (content.CanSeek && content.Position != 0)
        {
            content.Position = 0;
        }

        var probeLength = checked((int)Math.Min(
            limits.MaximumSignatureBytes,
            contentLength));
        var probe = ArrayPool<byte>.Shared.Rent(probeLength);
        try
        {
            var offset = 0;
            while (offset < probeLength)
            {
                var read = await content.ReadAsync(
                    probe.AsMemory(offset, probeLength - offset),
                    cancellationToken);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            if (offset == 0)
            {
                return MediaValidationResult.Failure(MediaFailureState.UnsupportedMediaType);
            }

            return Validate(probe.AsSpan(0, offset), contentLength, claimedMimeType, limits);
        }
        catch (OperationCanceledException)
        {
            return MediaValidationResult.Failure(MediaFailureState.Cancelled);
        }
        catch (IOException)
        {
            return MediaValidationResult.Failure(MediaFailureState.Unavailable);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(probe, clearArray: true);
        }
    }

    private static MediaTypeDescriptor? Detect(ReadOnlySpan<byte> signature, long contentLength)
    {
        if (StartsWith(signature, [0xFF, 0xD8, 0xFF]))
        {
            return MediaTypeAllowList.Get(MediaFormat.Jpeg);
        }

        if (StartsWith(signature, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return MediaTypeAllowList.Get(MediaFormat.Png);
        }

        if (signature.Length >= 12 &&
            StartsWithAscii(signature, "RIFF") &&
            AsciiAt(signature, 8, "WEBP") &&
            ReadLittleEndianUInt32(signature[4..8]) >= 4 &&
            checked((long)ReadLittleEndianUInt32(signature[4..8]) + 8) <= contentLength)
        {
            return MediaTypeAllowList.Get(MediaFormat.WebP);
        }

        if (StartsWithAscii(signature, "%PDF-"))
        {
            return MediaTypeAllowList.Get(MediaFormat.Pdf);
        }

        if (IsMp4(signature, contentLength))
        {
            return MediaTypeAllowList.Get(MediaFormat.Mp4);
        }

        if (IsWebM(signature))
        {
            return MediaTypeAllowList.Get(MediaFormat.WebM);
        }

        return null;
    }

    private static bool IsMp4(ReadOnlySpan<byte> signature, long contentLength)
    {
        if (signature.Length < 16 ||
            !AsciiAt(signature, 4, "ftyp"))
        {
            return false;
        }

        var boxLength = ReadBigEndianInt32(signature);
        if (boxLength is < 16 or > 1024 * 1024 || boxLength > contentLength)
        {
            return false;
        }

        return IsMp4Brand(signature[8..12]) ||
               (signature.Length >= 20 && IsMp4Brand(signature[16..20]));
    }

    private static bool IsMp4Brand(ReadOnlySpan<byte> brand) =>
        Encoding.ASCII.GetString(brand).Equals("isom", StringComparison.OrdinalIgnoreCase) ||
        Encoding.ASCII.GetString(brand).Equals("iso2", StringComparison.OrdinalIgnoreCase) ||
        Encoding.ASCII.GetString(brand).Equals("mp41", StringComparison.OrdinalIgnoreCase) ||
        Encoding.ASCII.GetString(brand).Equals("mp42", StringComparison.OrdinalIgnoreCase) ||
        Encoding.ASCII.GetString(brand).Equals("avc1", StringComparison.OrdinalIgnoreCase) ||
        Encoding.ASCII.GetString(brand).Equals("dash", StringComparison.OrdinalIgnoreCase);

    private static bool IsWebM(ReadOnlySpan<byte> signature)
    {
        if (!StartsWith(signature, [0x1A, 0x45, 0xDF, 0xA3]))
        {
            return false;
        }

        for (var index = 4; index <= signature.Length - WebMDocType.Length; index++)
        {
            if (signature.Slice(index, WebMDocType.Length).SequenceEqual(WebMDocType))
            {
                return true;
            }
        }

        return false;
    }

    private static int ReadBigEndianInt32(ReadOnlySpan<byte> bytes) =>
        (bytes[0] << 24) |
        (bytes[1] << 16) |
        (bytes[2] << 8) |
        bytes[3];

    private static uint ReadLittleEndianUInt32(ReadOnlySpan<byte> bytes) =>
        bytes[0] |
        ((uint)bytes[1] << 8) |
        ((uint)bytes[2] << 16) |
        ((uint)bytes[3] << 24);

    private static bool StartsWith(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> expected) =>
        bytes.Length >= expected.Length && bytes[..expected.Length].SequenceEqual(expected);

    private static bool StartsWithAscii(ReadOnlySpan<byte> bytes, string expected) =>
        AsciiAt(bytes, 0, expected);

    private static bool AsciiAt(ReadOnlySpan<byte> bytes, int startIndex, string expected)
    {
        if (bytes.Length < startIndex + expected.Length)
        {
            return false;
        }

        var encoded = Encoding.ASCII.GetBytes(expected);
        return bytes.Slice(startIndex, expected.Length).SequenceEqual(encoded);
    }
}
