using System.IO;

namespace Atlasum.Core.Inventory;

public sealed record FileRecord(
    string RelativePath,
    string Name,
    string Extension,
    long SizeBytes,
    DateTime CreatedTimeUtc,
    DateTime LastWriteTimeUtc,
    DateTime LastAccessTimeUtc,
    FileAttributes Attributes)
{
    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;

    public bool IsSystem => (Attributes & FileAttributes.System) != 0;
}