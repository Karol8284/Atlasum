namespace Atlasum.Core.Persistence;

/// <summary>
/// Optionally persists an inventory session while scanning, without retaining every file record in memory.
/// </summary>
public interface IIncrementalScanSessionRepository : IScanSessionRepository
{
    /// <summary>
    /// Starts an incomplete session that remains unavailable to reports until it is completed.
    /// When preserveMissingFiles is true, publication does not infer deletions from absent entries.
    /// </summary>
    IIncrementalScanSessionWriter Begin(
        string rootPath,
        DateTime startedAtUtc,
        long? storageVolumeId = null,
        bool preserveMissingFiles = false);

    /// <summary>
    /// Lists incomplete sessions so a host can present an explicit recovery decision.
    /// </summary>
    IReadOnlyList<IncompleteScanSessionSummary> ListIncomplete(int take);

    /// <summary>
    /// Deletes one incomplete session and its persisted facts; completed sessions are never removed.
    /// </summary>
    bool DiscardIncomplete(Guid scanId);
}