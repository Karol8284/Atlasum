using System.Diagnostics;
using Atlasum.Core.Inventory;

namespace Atlasum.Infrastructure.FileSystem;

public sealed class LocalMediaOpener : ILocalMediaOpener
{
    public void Open(string absolutePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absolutePath);
        var fullPath = Path.GetFullPath(absolutePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                "The media file no longer exists.",
                fullPath);
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = true
        });
    }
}
