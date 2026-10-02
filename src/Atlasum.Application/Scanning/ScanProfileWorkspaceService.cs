using Atlasum.Core.ScanProfiles;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Starts a read-only workspace scan using the root and options stored in a named profile.
/// </summary>
public sealed class ScanProfileWorkspaceService
{
    private readonly IScanProfileRepository _scanProfileRepository;
    private readonly ScanWorkspaceService _scanWorkspaceService;

    /// <summary>
    /// Creates the profile-based scan use case over profile lookup and workspace scanning services.
    /// </summary>
    public ScanProfileWorkspaceService(
        IScanProfileRepository scanProfileRepository,
        ScanWorkspaceService scanWorkspaceService)
    {
        _scanProfileRepository = scanProfileRepository ?? throw new ArgumentNullException(nameof(scanProfileRepository));
        _scanWorkspaceService = scanWorkspaceService ?? throw new ArgumentNullException(nameof(scanWorkspaceService));
    }

    /// <summary>
    /// Resolves a named profile and executes its read-only scan with progress and cancellation support.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the named profile does not exist.</exception>
    public ScanWorkspaceResult Execute(
        string profileName,
        IProgress<ScanWorkspaceProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);

        var profile = _scanProfileRepository.GetByName(profileName.Trim())
            ?? throw new InvalidOperationException($"Scan profile was not found: {profileName.Trim()}");

        return _scanWorkspaceService.Execute(
            new ScanWorkspaceRequest(profile.RootPath, profile.ToScanOptions()),
            progress,
            cancellationToken);
    }
}