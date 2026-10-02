using Atlasum.Core.Persistence;
using Atlasum.Core.ScanProfiles;

namespace Atlasum.Application.Dashboard;

/// <summary>
/// Reads the bounded workspace data required by a host dashboard without exposing persistence details to the UI.
/// </summary>
public sealed class WorkspaceDashboardService
{
    private const int DefaultRecentScanLimit = 8;

    private readonly IScanSessionRepository _scanSessionRepository;
    private readonly IScanProfileRepository _scanProfileRepository;

    /// <summary>
    /// Creates the dashboard query use case over the scan-session and scan-profile ports.
    /// </summary>
    public WorkspaceDashboardService(
        IScanSessionRepository scanSessionRepository,
        IScanProfileRepository scanProfileRepository)
    {
        _scanSessionRepository = scanSessionRepository ?? throw new ArgumentNullException(nameof(scanSessionRepository));
        _scanProfileRepository = scanProfileRepository ?? throw new ArgumentNullException(nameof(scanProfileRepository));
    }

    /// <summary>
    /// Returns a bounded, read-only overview suitable for a local workspace dashboard.
    /// </summary>
    public WorkspaceDashboardOverview GetOverview(int recentScanLimit = DefaultRecentScanLimit)
    {
        if (recentScanLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recentScanLimit), "The number of recent scans must be greater than zero.");
        }

        var recentScans = _scanSessionRepository
            .ListRecent(recentScanLimit)
            .Select(session => new WorkspaceDashboardScan(
                session.Id,
                session.RootPath,
                session.CompletedAtUtc,
                session.FileCount,
                session.TotalSizeBytes,
                session.ErrorCount))
            .ToArray();

        var profiles = _scanProfileRepository
            .List()
            .Select(profile => new WorkspaceDashboardProfile(
                profile.Id,
                profile.Name,
                profile.RootPath,
                profile.UpdatedAtUtc,
                profile.IncludeHiddenAndSystemFiles,
                profile.FollowReparsePoints,
                profile.MaximumDepth,
                profile.ExcludedDirectoryPaths.Count))
            .ToArray();

        return new WorkspaceDashboardOverview(
            recentScans.FirstOrDefault(),
            recentScans,
            profiles);
    }
}

/// <summary>
/// Represents the read-only data displayed by a workspace dashboard.
/// </summary>
public sealed record WorkspaceDashboardOverview(
    WorkspaceDashboardScan? LatestScan,
    IReadOnlyList<WorkspaceDashboardScan> RecentScans,
    IReadOnlyList<WorkspaceDashboardProfile> ScanProfiles);

/// <summary>
/// Represents a completed scan without loading its complete file inventory.
/// </summary>
public sealed record WorkspaceDashboardScan(
    Guid Id,
    string RootPath,
    DateTime CompletedAtUtc,
    long FileCount,
    long TotalSizeBytes,
    long ErrorCount);

/// <summary>
/// Represents one reusable scan profile for dashboard presentation.
/// </summary>
public sealed record WorkspaceDashboardProfile(
    Guid Id,
    string Name,
    string RootPath,
    DateTime UpdatedAtUtc,
    bool IncludesHiddenAndSystemFiles,
    bool FollowsReparsePoints,
    int? MaximumDepth,
    int ExcludedDirectoryCount);