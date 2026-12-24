namespace Atlasum.SecureSync;

/// <summary>
/// Stores opaque encrypted synchronization chunks and committed manifests.
/// </summary>
public interface ISyncTransport
{
    /// <summary>
    /// Idempotently stores one encrypted chunk.
    /// </summary>
    Task<SyncPutResult> PutChunkAsync(
        EncryptedSyncChunk chunk,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets one encrypted chunk, if committed content exists.
    /// </summary>
    Task<EncryptedSyncChunk> GetChunkAsync(
        Guid packageId,
        int chunkIndex,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically publishes a manifest only after all referenced chunks exist.
    /// </summary>
    Task<SyncPutResult> CommitAsync(
        SyncManifest manifest,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets one committed manifest.
    /// </summary>
    Task<SyncManifest> GetManifestAsync(
        Guid commitId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Describes an idempotent encrypted transport write.
/// </summary>
public enum SyncPutResult
{
    Created,
    AlreadyPresent
}
