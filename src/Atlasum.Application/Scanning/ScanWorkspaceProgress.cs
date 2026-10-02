namespace Atlasum.Application.Scanning;

/// <summary>
/// Reports bounded scan facts while the final number of filesystem entries remains unknown.
/// </summary>
public sealed record ScanWorkspaceProgress(
    long DiscoveredFileCount,
    long ErrorCount,
    long DiscoveredSizeBytes,
    TimeSpan Elapsed);