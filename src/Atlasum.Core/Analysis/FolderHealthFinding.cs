namespace Atlasum.Core.Analysis;

/// <summary>
/// Describes a structural condition worth reviewing, never an automatic cleanup instruction.
/// </summary>
public sealed record FolderHealthFinding : AnalysisRecommendation
{
    public FolderHealthFinding(
        string kind,
        string relativePath,
        string message,
        long fileCount)
        : base(
            kind,
            "FolderHealthAnalyzer",
            "CompletedScan",
            relativePath,
            null,
            message,
            1.00m,
            "folder-health-v1",
            AnalysisRecommendationStatus.New,
            null)
    {
        Message = message;
        FileCount = fileCount;
    }

    public string Message { get; }

    public long FileCount { get; }
}