using Atlasum.Core.Inventory;

namespace Atlasum.Core.ScanProfiles;

/// <summary>
/// Stores a reusable local scan root and its read-only enumeration preferences.
/// </summary>
public sealed record ScanProfile(
    Guid Id,
    string Name,
    string RootPath,
    bool IncludeHiddenAndSystemFiles,
    bool FollowReparsePoints,
    int? MaximumDepth,
    IReadOnlyList<string> ExcludedDirectoryPaths,
    DateTime UpdatedAtUtc)
{
    /// <summary>
    /// Creates scan options suitable for the inventory adapter.
    /// </summary>
    public ScanOptions ToScanOptions()
    {
        return new ScanOptions
        {
            IncludeHiddenAndSystemFiles = IncludeHiddenAndSystemFiles,
            FollowReparsePoints = FollowReparsePoints,
            MaximumDepth = MaximumDepth,
            ExcludedDirectoryPaths = ExcludedDirectoryPaths
        };
    }
}