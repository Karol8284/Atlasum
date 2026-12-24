using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Atlasum.SecureSync;

/// <summary>
/// Creates and opens recipient-specific encrypted synchronization packages.
/// </summary>
public static class SecureSyncEnvelope
{
    private const int MaximumPlaintextLength = 64 * 1024 * 1024;
    private const int ChunkLength = 256 * 1024;

    /// <summary>
    /// Creates an encrypted package for all currently approved devices.
    /// </summary>
    internal static EncryptedSyncPackage Create(
        DeviceIdentity origin,
        DeviceTrustRegistry trust,
        string objectId,
        long baseVersion,
        long version,
        ReadOnlyMemory<byte> plaintext)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(trust);
        if (!trust.IsTrusted(origin.DeviceId))
        {
            throw new DeviceTrustException("The origin device is not currently trusted.");
        }

        if (version <= baseVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(version), "The new version must be greater than its base version.");
        }

        if (plaintext.Length > MaximumPlaintextLength)
        {
            throw new ArgumentOutOfRangeException(nameof(plaintext), "The synthetic preview supports at most 64 MiB.");
        }

        var packageId = Guid.NewGuid();
        var commitId = Guid.NewGuid();
        var dataKey = SecureSyncCrypto.RandomBytes(SecureSyncCrypto.KeyLength);
        try
        {
            var approvedDevices = trust.ApprovedDevices();
            if (approvedDevices.Count == 0)
            {
                throw new DeviceTrustException("No approved device is available for encryption.");
            }

            var recipients = approvedDevices
                .Select(device => WrapDataKey(
                    dataKey,
                    packageId,
                    objectId,
                    version,
                    origin.DeviceId,
                    device))
                .ToArray();
            var plaintextBytes = plaintext.ToArray();
            try
            {
                var chunks = EncryptChunks(
                    dataKey,
                    packageId,
                    objectId,
                    version,
                    origin.DeviceId,
                    plaintextBytes);
                var descriptors = chunks
                    .Select(chunk => new SyncChunkDescriptor(
                        chunk.Index,
                        chunk.Nonce,
                        chunk.Ciphertext.Length,
                        SecureSyncCrypto.Sha256(chunk.Ciphertext)))
                    .ToArray();
                var unsigned = new SyncManifest(
                    packageId,
                    commitId,
                    objectId,
                    origin.DeviceId,
                    version,
                    baseVersion,
                    plaintextBytes.Length,
                    SecureSyncCrypto.Sha256(plaintextBytes),
                    recipients,
                    descriptors,
                    []);
                var signature = origin.Sign(SyncPackageEncoding.ManifestAad(unsigned));
                var manifest = new SyncManifest(
                    packageId,
                    commitId,
                    objectId,
                    origin.DeviceId,
                    version,
                    baseVersion,
                    plaintextBytes.Length,
                    unsigned.PlaintextHash,
                    recipients,
                    descriptors,
                    signature);
                return new EncryptedSyncPackage
                {
                    Manifest = manifest,
                    Chunks = chunks.Select(chunk => new EncryptedSyncChunk(
                        packageId,
                        chunk.Index,
                        chunk.Ciphertext)).ToArray()
                };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintextBytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    /// <summary>
    /// Decrypts and verifies a package for the local approved device.
    /// </summary>
    internal static byte[] Open(
        DeviceIdentity localDevice,
        DeviceTrustRegistry trust,
        SyncManifest manifest,
        IReadOnlyList<EncryptedSyncChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(localDevice);
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(chunks);

        if (!trust.IsTrusted(localDevice.DeviceId) || !trust.IsTrusted(manifest.OriginDeviceId))
        {
            throw new DeviceTrustException("The local or origin device is not currently approved.");
        }

        var origin = trust.Get(manifest.OriginDeviceId);
        var unsigned = new SyncManifest(
            manifest.PackageId,
            manifest.CommitId,
            manifest.ObjectId,
            manifest.OriginDeviceId,
            manifest.Version,
            manifest.BaseVersion,
            manifest.PlaintextLength,
            manifest.PlaintextHash,
            manifest.Recipients,
            manifest.Chunks,
            []);
        if (!origin.Verify(SyncPackageEncoding.ManifestAad(unsigned), manifest.Signature))
        {
            throw new SecureSyncIntegrityException("The manifest signature is invalid.");
        }

        var recipient = manifest.Recipients.SingleOrDefault(
            item => item.RecipientDeviceId == localDevice.DeviceId)
            ?? throw new DeviceTrustException("The package has no key envelope for this device.");
        var shared = localDevice.CalculateAgreement(recipient.EphemeralPublicKey);
        var wrappingKey = SecureSyncCrypto.Derive(
            shared,
            recipient.Salt,
            SyncPackageEncoding.KeyInfo(
                manifest.PackageId,
                manifest.ObjectId,
                manifest.Version,
                manifest.OriginDeviceId,
                localDevice.DeviceId));
        byte[] dataKey;
        try
        {
            try
            {
                dataKey = SecureSyncCrypto.Decrypt(
                    wrappingKey,
                    recipient.Nonce,
                    recipient.WrappedKey,
                    SyncPackageEncoding.RecipientAad(
                        manifest.PackageId,
                        manifest.ObjectId,
                        manifest.Version,
                        manifest.OriginDeviceId,
                        localDevice.DeviceId,
                        recipient.EphemeralPublicKey,
                        recipient.Salt));
            }
            catch (InvalidCipherTextException exception)
            {
                throw new SecureSyncIntegrityException("The recipient key envelope is invalid.", exception);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(wrappingKey);
        }

        try
        {
            if (manifest.Chunks.Count != chunks.Count)
            {
                throw new SecureSyncIntegrityException("The committed chunk count does not match the manifest.");
            }

            var chunkByIndex = chunks.ToDictionary(chunk => chunk.Index);
            using var output = new MemoryStream(capacity: (int)manifest.PlaintextLength);
            foreach (var descriptor in manifest.Chunks.OrderBy(chunk => chunk.Index))
            {
                if (!chunkByIndex.TryGetValue(descriptor.Index, out var chunk))
                {
                    throw new SecureSyncIntegrityException("A required encrypted chunk is missing.");
                }

                if (chunk.Ciphertext.Length != descriptor.CiphertextLength ||
                    !CryptographicOperations.FixedTimeEquals(
                        SecureSyncCrypto.Sha256(chunk.Ciphertext),
                        descriptor.CiphertextHash))
                {
                    throw new SecureSyncIntegrityException("An encrypted chunk failed its committed digest.");
                }

                try
                {
                    var plaintextChunk = SecureSyncCrypto.Decrypt(
                        dataKey,
                        descriptor.Nonce,
                        chunk.Ciphertext,
                        SyncPackageEncoding.ChunkAad(
                            manifest.PackageId,
                            manifest.ObjectId,
                            manifest.Version,
                            descriptor.Index,
                            manifest.Chunks.Count,
                            manifest.OriginDeviceId));
                    try
                    {
                        output.Write(plaintextChunk);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plaintextChunk);
                    }
                }
                catch (InvalidCipherTextException exception)
                {
                    throw new SecureSyncIntegrityException("An encrypted chunk failed authentication.", exception);
                }
            }

            var result = output.ToArray();
            if (result.Length != manifest.PlaintextLength ||
                !CryptographicOperations.FixedTimeEquals(
                    SecureSyncCrypto.Sha256(result),
                    manifest.PlaintextHash))
            {
                CryptographicOperations.ZeroMemory(result);
                throw new SecureSyncIntegrityException("The decrypted object failed committed length or hash.");
            }

            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    private static SyncRecipientEnvelope WrapDataKey(
        byte[] dataKey,
        Guid packageId,
        string objectId,
        long version,
        Guid originDeviceId,
        DevicePublicIdentity recipient)
    {
        var ephemeralRandom = new SecureRandom();
        var generator = new X25519KeyPairGenerator();
        generator.Init(new X25519KeyGenerationParameters(ephemeralRandom));
        var ephemeral = generator.GenerateKeyPair();
        var ephemeralPrivate = (X25519PrivateKeyParameters)ephemeral.Private;
        var ephemeralPublic = ((X25519PublicKeyParameters)ephemeral.Public).GetEncoded();
        var agreement = new Org.BouncyCastle.Crypto.Agreement.X25519Agreement();
        agreement.Init(ephemeralPrivate);
        var shared = new byte[agreement.AgreementSize];
        agreement.CalculateAgreement(
            new X25519PublicKeyParameters(recipient.AgreementPublicKey),
            shared,
            0);
        var salt = SecureSyncCrypto.RandomBytes(32);
        var wrappingKey = SecureSyncCrypto.Derive(
            shared,
            salt,
            SyncPackageEncoding.KeyInfo(
                packageId,
                objectId,
                version,
                originDeviceId,
                recipient.DeviceId));
        var nonce = SecureSyncCrypto.RandomBytes(SecureSyncCrypto.NonceLength);
        try
        {
            return new SyncRecipientEnvelope(
                recipient.DeviceId,
                ephemeralPublic,
                salt,
                nonce,
                SecureSyncCrypto.Encrypt(
                    wrappingKey,
                    nonce,
                    dataKey,
                    SyncPackageEncoding.RecipientAad(
                        packageId,
                        objectId,
                        version,
                        originDeviceId,
                        recipient.DeviceId,
                        ephemeralPublic,
                        salt)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
            CryptographicOperations.ZeroMemory(wrappingKey);
        }
    }

    private static IReadOnlyList<EncryptedChunkWithNonce> EncryptChunks(
        byte[] dataKey,
        Guid packageId,
        string objectId,
        long version,
        Guid originDeviceId,
        byte[] plaintext)
    {
        var count = Math.Max(1, (plaintext.Length + ChunkLength - 1) / ChunkLength);
        var chunks = new List<EncryptedChunkWithNonce>(count);
        for (var index = 0; index < count; index++)
        {
            var offset = index * ChunkLength;
            var length = Math.Min(ChunkLength, plaintext.Length - offset);
            var chunkPlaintext = plaintext.AsSpan(offset, length).ToArray();
            var nonce = SecureSyncCrypto.RandomBytes(SecureSyncCrypto.NonceLength);
            try
            {
                chunks.Add(new EncryptedChunkWithNonce(
                    index,
                    nonce,
                    SecureSyncCrypto.Encrypt(
                        dataKey,
                        nonce,
                        chunkPlaintext,
                        SyncPackageEncoding.ChunkAad(
                            packageId,
                            objectId,
                            version,
                            index,
                            count,
                            originDeviceId))));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunkPlaintext);
            }
        }

        return chunks;
    }

    private sealed record EncryptedChunkWithNonce(int Index, byte[] Nonce, byte[] Ciphertext);
}

/// <summary>
/// Indicates that committed encrypted synchronization data failed authentication or integrity checks.
/// </summary>
public sealed class SecureSyncIntegrityException : Exception
{
    /// <summary>
    /// Creates a safe integrity failure.
    /// </summary>
    public SecureSyncIntegrityException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
