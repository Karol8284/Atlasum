using Atlasum.Core.Persistence;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Exposes explicit inspection and discard decisions for scans interrupted outside normal cancellation.
/// </summary>
public sealed class ScanSessionRecoveryService
{
    private readonly IScanSessionRepository _scanSessionRepository;

    /// <summary>
    /// Creates the recovery use case over the configured session repository.
    /// </summary>
    public ScanSessionRecoveryService(IScanSessionRepository scanSessionRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
    }

    /// <summary>
    /// Gets whether the configured repository can persist and inspect incomplete sessions.
    /// </summary>
    public bool IsAvailable => _scanSessionRepository is IIncrementalScanSessionRepository;

    /// <summary>
    /// Lists sessions that need a user decision before their partial facts are removed.
    /// </summary>
    public IReadOnlyList<IncompleteScanSessionSummary> ListIncomplete(int take = 20)
    {
        return GetIncrementalRepository().ListIncomplete(take);
    }

    /// <summary>
    /// Discards one explicitly selected incomplete session without affecting files on disk.
    /// </summary>
    public bool DiscardIncomplete(Guid scanId)
    {
        return GetIncrementalRepository().DiscardIncomplete(scanId);
    }

    private IIncrementalScanSessionRepository GetIncrementalRepository()
    {
        return _scanSessionRepository as IIncrementalScanSessionRepository
            ?? throw new NotSupportedException("The configured scan-session repository does not support incomplete-session recovery.");
    }
}