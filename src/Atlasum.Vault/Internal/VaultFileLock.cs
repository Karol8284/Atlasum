namespace Atlasum.Vault.Internal;

internal sealed class VaultFileLock : IDisposable
{
    private readonly FileStream _stream;
    private bool _disposed;

    private VaultFileLock(FileStream stream)
    {
        _stream = stream;
    }

    internal static VaultFileLock Acquire(string vaultPath)
    {
        var lockPath = vaultPath + ".lock";
        VaultStore.EnsurePathHasNoReparsePoints(lockPath);
        var directory = Path.GetDirectoryName(vaultPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new VaultUnavailableException("The vault path must include a parent directory.");
        }

        Directory.CreateDirectory(directory);
        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new VaultFileLock(stream);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException(
                "The vault is already open by another Atlasum process.",
                exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The vault directory is not accessible.", exception);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}
