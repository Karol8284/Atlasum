namespace Atlasum.Core.Operations;

/// <summary>
/// Creates scoped drafts that capture the state required for later validation.
/// </summary>
public sealed class WorkspaceOperationPlanner
{
    private readonly IWorkspaceStateReader _stateReader;

    /// <summary>
    /// Creates a planner that reads path state through an infrastructure adapter.
    /// </summary>
    public WorkspaceOperationPlanner(IWorkspaceStateReader stateReader)
    {
        _stateReader = stateReader ?? throw new ArgumentNullException(nameof(stateReader));
    }

    /// <summary>
    /// Creates a directory plan within a supplied workspace root.
    /// </summary>
    public WorkspaceOperationPlan CreateDirectory(string scopeRootPath, string destinationPath, string? reason = null)
    {
        return Create(
            WorkspaceOperationType.CreateDirectory,
            scopeRootPath,
            sourcePath: null,
            destinationPath,
            reason);
    }

    /// <summary>
    /// Creates a move plan within a supplied workspace root.
    /// </summary>
    public WorkspaceOperationPlan CreateMove(string scopeRootPath, string sourcePath, string destinationPath, string? reason = null)
    {
        return Create(WorkspaceOperationType.Move, scopeRootPath, sourcePath, destinationPath, reason);
    }

    /// <summary>
    /// Creates a copy plan within a supplied workspace root.
    /// </summary>
    public WorkspaceOperationPlan CreateCopy(string scopeRootPath, string sourcePath, string destinationPath, string? reason = null)
    {
        return Create(WorkspaceOperationType.Copy, scopeRootPath, sourcePath, destinationPath, reason);
    }

    /// <summary>
    /// Creates a rename plan that cannot move an item outside of its current directory.
    /// </summary>
    public WorkspaceOperationPlan CreateRename(string scopeRootPath, string sourcePath, string newName, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        if (!string.Equals(Path.GetFileName(newName), newName, StringComparison.Ordinal))
        {
            throw new ArgumentException("A new name must not contain a directory separator.", nameof(newName));
        }

        var normalizedScopeRootPath = Path.GetFullPath(scopeRootPath);
        var normalizedSourcePath = ResolveWithinScope(normalizedScopeRootPath, sourcePath, nameof(sourcePath));
        var sourceDirectory = Path.GetDirectoryName(normalizedSourcePath)
            ?? throw new ArgumentException("The source path must have a parent directory.", nameof(sourcePath));
        var destinationPath = Path.Combine(sourceDirectory, newName);

        return Create(
            WorkspaceOperationType.Rename,
            normalizedScopeRootPath,
            normalizedSourcePath,
            destinationPath,
            reason);
    }

    /// <summary>
    /// Creates a plan to move an item to the operating system recycle bin.
    /// </summary>
    public WorkspaceOperationPlan CreateDeleteToRecycleBin(string scopeRootPath, string sourcePath, string? reason = null)
    {
        return Create(WorkspaceOperationType.DeleteToRecycleBin, scopeRootPath, sourcePath, destinationPath: null, reason);
    }

    private WorkspaceOperationPlan Create(
        WorkspaceOperationType type,
        string scopeRootPath,
        string? sourcePath,
        string? destinationPath,
        string? reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeRootPath);

        var normalizedScopeRootPath = Path.GetFullPath(scopeRootPath);
        var normalizedSourcePath = sourcePath is null
            ? null
            : ResolveWithinScope(normalizedScopeRootPath, sourcePath, nameof(sourcePath));
        var normalizedDestinationPath = destinationPath is null
            ? null
            : ResolveWithinScope(normalizedScopeRootPath, destinationPath, nameof(destinationPath));

        return new WorkspaceOperationPlan(
            Guid.NewGuid(),
            type,
            normalizedScopeRootPath,
            normalizedSourcePath,
            normalizedDestinationPath,
            normalizedSourcePath is null ? null : _stateReader.GetPathState(normalizedSourcePath),
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            DateTime.UtcNow,
            OperationPlanStatus.Draft);
    }

    private static string ResolveWithinScope(string scopeRootPath, string candidatePath, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath, parameterName);

        var fullPath = Path.IsPathFullyQualified(candidatePath)
            ? Path.GetFullPath(candidatePath)
            : Path.GetFullPath(Path.Combine(scopeRootPath, candidatePath));

        if (!IsWithinScope(scopeRootPath, fullPath))
        {
            throw new ArgumentException("The path must be inside the workspace root.", parameterName);
        }

        return fullPath;
    }

    internal static bool IsWithinScope(string scopeRootPath, string candidatePath)
    {
        var relativePath = Path.GetRelativePath(scopeRootPath, candidatePath);
        return relativePath == "."
            || (!Path.IsPathRooted(relativePath)
                && !string.Equals(relativePath, "..", StringComparison.Ordinal)
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }
}