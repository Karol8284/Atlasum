using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Atlasum.Vault.Internal;

namespace Atlasum.Vault;

/// <summary>
/// Creates and opens local Atlasum Vault V1 files without integrating them into catalog hosts.
/// </summary>
public static class VaultStore
{
    /// <summary>
    /// Creates an encrypted local vault and returns the independently stored recovery token.
    /// </summary>
    public static VaultCreationResult Create(string vaultPath, ReadOnlyMemory<char> password)
    {
        var fullPath = GetFullPath(vaultPath);
        using var fileLock = VaultFileLock.Acquire(fullPath);
        if (File.Exists(fullPath))
        {
            throw new VaultUnavailableException($"A vault already exists at the selected path: {fullPath}");
        }

        var passwordBytes = VaultCrypto.NormalizePassword(password);
        var recoveryToken = VaultCrypto.RandomBytes(VaultCrypto.KeyLength);
        var dataKey = VaultCrypto.RandomBytes(VaultCrypto.KeyLength);
        try
        {
            var vaultId = Guid.NewGuid();
            var passwordWrapper = CreateWrapper(
                VaultWrapperType.Password,
                vaultId,
                dataEpoch: 1,
                dataKey,
                passwordBytes);
            var recoveryWrapper = CreateWrapper(
                VaultWrapperType.Recovery,
                vaultId,
                dataEpoch: 1,
                dataKey,
                recoveryToken);
            var passwordWrapperBytes = VaultBinaryCodec.Serialize(passwordWrapper);
            var recoveryWrapperBytes = VaultBinaryCodec.Serialize(recoveryWrapper);
            var catalogNonce = VaultCrypto.RandomBytes(VaultCrypto.NonceLength);
            var payloadNonce = VaultCrypto.RandomBytes(VaultCrypto.NonceLength);
            var payload = VaultPayloadCodec.Serialize(new VaultDocument());
            var encryptedPayload = VaultCrypto.Encrypt(
                dataKey,
                payloadNonce,
                payload,
                VaultBinaryCodec.BuildPayloadAssociatedData(vaultId, dataEpoch: 1));
            var catalogData = VaultBinaryCodec.BuildCatalogAssociatedData(
                vaultId,
                generation: 1,
                dataEpoch: 1,
                passwordWrapper,
                recoveryWrapper,
                passwordWrapperBytes,
                recoveryWrapperBytes,
                payloadNonce,
                encryptedPayload);
            var catalogTag = VaultCrypto.Encrypt(dataKey, catalogNonce, [], catalogData);
            var bytes = VaultBinaryCodec.Serialize(
                vaultId,
                generation: 1,
                dataEpoch: 1,
                passwordWrapper,
                recoveryWrapper,
                catalogNonce,
                catalogTag,
                payloadNonce,
                encryptedPayload);
            VaultAtomicCommit.Replace(fullPath, bytes);
            return new VaultCreationResult(fullPath, recoveryToken.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(dataKey);
            CryptographicOperations.ZeroMemory(recoveryToken);
        }
    }

    /// <summary>
    /// Rotates password and recovery wrappers with a valid recovery token while keeping the vault locked.
    /// </summary>
    public static VaultRecoveryResult Recover(
        string vaultPath,
        string recoveryToken,
        ReadOnlyMemory<char> newPassword) =>
        Recover(vaultPath, recoveryToken, newPassword, commitFault: null);

    /// <summary>
    /// Rotates recovery credentials only when the Vault ID matches the registered ID.
    /// </summary>
    public static VaultRecoveryResult Recover(
        string vaultPath,
        string recoveryToken,
        ReadOnlyMemory<char> newPassword,
        Guid expectedVaultId)
    {
        if (expectedVaultId == Guid.Empty)
        {
            throw new ArgumentException(
                "The expected Vault ID is required.",
                nameof(expectedVaultId));
        }

        return RecoverCore(
            vaultPath,
            recoveryToken,
            newPassword,
            commitFault: null,
            expectedVaultId);
    }

    /// <summary>
    /// Opens a vault exclusively and verifies all wrapper, manifest and payload tags.
    /// </summary>
    public static VaultSession Open(string vaultPath, ReadOnlyMemory<char> password)
    {
        return OpenCore(vaultPath, password, expectedVaultId: null);
    }

    /// <summary>
    /// Opens a Vault only when its stable opaque ID matches the registered ID.
    /// </summary>
    public static VaultSession Open(
        string vaultPath,
        ReadOnlyMemory<char> password,
        Guid expectedVaultId)
    {
        if (expectedVaultId == Guid.Empty)
        {
            throw new ArgumentException(
                "The expected Vault ID is required.",
                nameof(expectedVaultId));
        }

        return OpenCore(vaultPath, password, expectedVaultId);
    }

    private static VaultSession OpenCore(
        string vaultPath,
        ReadOnlyMemory<char> password,
        Guid? expectedVaultId)
    {
        var fullPath = GetFullPath(vaultPath);
        if (!File.Exists(fullPath))
        {
            throw new VaultUnavailableException($"The vault does not exist: {fullPath}");
        }

        var fileLock = VaultFileLock.Acquire(fullPath);
        try
        {
            if (!File.Exists(fullPath))
            {
                throw new VaultUnavailableException($"The vault does not exist: {fullPath}");
            }

            var snapshot = ReadSnapshot(fullPath);
            var file = snapshot.File;
            if (expectedVaultId.HasValue &&
                file.VaultId != expectedVaultId.Value)
            {
                throw new VaultUnavailableException(
                    "The Vault file does not match the registered Vault ID.");
            }
            var passwordBytes = VaultCrypto.NormalizePassword(password);
            byte[] dataKey;
            try
            {
                var keyEncryptionKey = VaultCrypto.DeriveKey(passwordBytes, file.PasswordWrapper);
                try
                {
                    dataKey = VaultCrypto.Decrypt(
                        keyEncryptionKey,
                        file.PasswordWrapper.Nonce,
                        file.PasswordWrapper.EncryptedKey,
                        VaultBinaryCodec.BuildWrapperAssociatedData(file, file.PasswordWrapper));
                }
                catch (InvalidCipherTextException exception)
                {
                    throw new VaultCredentialException(exception);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(keyEncryptionKey);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
            }

            try
            {
                VerifyCatalog(file, dataKey);
                try
                {
                    var payload = VaultCrypto.Decrypt(
                        dataKey,
                        file.PayloadNonce,
                        file.Payload,
                        VaultBinaryCodec.BuildPayloadAssociatedData(file.VaultId, file.DataEpoch));
                    try
                    {
                        var document = VaultPayloadCodec.Parse(payload);
                        return VaultSession.Create(
                            fullPath,
                            fileLock,
                            file,
                            document,
                            dataKey,
                            snapshot.Digest);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(payload);
                    }
                }
                catch (InvalidCipherTextException exception)
                {
                    throw new VaultCorruptedException(
                        "The encrypted vault payload failed authenticated verification.",
                        exception);
                }
            }
            catch
            {
                CryptographicOperations.ZeroMemory(dataKey);
                throw;
            }
        }
        catch
        {
            fileLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets a safe structural status without deriving or retaining any key.
    /// </summary>
    public static VaultStatus GetStatus(string vaultPath)
    {
        var fullPath = GetFullPath(vaultPath);
        if (!File.Exists(fullPath))
        {
            return VaultStatus.Unavailable;
        }

        try
        {
            ReadFile(fullPath);
            return VaultStatus.Locked;
        }
        catch (VaultCorruptedException)
        {
            return VaultStatus.Corrupted;
        }
        catch (VaultException)
        {
            return VaultStatus.Unavailable;
        }
        catch (IOException)
        {
            return VaultStatus.Unavailable;
        }
        catch (UnauthorizedAccessException)
        {
            return VaultStatus.Unavailable;
        }
    }

    /// <summary>
    /// Structurally verifies a vault without claiming authenticated payload integrity.
    /// </summary>
    public static VaultVerificationResult Verify(string vaultPath)
    {
        try
        {
            ReadFile(GetFullPath(vaultPath));
            return VaultVerificationResult.Success(VaultVerificationLevel.Structural);
        }
        catch (Exception exception) when (
            exception is VaultException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return VaultVerificationResult.Failure(
                VaultVerificationLevel.Structural,
                exception.Message);
        }
    }

    /// <summary>
    /// Gets the stable opaque Vault identifier without deriving or returning key material.
    /// </summary>
    public static Guid GetVaultId(string vaultPath)
    {
        var fullPath = GetFullPath(vaultPath);
        if (!File.Exists(fullPath))
        {
            throw new VaultUnavailableException(
                "The vault file does not exist.");
        }

        try
        {
            using var stream = File.OpenRead(fullPath);
            return VaultBinaryCodec.ReadVaultId(stream);
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The vault header could not be read.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The vault file is not accessible.", exception);
        }
    }

    internal static VaultSession Open(
        string vaultPath,
        ReadOnlyMemory<char> password,
        IVaultCommitFault? commitFault)
    {
        var session = Open(vaultPath, password);
        session.CommitFault = commitFault;
        return session;
    }

    internal static VaultRecoveryResult Recover(
        string vaultPath,
        string recoveryToken,
        ReadOnlyMemory<char> newPassword,
        IVaultCommitFault? commitFault)
    {
        return RecoverCore(
            vaultPath,
            recoveryToken,
            newPassword,
            commitFault,
            expectedVaultId: null);
    }

    private static VaultRecoveryResult RecoverCore(
        string vaultPath,
        string recoveryToken,
        ReadOnlyMemory<char> newPassword,
        IVaultCommitFault? commitFault,
        Guid? expectedVaultId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recoveryToken);
        var fullPath = GetFullPath(vaultPath);
        if (!File.Exists(fullPath))
        {
            throw new VaultUnavailableException($"The vault does not exist: {fullPath}");
        }

        using var fileLock = VaultFileLock.Acquire(fullPath);
        var source = ReadFile(fullPath);
        if (expectedVaultId.HasValue &&
            source.VaultId != expectedVaultId.Value)
        {
            throw new VaultUnavailableException(
                "The Vault file does not match the registered Vault ID.");
        }
        var tokenBytes = VaultCrypto.HexToBytes(recoveryToken);
        var passwordBytes = VaultCrypto.NormalizePassword(newPassword);
        byte[]? dataKey = null;
        var replacementToken = VaultCrypto.RandomBytes(VaultCrypto.KeyLength);
        VaultDocument? document = null;
        try
        {
            var recoveryKey = VaultCrypto.DeriveKey(tokenBytes, source.RecoveryWrapper);
            try
            {
                try
                {
                    dataKey = VaultCrypto.Decrypt(
                        recoveryKey,
                        source.RecoveryWrapper.Nonce,
                        source.RecoveryWrapper.EncryptedKey,
                        VaultBinaryCodec.BuildWrapperAssociatedData(source, source.RecoveryWrapper));
                }
                catch (InvalidCipherTextException exception)
                {
                    throw new VaultCredentialException(exception);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(recoveryKey);
            }

            VerifyCatalog(source, dataKey);
            var payload = VaultCrypto.Decrypt(
                dataKey,
                source.PayloadNonce,
                source.Payload,
                VaultBinaryCodec.BuildPayloadAssociatedData(source.VaultId, source.DataEpoch));
            try
            {
                document = VaultPayloadCodec.Parse(payload);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(payload);
            }

            var passwordWrapper = CreateWrapper(
                VaultWrapperType.Password,
                source.VaultId,
                source.DataEpoch,
                dataKey,
                passwordBytes,
                checked(source.PasswordWrapper.Epoch + 1));
            var recoveryWrapper = CreateWrapper(
                VaultWrapperType.Recovery,
                source.VaultId,
                source.DataEpoch,
                dataKey,
                replacementToken,
                checked(source.RecoveryWrapper.Epoch + 1));
            var bytes = Serialize(
                source,
                dataKey,
                document,
                checked(source.Generation + 1),
                passwordWrapper,
                recoveryWrapper);
            VaultAtomicCommit.Replace(fullPath, bytes, commitFault);
            return new VaultRecoveryResult(fullPath, replacementToken.ToArray());
        }
        catch (InvalidCipherTextException exception)
        {
            throw new VaultCorruptedException(
                "The encrypted vault payload failed authenticated verification.",
                exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(replacementToken);
            if (dataKey is not null)
            {
                CryptographicOperations.ZeroMemory(dataKey);
            }

            if (document is not null)
            {
                VaultPayloadCodec.Clear(document);
            }
        }
    }

    internal static byte[] Serialize(
        VaultFile source,
        byte[] dataKey,
        VaultDocument document,
        ulong generation,
        VaultWrapper? passwordWrapper = null,
        VaultWrapper? recoveryWrapper = null)
    {
        var activePasswordWrapper = passwordWrapper ?? source.PasswordWrapper;
        var activeRecoveryWrapper = recoveryWrapper ?? source.RecoveryWrapper;
        var passwordWrapperBytes = VaultBinaryCodec.Serialize(activePasswordWrapper);
        var recoveryWrapperBytes = VaultBinaryCodec.Serialize(activeRecoveryWrapper);
        var catalogNonce = VaultCrypto.RandomBytes(VaultCrypto.NonceLength);
        var payloadPlaintext = VaultPayloadCodec.Serialize(document);
        try
        {
            var payloadNonce = VaultCrypto.RandomBytes(VaultCrypto.NonceLength);
            var encryptedPayload = VaultCrypto.Encrypt(
                dataKey,
                payloadNonce,
                payloadPlaintext,
                VaultBinaryCodec.BuildPayloadAssociatedData(source.VaultId, source.DataEpoch));
            var catalogData = VaultBinaryCodec.BuildCatalogAssociatedData(
                source.VaultId,
                generation,
                source.DataEpoch,
                activePasswordWrapper,
                activeRecoveryWrapper,
                passwordWrapperBytes,
                recoveryWrapperBytes,
                payloadNonce,
                encryptedPayload);
            var catalogTag = VaultCrypto.Encrypt(dataKey, catalogNonce, [], catalogData);
            return VaultBinaryCodec.Serialize(
                source.VaultId,
                generation,
                source.DataEpoch,
                activePasswordWrapper,
                activeRecoveryWrapper,
                catalogNonce,
                catalogTag,
                payloadNonce,
                encryptedPayload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payloadPlaintext);
        }
    }

    internal static VaultFile ReadFile(string fullPath)
    {
        return ReadSnapshot(fullPath).File;
    }

    internal static VaultFileSnapshot ReadSnapshot(string fullPath)
    {
        try
        {
            var fileInfo = new FileInfo(fullPath);
            if (!fileInfo.Exists)
            {
                throw new VaultUnavailableException($"The vault does not exist: {fullPath}");
            }

            if (fileInfo.Length > VaultBinaryCodec.MaximumFileLength)
            {
                throw new VaultCorruptedException("The vault exceeds the supported V1 file size limit.");
            }

            var bytes = File.ReadAllBytes(fullPath);
            var file = VaultBinaryCodec.Parse(bytes);
            var digest = VaultCrypto.Sha256(bytes);
            CryptographicOperations.ZeroMemory(bytes);
            return new VaultFileSnapshot(file, digest);
        }
        catch (VaultException)
        {
            throw;
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The vault file could not be read.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The vault file is not accessible.", exception);
        }
    }

    internal static void VerifyCatalog(VaultFile file, byte[] dataKey)
    {
        try
        {
            var expectedTag = VaultCrypto.Encrypt(
                dataKey,
                file.CatalogNonce,
                [],
                VaultBinaryCodec.BuildCatalogAssociatedData(file));
            if (!CryptographicOperations.FixedTimeEquals(expectedTag, file.CatalogTag))
            {
                throw new VaultCorruptedException("The authenticated wrapper catalog is invalid.");
            }
        }
        catch (InvalidCipherTextException exception)
        {
            throw new VaultCorruptedException("The authenticated wrapper catalog is invalid.", exception);
        }
    }

    internal static string GetFullPath(string vaultPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultPath);
        var fullPath = Path.GetFullPath(vaultPath);
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new ArgumentException("The vault path must include a parent directory.", nameof(vaultPath));
        }

        EnsurePathHasNoReparsePoints(fullPath);
        return fullPath;
    }

    internal static void EnsurePathHasNoReparsePoints(string path)
    {
        try
        {
            if (File.Exists(path) &&
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new VaultUnavailableException("The vault path cannot be a symbolic link or reparse point.");
            }

            DirectoryInfo? directory = new(Path.GetDirectoryName(path)!);
            while (directory is not null)
            {
                if (directory.Exists &&
                    (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new VaultUnavailableException("The vault path cannot cross a symbolic link or reparse point.");
                }

                directory = directory.Parent;
            }
        }
        catch (IOException exception)
        {
            throw new VaultUnavailableException("The vault path could not be validated.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new VaultUnavailableException("The vault path is not accessible.", exception);
        }
    }

    private static VaultWrapper CreateWrapper(
        VaultWrapperType type,
        Guid vaultId,
        ulong dataEpoch,
        byte[] dataKey,
        byte[] secret,
        ulong epoch = 1)
    {
        var wrapper = new VaultWrapper
        {
            Id = Guid.NewGuid(),
            Type = type,
            Epoch = epoch,
            Salt = VaultCrypto.RandomBytes(VaultCrypto.SaltLength),
            MemoryKiB = VaultCrypto.MemoryKiB,
            Iterations = VaultCrypto.Iterations,
            Parallelism = VaultCrypto.Parallelism,
            Nonce = VaultCrypto.RandomBytes(VaultCrypto.NonceLength),
            EncryptedKey = []
        };
        var keyEncryptionKey = VaultCrypto.DeriveKey(secret, wrapper);
        try
        {
            wrapper = new VaultWrapper
            {
                Id = wrapper.Id,
                Type = wrapper.Type,
                Epoch = wrapper.Epoch,
                Salt = wrapper.Salt,
                MemoryKiB = wrapper.MemoryKiB,
                Iterations = wrapper.Iterations,
                Parallelism = wrapper.Parallelism,
                Nonce = wrapper.Nonce,
                EncryptedKey = VaultCrypto.Encrypt(
                    keyEncryptionKey,
                    wrapper.Nonce,
                    dataKey,
                    VaultBinaryCodec.BuildWrapperAssociatedData(vaultId, dataEpoch, wrapper))
            };
            return wrapper;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyEncryptionKey);
        }
    }
}
