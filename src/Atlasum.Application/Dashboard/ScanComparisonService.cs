using Atlasum.Core.Analysis;
using Atlasum.Core.Inventory;
using Atlasum.Core.Persistence;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Compares two completed scan sessions without accessing the physical filesystem.
/// </summary>
public sealed class ScanComparisonService
{
    private const int DefaultPathLimit = 100;
    private const int MaximumPathLimit = 500;

    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly SnapshotDifferenceAnalyzer _differenceAnalyzer;

    /// <summary>
    /// Creates the comparison use case over persisted scan sessions.
    /// </summary>
    public ScanComparisonService(
        IScanSessionRepository scanSessionRepository,
        SnapshotDifferenceAnalyzer differenceAnalyzer)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _differenceAnalyzer = differenceAnalyzer ?? throw new ArgumentNullException(nameof(differenceAnalyzer));
    }

    /// <summary>
    /// Returns bounded path and scan-error differences from the older session to the newer session.
    /// </summary>
    public ScanComparison Compare(Guid olderScanId, Guid newerScanId, int itemLimit = DefaultPathLimit)
    {
        if (olderScanId == newerScanId)
        {
            throw new ArgumentException("The compared scan sessions must be different.", nameof(newerScanId));
        }

        if (itemLimit is <= 0 or > MaximumPathLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(itemLimit), $"The comparison item limit must be between 1 and {MaximumPathLimit}.");
        }

        var olderSession = GetCompletedSession(olderScanId);
        var newerSession = GetCompletedSession(newerScanId);
        var difference = _differenceAnalyzer.Compare(olderSession.Files, newerSession.Files);
        var addedErrors = newerSession.Errors
            .Except(olderSession.Errors, ScanErrorComparer.Instance)
            .OrderBy(error => error.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(error => error.ErrorType, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var removedErrors = olderSession.Errors
            .Except(newerSession.Errors, ScanErrorComparer.Instance)
            .OrderBy(error => error.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(error => error.ErrorType, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ScanComparison(
            new ScanComparisonSnapshot(olderSession.Id, olderSession.RootPath, olderSession.CompletedAtUtc, olderSession.Files.Count, olderSession.Errors.Count),
            new ScanComparisonSnapshot(newerSession.Id, newerSession.RootPath, newerSession.CompletedAtUtc, newerSession.Files.Count, newerSession.Errors.Count),
            Take(difference.AddedPaths, itemLimit),
            Take(difference.RemovedPaths, itemLimit),
            Take(difference.ChangedPaths, itemLimit),
            Take(addedErrors, itemLimit),
            Take(removedErrors, itemLimit),
            difference.AddedPaths.Count > itemLimit,
            difference.RemovedPaths.Count > itemLimit,
            difference.ChangedPaths.Count > itemLimit,
            addedErrors.Length > itemLimit,
            removedErrors.Length > itemLimit);
    }

    private ScanSession GetCompletedSession(Guid scanId)
    {
        return _scanSessionRepository.Get(scanId)
            ?? throw new InvalidOperationException($"Completed scan was not found: {scanId:D}");
    }

    private static IReadOnlyList<T> Take<T>(IReadOnlyList<T> values, int itemLimit)
    {
        return values.Take(itemLimit).ToArray();
    }

    private sealed class ScanErrorComparer : IEqualityComparer<ScanError>
    {
        public static ScanErrorComparer Instance { get; } = new();

        public bool Equals(ScanError? left, ScanError? right)
        {
            return left is not null
                && right is not null
                && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.ErrorType, right.ErrorType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(left.Message, right.Message, StringComparison.Ordinal);
        }

        public int GetHashCode(ScanError error)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(error.Path),
                StringComparer.OrdinalIgnoreCase.GetHashCode(error.ErrorType),
                StringComparer.Ordinal.GetHashCode(error.Message));
        }
    }
}

/// <summary>
/// Represents bounded differences between two completed scan sessions.
/// </summary>
public sealed record ScanComparison(
    ScanComparisonSnapshot Older,
    ScanComparisonSnapshot Newer,
    IReadOnlyList<string> AddedPaths,
    IReadOnlyList<string> RemovedPaths,
    IReadOnlyList<string> ChangedPaths,
    IReadOnlyList<ScanError> AddedErrors,
    IReadOnlyList<ScanError> RemovedErrors,
    bool HasMoreAddedPaths,
    bool HasMoreRemovedPaths,
    bool HasMoreChangedPaths,
    bool HasMoreAddedErrors,
    bool HasMoreRemovedErrors);

/// <summary>
/// Contains the summary shown for one side of a scan comparison.
/// </summary>
public sealed record ScanComparisonSnapshot(
    Guid ScanId,
    string RootPath,
    DateTime CompletedAtUtc,
    int FileCount,
    int ErrorCount);