using System.IO;

namespace Atlasum.Core.Operations;

/// <summary>
/// Captures the safety-relevant state of a path at the time a plan is created.
/// </summary>
public sealed record PathState(
    bool Exists,
    bool IsDirectory,
    long? SizeBytes,
    DateTime? LastWriteTimeUtc,
    FileAttributes? Attributes)
{
    /// <summary>
    /// Gets a state representing a path that does not exist.
    /// </summary>
    public static PathState Missing { get; } = new(false, false, null, null, null);

    /// <summary>
    /// Gets whether the path is a symbolic link or another reparse point.
    /// </summary>
    public bool IsReparsePoint => Attributes is FileAttributes attributes
        && (attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// Checks whether a current state still matches the state captured in the plan.
    /// </summary>
    public bool Matches(PathState current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (Exists != current.Exists)
        {
            return false;
        }

        if (!Exists)
        {
            return true;
        }

        return IsDirectory == current.IsDirectory
            && SizeBytes == current.SizeBytes
            && LastWriteTimeUtc == current.LastWriteTimeUtc
            && IsReparsePoint == current.IsReparsePoint;
    }
}