namespace Atlasum.SecureSync;

/// <summary>
/// Represents a recipient-specific encrypted data-key envelope.
/// </summary>
public sealed class SyncRecipientEnvelope
{
    /// <summary>
    /// Reconstructs one validated recipient envelope from transport data.
    /// </summary>
    public SyncRecipientEnvelope(
        Guid recipientDeviceId,
        byte[] ephemeralPublicKey,
        byte[] salt,
        byte[] nonce,
        byte[] wrappedKey)
    {
        ValidateLength(ephemeralPublicKey, 32, nameof(ephemeralPublicKey));
        ValidateLength(salt, 32, nameof(salt));
        ValidateLength(nonce, SecureSyncCrypto.NonceLength, nameof(nonce));
        ValidateLength(wrappedKey, SecureSyncCrypto.KeyLength + SecureSyncCrypto.TagLength, nameof(wrappedKey));
        RecipientDeviceId = recipientDeviceId;
        EphemeralPublicKey = ephemeralPublicKey.ToArray();
        Salt = salt.ToArray();
        Nonce = nonce.ToArray();
        WrappedKey = wrappedKey.ToArray();
    }

    /// <summary>
    /// Gets the approved recipient identity.
    /// </summary>
    public Guid RecipientDeviceId { get; }

    internal byte[] EphemeralPublicKey { get; }
    internal byte[] Salt { get; }
    internal byte[] Nonce { get; }
    internal byte[] WrappedKey { get; }

    /// <summary>
    /// Gets a copy of the ephemeral X25519 public key.
    /// </summary>
    public byte[] GetEphemeralPublicKey() => EphemeralPublicKey.ToArray();

    /// <summary>
    /// Gets a copy of the HKDF salt.
    /// </summary>
    public byte[] GetSalt() => Salt.ToArray();

    /// <summary>
    /// Gets a copy of the AES-GCM nonce.
    /// </summary>
    public byte[] GetNonce() => Nonce.ToArray();

    /// <summary>
    /// Gets a copy of the encrypted data-key wrapper.
    /// </summary>
    public byte[] GetWrappedKey() => WrappedKey.ToArray();

    private static void ValidateLength(byte[] value, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value.Length != length)
        {
            throw new ArgumentException($"The {name} must contain exactly {length} bytes.", name);
        }
    }
}

/// <summary>
/// Describes an authenticated encrypted chunk without exposing plaintext.
/// </summary>
public sealed class SyncChunkDescriptor
{
    /// <summary>
    /// Reconstructs one validated chunk descriptor from transport data.
    /// </summary>
    public SyncChunkDescriptor(int index, byte[] nonce, int ciphertextLength, byte[] ciphertextHash)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ciphertextLength);
        ArgumentNullException.ThrowIfNull(nonce);
        ArgumentNullException.ThrowIfNull(ciphertextHash);
        if (nonce.Length != SecureSyncCrypto.NonceLength || ciphertextHash.Length != 32)
        {
            throw new ArgumentException("The chunk nonce or ciphertext digest has an invalid length.");
        }

        Index = index;
        Nonce = nonce.ToArray();
        CiphertextLength = ciphertextLength;
        CiphertextHash = ciphertextHash.ToArray();
    }

    /// <summary>
    /// Gets the stable zero-based chunk index.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the ciphertext length.
    /// </summary>
    public int CiphertextLength { get; }

    internal byte[] Nonce { get; }
    internal byte[] CiphertextHash { get; }

    /// <summary>
    /// Gets a copy of the chunk nonce.
    /// </summary>
    public byte[] GetNonce() => Nonce.ToArray();

    /// <summary>
    /// Gets a copy of the ciphertext digest.
    /// </summary>
    public byte[] GetCiphertextHash() => CiphertextHash.ToArray();
}

/// <summary>
/// Describes one versioned encrypted synchronization commit.
/// </summary>
public sealed class SyncManifest
{
    internal SyncManifest(
        Guid packageId,
        Guid commitId,
        string objectId,
        Guid originDeviceId,
        long version,
        long baseVersion,
        long plaintextLength,
        byte[] plaintextHash,
        IReadOnlyList<SyncRecipientEnvelope> recipients,
        IReadOnlyList<SyncChunkDescriptor> chunks,
        byte[] signature)
    {
        PackageId = packageId;
        CommitId = commitId;
        ObjectId = objectId;
        OriginDeviceId = originDeviceId;
        Version = version;
        BaseVersion = baseVersion;
        PlaintextLength = plaintextLength;
        PlaintextHash = plaintextHash.ToArray();
        Recipients = recipients.ToArray();
        Chunks = chunks.ToArray();
        Signature = signature.ToArray();
    }

