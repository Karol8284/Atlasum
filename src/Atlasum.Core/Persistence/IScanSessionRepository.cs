namespace Atlasum.Core.Persistence;

/// <summary>
/// Stores completed inventory sessions independently of the console interface.
/// </summary>
public interface IScanSessionRepository
{
    /// <summary>
    /// Persists a completed scan session and all of its collected facts.
    /// </summary>
    void Save(ScanSession session);

    /// <summary>
    /// Returns one scan session, or <see langword="null"/> when it does not exist.
    /// </summary>
    ScanSession? Get(Guid scanId);

    /// <summary>
    /// Returns the most recently completed scan session, or <see langword="null"/> when storage is empty.
    /// </summary>
    ScanSession? GetLatest();

    /// <summary>
    /// Lists the most recently completed sessions without loading every file record.
    /// </summary>
    IReadOnlyList<ScanSessionSummary> ListRecent(int take);
}