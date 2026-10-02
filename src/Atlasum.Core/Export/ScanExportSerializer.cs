using System.Globalization;
using System.Text;
using System.Text.Json;
using Atlasum.Core.Persistence;

namespace Atlasum.Core.Export;

/// <summary>
/// Serializes completed scan sessions into portable local export formats.
/// </summary>
public sealed class ScanExportSerializer
{
    /// <summary>
    /// Serializes the complete session, including scan errors, as indented JSON.
    /// </summary>
    public string ToJson(ScanSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return JsonSerializer.Serialize(
            session,
            new JsonSerializerOptions
            {
                WriteIndented = true
            });
    }

    /// <summary>
    /// Serializes discovered files as RFC-style escaped CSV rows.
    /// </summary>
    public string ToCsv(ScanSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var builder = new StringBuilder();
        builder.AppendLine("relative_path,name,extension,size_bytes,created_time_utc,last_write_time_utc,last_access_time_utc,attributes");

        foreach (var file in session.Files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            AppendCsvRow(
                builder,
                file.RelativePath,
                file.Name,
                file.Extension,
                file.SizeBytes.ToString(CultureInfo.InvariantCulture),
                file.CreatedTimeUtc.ToString("O", CultureInfo.InvariantCulture),
                file.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture),
                file.LastAccessTimeUtc.ToString("O", CultureInfo.InvariantCulture),
                file.Attributes.ToString());
        }

        return builder.ToString();
    }

    private static void AppendCsvRow(StringBuilder builder, params string[] values)
    {
        builder.AppendLine(string.Join(',', values.Select(EscapeCsvValue)));
    }

    private static string EscapeCsvValue(string value)
    {
        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}