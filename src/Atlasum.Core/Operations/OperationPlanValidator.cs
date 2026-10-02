namespace Atlasum.Core.Operations;

/// <summary>
/// Verifies that a saved plan is still safe immediately before approval or execution.
/// </summary>
public sealed class OperationPlanValidator
{
    private readonly IWorkspaceStateReader _stateReader;

    /// <summary>
    /// Creates a validator over current file system state.
    /// </summary>
    public OperationPlanValidator(IWorkspaceStateReader stateReader)
    {
        _stateReader = stateReader ?? throw new ArgumentNullException(nameof(stateReader));
    }

    /// <summary>
    /// Returns every detected violation without making any physical change.
    /// </summary>
    public OperationPlanValidationResult Validate(WorkspaceOperationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var errors = new List<string>();
        var scopeState = _stateReader.GetPathState(plan.ScopeRootPath);

        if (!scopeState.Exists || !scopeState.IsDirectory)
        {
            errors.Add("The workspace root does not exist or is not a directory.");
            return new OperationPlanValidationResult(errors);
        }

        if (scopeState.IsReparsePoint)
        {
            errors.Add("The workspace root cannot be a reparse point.");
        }

        switch (plan.Type)
        {
            case WorkspaceOperationType.CreateDirectory:
                ValidateDestination(plan, errors);
                break;
            case WorkspaceOperationType.Move:
            case WorkspaceOperationType.Copy:
                ValidateSource(plan, errors);
                ValidateDestination(plan, errors);
                break;
            case WorkspaceOperationType.Rename:
                ValidateSource(plan, errors);
                ValidateDestination(plan, errors);
                ValidateRename(plan, errors);
                break;
            case WorkspaceOperationType.DeleteToRecycleBin:
                ValidateSource(plan, errors);
                ValidateDelete(plan, errors);
                break;
            default:
                errors.Add($"Unsupported operation type: {plan.Type}.");
                break;
        }

        return new OperationPlanValidationResult(errors);
    }

    private void ValidateSource(WorkspaceOperationPlan plan, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(plan.SourcePath) || plan.ExpectedSourceState is null)
        {
            errors.Add("The plan does not contain an expected source state.");
            return;
        }

        if (!WorkspaceOperationPlanner.IsWithinScope(plan.ScopeRootPath, plan.SourcePath))
        {
            errors.Add("The source path is outside the workspace root.");
            return;
        }

        if (PathsEqual(plan.ScopeRootPath, plan.SourcePath))
        {
            errors.Add("The workspace root itself cannot be changed.");
            return;
        }

        var currentState = _stateReader.GetPathState(plan.SourcePath);

        if (!currentState.Exists)
        {
            errors.Add("The source path no longer exists.");
            return;
        }

        if (currentState.IsReparsePoint)
        {
            errors.Add("The source path cannot be a reparse point.");
        }

        if (!plan.ExpectedSourceState.Matches(currentState))
        {
            errors.Add("The source path changed after the plan was created.");
        }
    }

    private void ValidateDestination(WorkspaceOperationPlan plan, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(plan.DestinationPath))
        {
            errors.Add("The plan does not contain a destination path.");
            return;
        }

        if (!WorkspaceOperationPlanner.IsWithinScope(plan.ScopeRootPath, plan.DestinationPath))
        {
            errors.Add("The destination path is outside the workspace root.");
            return;
        }

        if (_stateReader.GetPathState(plan.DestinationPath).Exists)
        {
            errors.Add("The destination path already exists; overwriting is not allowed.");
        }

        var parentPath = Path.GetDirectoryName(plan.DestinationPath);
        if (string.IsNullOrWhiteSpace(parentPath))
        {
            errors.Add("The destination path must have a parent directory.");
            return;
        }

        var parentState = _stateReader.GetPathState(parentPath);
        if (!parentState.Exists || !parentState.IsDirectory)
        {
            errors.Add("The destination parent directory does not exist.");
        }
        else if (parentState.IsReparsePoint)
        {
            errors.Add("The destination parent directory cannot be a reparse point.");
        }
    }

    private static void ValidateRename(WorkspaceOperationPlan plan, List<string> errors)
    {
        var sourceDirectory = plan.SourcePath is null ? null : Path.GetDirectoryName(plan.SourcePath);
        var destinationDirectory = plan.DestinationPath is null ? null : Path.GetDirectoryName(plan.DestinationPath);

        if (sourceDirectory is null || destinationDirectory is null || !PathsEqual(sourceDirectory, destinationDirectory))
        {
            errors.Add("A rename must keep the item in its current directory.");
        }
    }

    private static void ValidateDelete(WorkspaceOperationPlan plan, List<string> errors)
    {
        if (plan.DestinationPath is not null)
        {
            errors.Add("A recycle-bin operation must not define a destination path.");
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}