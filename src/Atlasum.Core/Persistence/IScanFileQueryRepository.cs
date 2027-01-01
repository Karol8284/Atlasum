using Atlasum.Core.Inventory;

namespace Atlasum.Core.Persistence;

public sealed record ScanFilePage(
    IReadOnlyList<FileRecord> Files,
    long TotalCount);

public interface IScanFileQueryRepository
{
    ScanSessionSummary? GetSummary(Guid scanId);

    ScanFilePage ListFiles(Guid scanId, int skip, int take);

    ScanMediaPage ListMediaFiles(
        Guid scanId,
        MediaKind kind,
        int skip,
        int take);

    IReadOnlyList<MediaMonthSummary> ListMediaTimeline(
        Guid scanId,
        MediaKind kind);

    FileRecord? GetFile(Guid scanId, string relativePath);
}

public enum MediaKind
{
    All,
    Photo,
    Video
}

public sealed record ScanMediaPage(
    IReadOnlyList<FileRecord> Files,
    long TotalCount);

public sealed record MediaMonthSummary(
    string Month,
    long FileCount,
    long TotalSizeBytes);
