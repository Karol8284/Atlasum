using Atlasum.Core.Inventory;

namespace Atlasum.Core.Persistence;

public sealed record ScanFilePage(
    IReadOnlyList<FileRecord> Files,
    long TotalCount);

public interface IScanFileQueryRepository
{
    ScanSessionSummary? GetSummary(Guid scanId);

    ScanFilePage ListFiles(Guid scanId, int skip, int take);

    FileRecord? GetFile(Guid scanId, string relativePath);
}
