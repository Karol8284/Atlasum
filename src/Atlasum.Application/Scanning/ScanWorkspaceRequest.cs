using Atlasum.Core.Inventory;

namespace Atlasum.Application.Scanning;

/// <summary>
/// Defines one read-only workspace scan requested by a presentation host.
/// </summary>
public sealed record ScanWorkspaceRequest(string RootPath, ScanOptions? Options = null);