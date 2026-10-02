namespace Atlasum.Core.Operations;

/// <summary>
/// Reads path state for validation without exposing physical write operations to the domain layer.
/// </summary>
public interface IWorkspaceStateReader
{
    /// <summary>
    /// Returns the current state of a file system path.
    /// </summary>
    PathState GetPathState(string path);
}