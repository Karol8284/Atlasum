namespace Atlasum.Vault.Internal;

internal static class VaultAtomicCommit
{
    internal static void Replace(string destinationPath, byte[] bytes, IVaultCommitFault? fault = null) =>
        Publish(destinationPath, bytes, overwrite: true, fault);

    internal static void PublishNew(string destinationPath, byte[] bytes)
    {
        Publish(destinationPath, bytes, overwrite: false);
    }

    internal static Task ReplaceAsync(
        string destinationPath,
        byte[] bytes,
        IVaultCommitFault? fault = null,
        CancellationToken cancellationToken = default) =>
        PublishAsync(destinationPath, bytes, fault, cancellationToken);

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

    private static async Task PublishAsync(
        string destinationPath,
        byte[] bytes,
        IVaultCommitFault? fault,
        CancellationToken cancellationToken)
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
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.ReadWrite,
                             FileShare.None,
                             bufferSize: 64 * 1024,
                             FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(
                        temporaryPath,
                        UnixFileMode.UserRead |
                        UnixFileMode.UserWrite);
                }

                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            fault?.BeforeReplace();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullDestinationPath, overwrite: true);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException(
                "The vault file could not be atomically replaced.",
                exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException(
                "The vault file could not be written.",
                exception);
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
