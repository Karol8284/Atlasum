namespace Atlasum.Vault.Internal;

internal static class VaultAtomicCommit
{
    internal static void Replace(string destinationPath, byte[] bytes, IVaultCommitFault? fault = null) =>
        Publish(destinationPath, bytes, overwrite: true, fault);

    internal static void PublishNew(string destinationPath, byte[] bytes)
    {
        Publish(destinationPath, bytes, overwrite: false);
    }

    private static void Publish(
        string destinationPath,
        byte[] bytes,
        bool overwrite,
        IVaultCommitFault? fault = null)
    {
        var fullDestinationPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestinationPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new VaultUnavailableException("The vault path must include a parent directory.");
        }

        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullDestinationPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.ReadWrite,
                       FileShare.None,
                       bufferSize: 64 * 1024,
                       FileOptions.WriteThrough))
            {
                       if (!OperatingSystem.IsWindows())
                       {
                           File.SetUnixFileMode(
                               temporaryPath,
                               UnixFileMode.UserRead |
                               UnixFileMode.UserWrite);
                       }

                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            fault?.BeforeReplace();
            File.Move(temporaryPath, fullDestinationPath, overwrite);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The vault file could not be atomically replaced.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The vault file could not be written.", exception);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

}
