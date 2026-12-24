using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Atlasum.SecureSync;

/// <summary>
/// Stores only encrypted chunks and authenticated manifests for synthetic V6 tests.
/// </summary>
public sealed class InMemorySyncTransport : ISyncTransport
{
    private readonly ConcurrentDictionary<(Guid PackageId, int Index), EncryptedSyncChunk> _chunks = new();
    private readonly ConcurrentDictionary<Guid, SyncManifest> _manifests = new();

    /// <inheritdoc />
    public Task<SyncPutResult> PutChunkAsync(
        EncryptedSyncChunk chunk,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(chunk);
        var copy = new EncryptedSyncChunk(chunk.PackageId, chunk.Index, chunk.GetCiphertextCopy());
        var key = (chunk.PackageId, chunk.Index);
        while (true)
        {
            if (_chunks.TryGetValue(key, out var existing))
            {
                if (!CryptographicOperations.FixedTimeEquals(existing.Ciphertext, copy.Ciphertext))
                {
                    throw new SecureSyncTransportConflictException(
                        "An existing encrypted chunk has different content.");
                }

                return Task.FromResult(SyncPutResult.AlreadyPresent);
            }

            if (_chunks.TryAdd(key, copy))
            {
                return Task.FromResult(SyncPutResult.Created);
            }
        }
    }

    /// <inheritdoc />
    public Task<EncryptedSyncChunk> GetChunkAsync(
        Guid packageId,
        int chunkIndex,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_chunks.TryGetValue((packageId, chunkIndex), out var chunk))
        {
            throw new KeyNotFoundException("The encrypted chunk has not been uploaded.");
        }

        return Task.FromResult(new EncryptedSyncChunk(
            chunk.PackageId,
            chunk.Index,
            chunk.GetCiphertextCopy()));
    }

    /// <inheritdoc />
    public Task<SyncPutResult> CommitAsync(
        SyncManifest manifest,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(manifest);
        foreach (var descriptor in manifest.Chunks)
        {
            if (!_chunks.TryGetValue((manifest.PackageId, descriptor.Index), out var chunk) ||
                chunk.Ciphertext.Length != descriptor.CiphertextLength ||
                !CryptographicOperations.FixedTimeEquals(
                    SecureSyncCrypto.Sha256(chunk.Ciphertext),
                    descriptor.CiphertextHash))
            {
                throw new SecureSyncIntegrityException(
                    "The manifest cannot commit until every encrypted chunk is complete.");
            }
        }

        while (true)
        {
            if (_manifests.TryGetValue(manifest.CommitId, out var existing))
            {
                if (!SecureSyncManifestEquals(existing, manifest))
                {
                    throw new SecureSyncTransportConflictException(
                        "The idempotency key was reused with a different manifest.");
                }

                return Task.FromResult(SyncPutResult.AlreadyPresent);
            }

            if (_manifests.TryAdd(manifest.CommitId, manifest))
            {
                return Task.FromResult(SyncPutResult.Created);
            }
        }
    }

    /// <inheritdoc />
    public Task<SyncManifest> GetManifestAsync(
        Guid commitId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_manifests.TryGetValue(commitId, out var manifest))
        {
            throw new KeyNotFoundException("The synchronization commit has not been published.");
        }

        return Task.FromResult(manifest);
    }

    /// <summary>
    /// Verifies that an arbitrary byte sequence is absent from all stored ciphertext and public metadata.
    /// </summary>
    public bool ContainsPlaintextSequence(byte[] sequence)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        foreach (var chunk in _chunks.Values)
        {
            if (Contains(chunk.Ciphertext, sequence))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SecureSyncManifestEquals(SyncManifest left, SyncManifest right) =>
        CryptographicOperations.FixedTimeEquals(
            SyncPackageEncoding.ManifestAad(left),
            SyncPackageEncoding.ManifestAad(right)) &&
        CryptographicOperations.FixedTimeEquals(left.Signature, right.Signature);

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || needle.Length > haystack.Length)
        {
            return false;
        }

        for (var offset = 0; offset <= haystack.Length - needle.Length; offset++)
        {
            var match = true;
            for (var index = 0; index < needle.Length; index++)
            {
                if (haystack[offset + index] != needle[index])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Indicates that an idempotent encrypted transport operation reused an identity incorrectly.
/// </summary>
public sealed class SecureSyncTransportConflictException : Exception
{
    /// <summary>
    /// Creates an encrypted transport conflict.
    /// </summary>
    public SecureSyncTransportConflictException(string message)
        : base(message)
    {
    }
}
