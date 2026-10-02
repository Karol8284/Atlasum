using Atlasum.Core.Inventory;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Contains folder validation and, when validation succeeds, the resulting scan report.
/// </summary>
public sealed record ScanFolderWorkspaceResult(
    ScanFolderAccessResult Access,
    ScanWorkspaceResult? ScanResult);