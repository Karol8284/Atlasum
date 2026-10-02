namespace Atlasum.Core.Operations;

/// <summary>
/// Provides the constrained physical file system operations required by approved plans.
/// </summary>
public interface IWorkspaceFileSystem : IWorkspaceStateReader
{
    /// <summary>
    /// Creates one directory at a previously validated path.
    /// </summary>
    void CreateDirectory(string path);

    /// <summary>
    /// Moves a file or directory to a previously validated empty destination.
    /// </summary>
    void Move(string sourcePath, string destinationPath);

    /// <summary>
    /// Copies a file or directory to a previously validated empty destination.
    /// </summary>
    void Copy(string sourcePath, string destinationPath);

    /// <summary>
    /// Sends a file or directory to the operating system recycle bin.
    /// </summary>
    void MoveToRecycleBin(string path);

    /// <summary>
    /// Deletes a directory only when it is empty.
    /// </summary>
    void DeleteEmptyDirectory(string path);
}