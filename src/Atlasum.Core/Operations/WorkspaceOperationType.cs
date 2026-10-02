namespace Atlasum.Core.Operations;

/// <summary>
/// Identifies a physical change that can be planned for a private workspace.
/// </summary>
public enum WorkspaceOperationType
{
    CreateDirectory,
    Move,
    Copy,
    Rename,
    DeleteToRecycleBin
}

/// <summary>
/// Represents the lifecycle of a saved workspace operation plan.
/// </summary>
public enum OperationPlanStatus
{
    Draft,
    Validated,
    Approved,
    Running,
    Completed,
    Failed,
    PartiallyCompleted,
    RolledBack
}