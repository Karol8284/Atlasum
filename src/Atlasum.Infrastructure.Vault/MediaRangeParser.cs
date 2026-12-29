using System.Globalization;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Parses one HTTP byte range for a bounded, read-only media stream.
/// </summary>
public sealed record MediaRange(long Start, long End)
{
    public long Length => End - Start + 1;
}

public sealed record MediaRangeResult(MediaRange? Range, bool IsValid, bool IsRangeRequest);

public static class MediaRangeParser
{
    public static MediaRangeResult Parse(string? rangeHeader, long contentLength)
    {
        if (string.IsNullOrWhiteSpace(rangeHeader))
        {
            return new MediaRangeResult(null, true, false);
        }

        if (contentLength <= 0 ||
            !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return new MediaRangeResult(null, false, true);
        }

        var spec = rangeHeader["bytes=".Length..];
        if (spec.Length == 0 || spec.Contains(','))
        {
            return new MediaRangeResult(null, false, true);
        }

        var separator = spec.IndexOf('-');
        if (separator <= 0)
        {
            if (separator != 0)
            {
                return new MediaRangeResult(null, false, true);
            }

            var suffixText = spec[1..];
            if (!TryParseUnsigned(suffixText, out var suffixLength))
            {
                if (suffixText.Length > 0 &&
                    suffixText.All(character => character >= '0' && character <= '9'))
                {
                    return new MediaRangeResult(
                        new MediaRange(0, contentLength - 1),
                        true,
                        true);
                }

                return new MediaRangeResult(null, false, true);
            }

            if (suffixLength == 0)
            {
                return new MediaRangeResult(null, false, true);
            }

            if (suffixLength >= (ulong)contentLength)
            {
                return new MediaRangeResult(
                    new MediaRange(0, contentLength - 1),
                    true,
                    true);
            }

            var suffixStart = contentLength - (long)suffixLength;
            return new MediaRangeResult(
                new MediaRange(suffixStart, contentLength - 1),
                true,
                true);
        }

        var startText = spec[..separator];
        var endText = spec[(separator + 1)..];
        if (!TryParseUnsigned(startText, out var startValue) ||
            startValue >= (ulong)contentLength)
        {
            return new MediaRangeResult(null, false, true);
        }

        var start = (long)startValue;
        if (endText.Length == 0)
        {
            return new MediaRangeResult(
                new MediaRange(start, contentLength - 1),
                true,
                true);
        }

        if (!TryParseUnsigned(endText, out var endValue))
        {
            if (endText.All(character => character >= '0' && character <= '9'))
            {
                return new MediaRangeResult(
                    new MediaRange(start, contentLength - 1),
                    true,
                    true);
            }

            return new MediaRangeResult(null, false, true);
        }

        if (endValue < startValue)
        {
            return new MediaRangeResult(null, false, true);
        }

        var end = endValue >= (ulong)contentLength
            ? contentLength - 1
            : (long)endValue;
        return new MediaRangeResult(
            new MediaRange(start, end),
            true,
            true);
    }

    private static bool TryParseUnsigned(string text, out ulong value)
    {
        if (text.Length == 0 ||
            text.Any(character => character is < '0' or > '9'))
        {
            value = 0;
            return false;
        }

        return ulong.TryParse(
            text,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out value);
    }
}