    /// <summary>
    /// Reconstructs and validates a signed manifest received from a transport.
    /// </summary>
    public static SyncManifest FromWire(
        Guid packageId,
        Guid commitId,
        string objectId,
        Guid originDeviceId,
        long version,
        long baseVersion,
        long plaintextLength,
        byte[] plaintextHash,
        IReadOnlyList<SyncRecipientEnvelope> recipients,
        IReadOnlyList<SyncChunkDescriptor> chunks,
        byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(plaintextHash);
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(signature);
        if (signature.Length != 64 || plaintextHash.Length != 32 || recipients.Count == 0 || chunks.Count == 0)
        {
            throw new ArgumentException("The signed SecureSync manifest contains invalid required fields.");
        }

        return new SyncManifest(
            packageId,
            commitId,
            objectId,
            originDeviceId,
            version,
            baseVersion,
            plaintextLength,
            plaintextHash,
            recipients,
            chunks,
            signature);
    }

    /// <summary>
    /// Gets the transfer package identity.
    /// </summary>
    public Guid PackageId { get; }

    /// <summary>
    /// Gets the idempotent commit identity.
    /// </summary>
    public Guid CommitId { get; }

    /// <summary>
    /// Gets the opaque object identity.
    /// </summary>
    public string ObjectId { get; }

    /// <summary>
    /// Gets the originating approved device identity.
    /// </summary>
    public Guid OriginDeviceId { get; }

    /// <summary>
    /// Gets the strictly increasing object version.
    /// </summary>
    public long Version { get; }

    /// <summary>
    /// Gets the version this update expects to replace.
    /// </summary>
    public long BaseVersion { get; }

    /// <summary>
    /// Gets the plaintext length; only length metadata is visible to transport.
    /// </summary>
    public long PlaintextLength { get; }

    internal byte[] PlaintextHash { get; }

    /// <summary>
    /// Gets the recipient key envelopes.
    /// </summary>
    public IReadOnlyList<SyncRecipientEnvelope> Recipients { get; }

    /// <summary>
    /// Gets public chunk descriptors.
    /// </summary>
    public IReadOnlyList<SyncChunkDescriptor> Chunks { get; }

    internal byte[] Signature { get; }

    /// <summary>
    /// Gets a copy of the committed plaintext digest.
    /// </summary>
    public byte[] GetPlaintextHash() => PlaintextHash.ToArray();

    /// <summary>
    /// Gets a copy of the Ed25519 manifest signature.
    /// </summary>
    public byte[] GetSignature() => Signature.ToArray();
}

internal sealed class EncryptedSyncPackage
{
    internal required SyncManifest Manifest { get; init; }
    internal required IReadOnlyList<EncryptedSyncChunk> Chunks { get; init; }
}

/// <summary>
/// Represents encrypted chunk data written to a synchronization transport.
/// </summary>
public sealed class EncryptedSyncChunk
{
    /// <summary>
    /// Reconstructs one validated encrypted chunk from a transport.
    /// </summary>
    public EncryptedSyncChunk(Guid packageId, int index, byte[] ciphertext)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentNullException.ThrowIfNull(ciphertext);
        if (ciphertext.Length == 0 || ciphertext.Length > 256 * 1024 + SecureSyncCrypto.TagLength)
        {
            throw new ArgumentException("The encrypted chunk length is outside the supported preview limit.", nameof(ciphertext));
        }

        PackageId = packageId;
        Index = index;
        Ciphertext = ciphertext.ToArray();
    }

    /// <summary>
    /// Gets the package identity.
    /// </summary>
    public Guid PackageId { get; }

    /// <summary>
    /// Gets the chunk index.
    /// </summary>
    public int Index { get; }

    internal byte[] Ciphertext { get; }

    /// <summary>
    /// Gets a copy of the encrypted ciphertext bytes.
    /// </summary>
    public byte[] GetCiphertextCopy() => Ciphertext.ToArray();
}
