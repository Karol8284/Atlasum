namespace Atlasum.Vault;

/// <summary>
/// Describes an encrypted object package without plaintext or provider credentials.
/// </summary>
public sealed record EncryptedObjectPackage
{
    /// <summary>
    /// Creates a validated encrypted package descriptor.
    /// </summary>
    public EncryptedObjectPackage(
        Guid objectId,
        ulong generation,
        long length,
        string contentHash,
        ulong encryptionEpoch)
    {
        if (objectId == Guid.Empty)
        {
            throw new ArgumentException("An encrypted object ID is required.", nameof(objectId));
        }

        if (generation == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(generation),
                "The encrypted object generation must be greater than zero.");
        }

        if (length <= 0 || length > 64L * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                "The encrypted object length is outside the M3 preview limit.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        if (contentHash.Length != 64 ||
            !contentHash.All(character => char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException(
                "The content hash must be a 32-byte SHA-256 hex digest.",
                nameof(contentHash));
        }

        if (encryptionEpoch == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(encryptionEpoch),
                "The encryption epoch must be greater than zero.");
        }

        ObjectId = objectId;
        Generation = generation;
        Length = length;
        ContentHash = contentHash.ToLowerInvariant();
        EncryptionEpoch = encryptionEpoch;
    }

    /// <summary>Gets the opaque encrypted object ID.</summary>
    public Guid ObjectId { get; }
    /// <summary>Gets the package generation.</summary>
    public ulong Generation { get; }
    /// <summary>Gets the ciphertext length.</summary>
    public long Length { get; }
    /// <summary>Gets the ciphertext SHA-256 digest.</summary>
    public string ContentHash { get; }
    /// <summary>Gets the Vault encryption epoch.</summary>
    public ulong EncryptionEpoch { get; }
}

/// <summary>
/// Indicates whether an encrypted package is pending or committed.
/// </summary>
public enum EncryptedBlobState
{
    /// <summary>The package is prepared but not published as committed.</summary>
    Pending,
    /// <summary>The package passed verification and was published.</summary>
    Committed
}

/// <summary>
/// Describes provider-independent receipt information for an encrypted object.
/// </summary>
public sealed record EncryptedBlobReceipt(
    Guid ObjectId,
    ulong Generation,
    string OpaqueVersion,
    string ETag,
    EncryptedBlobState State);

/// <summary>
/// Reports cryptographic verification of one encrypted object package.
/// </summary>
public sealed record EncryptedBlobVerificationResult(
    bool IsValid,
    EncryptedBlobState State,
    string? Failure);

/// <summary>
/// Stores ciphertext only and exposes no plaintext or provider credentials.
/// </summary>
public interface IEncryptedBlobStore
{
    /// <summary>Prepares ciphertext without publishing it as committed.</summary>
    Task<EncryptedBlobReceipt> PutAsync(
        EncryptedObjectPackage package,
        Stream ciphertext,
        CancellationToken cancellationToken = default);

    /// <summary>Reads a range only from a committed ciphertext object.</summary>
    Task<Stream> GetRangeAsync(
        Guid objectId,
        ulong generation,
        long offset,
        long length,
        CancellationToken cancellationToken = default);

    /// <summary>Verifies the length and SHA-256 digest of a package.</summary>
    Task<EncryptedBlobVerificationResult> VerifyAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default);

    /// <summary>Deletes one pending package and its local manifest.</summary>
    Task DeletePendingAsync(
        Guid objectId,
        ulong generation,
        CancellationToken cancellationToken = default);

    /// <summary>Publishes a verified pending package as committed.</summary>
    Task<EncryptedBlobReceipt> CommitAsync(
        EncryptedObjectPackage package,
        CancellationToken cancellationToken = default);
}
