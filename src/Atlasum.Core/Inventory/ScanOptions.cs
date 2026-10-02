namespace Atlasum.Core.Inventory;

public sealed record ScanOptions
{
    /// <summary>
    /// Gets whether hidden and system entries should be included in a scan.
    /// </summary>
    public bool IncludeHiddenAndSystemFiles { get; init; }

    /// <summary>
    /// Gets whether reparse points may be followed during recursive enumeration.
    /// </summary>
    public bool FollowReparsePoints { get; init; }

    /// <summary>
    /// Gets absolute or root-relative directories that must not be scanned.
    /// </summary>
    public IReadOnlyList<string> ExcludedDirectoryPaths { get; init; } = [];

    /// <summary>
    /// Gets the maximum depth below the root, where zero scans only files directly in the root.
    /// </summary>
    public int? MaximumDepth { get; init; }
}