using Atlasum.Core.Reporting;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Represents a completed persisted scan and its report projection.
/// </summary>
public sealed record ScanWorkspaceResult(
    Guid ScanId,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    ScanReport Report,
    bool UsedIncrementalPersistence);