using Atlasum.Core.Inventory;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Validates a user-provided folder and starts a read-only workspace scan.
/// </summary>
public sealed class ScanFolderWorkspaceService
{
    private readonly IScanFolderAccessValidator _folderAccessValidator;
    private readonly ScanWorkspaceService _scanWorkspaceService;

    /// <summary>
    /// Creates the direct-folder scan use case over folder access and scanning ports.
    /// </summary>
    public ScanFolderWorkspaceService(
        IScanFolderAccessValidator folderAccessValidator,
        ScanWorkspaceService scanWorkspaceService)
    {
        _folderAccessValidator = folderAccessValidator ?? throw new ArgumentNullException(nameof(folderAccessValidator));
        _scanWorkspaceService = scanWorkspaceService ?? throw new ArgumentNullException(nameof(scanWorkspaceService));
    }

    /// <summary>
    /// Validates a folder and scans it only when the access result is available.
    /// </summary>
    public ScanFolderWorkspaceResult Execute(
        string path,
        ScanOptions? options = null,
        IProgress<ScanWorkspaceProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var access = _folderAccessValidator.Validate(path);
        if (!access.IsAvailable)
        {
            return new(access, null);
        }

        var scanResult = _scanWorkspaceService.Execute(
            new ScanWorkspaceRequest(access.FullPath!, options),
            progress,
            cancellationToken);

        return new(access, scanResult);
    }
}