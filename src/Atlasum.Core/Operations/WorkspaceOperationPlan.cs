namespace Atlasum.Core.Operations;

/// <summary>
/// Describes one explicit and auditable change to a file system workspace.
/// </summary>
public sealed record WorkspaceOperationPlan(
    Guid Id,
    WorkspaceOperationType Type,
    string ScopeRootPath,
    string? SourcePath,
    string? DestinationPath,
    PathState? ExpectedSourceState,
    string? Reason,
    DateTime CreatedAtUtc,
    OperationPlanStatus Status);