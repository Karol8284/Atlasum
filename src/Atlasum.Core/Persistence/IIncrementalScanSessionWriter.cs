using Atlasum.Core.Inventory;

namespace Atlasum.Core.Persistence;

/// <summary>
/// Appends scan facts in bounded batches and atomically publishes the completed session.
/// </summary>
public interface IIncrementalScanSessionWriter : IDisposable
{
    /// <summary>
    /// Identifies the session being written.
    /// </summary>
    Guid ScanId { get; }

    /// <summary>
    /// Persists one bounded batch of discovered files and non-fatal scan errors.
    /// </summary>
    void Append(IReadOnlyList<FileRecord> files, IReadOnlyList<ScanError> errors);

    /// <summary>
    /// Marks the fully appended session as available to reports and analyses.
    /// </summary>
    void Complete(DateTime completedAtUtc);
}