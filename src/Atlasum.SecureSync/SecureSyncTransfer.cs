using System.Security.Cryptography;

namespace Atlasum.SecureSync;

/// <summary>
/// Holds an encrypted upload in memory so it can be resumed idempotently after interruption.
/// </summary>
public sealed class SyncUploadSession : IDisposable
{
    private readonly EncryptedSyncPackage _package;
    private readonly DeviceTrustRegistry _trust;
    private bool _disposed;

    internal SyncUploadSession(EncryptedSyncPackage package, DeviceTrustRegistry trust)
    {
        _package = package;
        _trust = trust;
    }

    /// <summary>
    /// Gets the committed manifest after upload completion.
    /// </summary>
    public SyncManifest Manifest => _package.Manifest;

    internal IReadOnlyList<EncryptedSyncChunk> GetEncryptedChunks() =>
        _package.Chunks;

    /// <summary>
    /// Uploads all missing chunks and then atomically commits the manifest.
    /// </summary>
    public async Task<SyncPutResult> UploadAsync(
        ISyncTransport transport,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(transport);
        EnsureRecipientsStillApproved();
        foreach (var chunk in _package.Chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await transport.PutChunkAsync(chunk, cancellationToken).ConfigureAwait(false);
        }

        EnsureRecipientsStillApproved();
        return await transport.CommitAsync(_package.Manifest, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Clears in-process encrypted buffers when the upload is no longer resumable.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var chunk in _package.Chunks)
        {
            CryptographicOperations.ZeroMemory(chunk.Ciphertext);
        }
    }

    private void EnsureRecipientsStillApproved()
    {
        if (!_trust.IsTrusted(_package.Manifest.OriginDeviceId))
        {
            throw new DeviceTrustException("The origin device is no longer approved for this upload.");
        }

        foreach (var recipient in _package.Manifest.Recipients)
        {
            if (!_trust.IsTrusted(recipient.RecipientDeviceId))
            {
                throw new DeviceTrustException(
                    $"A recipient was revoked before the encrypted upload could commit: {recipient.RecipientDeviceId:D}");
            }
        }
    }
}

/// <summary>
/// Applies encrypted commits with explicit version and base-version conflict rules.
/// </summary>
public sealed class SecureSyncReplica : IDisposable
{
    private readonly DeviceIdentity _identity;
    private readonly DeviceTrustRegistry _trust;
    private readonly Dictionary<string, AppliedVersion> _versions =
        new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _appliedCommits = [];
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private bool _disposed;

    internal DeviceTrustRegistry Trust => _trust;

    /// <summary>
    /// Creates a local replica for one approved in-memory device identity.
    /// </summary>
    public SecureSyncReplica(DeviceIdentity identity, DeviceTrustRegistry trust)
    {
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _trust = trust ?? throw new ArgumentNullException(nameof(trust));
        if (!_trust.IsTrusted(identity.DeviceId))
        {
            throw new DeviceTrustException("The local identity is not approved.");
        }
    }

    /// <summary>
    /// Creates a resumable encrypted upload for currently approved devices.
    /// </summary>
    public SyncUploadSession CreateUpload(
        string objectId,
        long baseVersion,
        long version,
        ReadOnlyMemory<byte> plaintext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new SyncUploadSession(
            SecureSyncEnvelope.Create(
                _identity,
                _trust,
                objectId,
                baseVersion,
                version,
                plaintext),
            _trust);
    }

    /// <summary>
    /// Applies one committed manifest exactly once or reports an explicit conflict.
    /// </summary>
    public async Task<SyncApplyResult> ApplyAsync(
        ISyncTransport transport,
        Guid commitId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(transport);
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_appliedCommits.Contains(commitId))
            {
                return SyncApplyResult.AlreadyApplied;
            }

            var manifest = await transport.GetManifestAsync(commitId, cancellationToken)
                .ConfigureAwait(false);
            if (manifest.CommitId != commitId)
            {
                throw new SecureSyncIntegrityException(
                    "The transport returned a manifest that does not match the requested commit ID.");
            }

            if (_versions.TryGetValue(manifest.ObjectId, out var current))
            {
                if (manifest.CommitId == current.CommitId)
                {
                    return SyncApplyResult.AlreadyApplied;
                }

                if (manifest.BaseVersion != current.Version ||
                    manifest.Version <= current.Version)
                {
                    return new SyncApplyResult(
                        SyncApplyStatus.Conflict,
                        null,
                        "The remote base version no longer matches the local version.");
                }
            }
            else if (manifest.BaseVersion != 0)
            {
                return new SyncApplyResult(
                    SyncApplyStatus.Conflict,
                    null,
                    "A new object cannot start from a non-zero base version.");
            }

            var chunks = new List<EncryptedSyncChunk>(manifest.Chunks.Count);
            foreach (var descriptor in manifest.Chunks.OrderBy(chunk => chunk.Index))
            {
                chunks.Add(await transport.GetChunkAsync(
                    manifest.PackageId,
                    descriptor.Index,
                    cancellationToken).ConfigureAwait(false));
            }

            var plaintext = SecureSyncEnvelope.Open(_identity, _trust, manifest, chunks);
            _versions[manifest.ObjectId] = new AppliedVersion(
                manifest.Version,
                manifest.CommitId,
                SecureSyncCrypto.Sha256(plaintext));
            _appliedCommits.Add(manifest.CommitId);
            return new SyncApplyResult(SyncApplyStatus.Applied, plaintext, null);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>
    /// Clears replica-side state.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _applyGate.Dispose();
        foreach (var version in _versions.Values)
        {
            CryptographicOperations.ZeroMemory(version.ContentHash);
        }

        _versions.Clear();
        _appliedCommits.Clear();
    }

    private sealed record AppliedVersion(long Version, Guid CommitId, byte[] ContentHash);
}

/// <summary>
/// Describes the result of applying one authenticated commit.
/// </summary>
public sealed record SyncApplyResult(
    SyncApplyStatus Status,
    byte[]? Content,
    string? Message)
{
    /// <summary>
    /// Gets an idempotent no-op result.
    /// </summary>
    public static SyncApplyResult AlreadyApplied { get; } =
        new(SyncApplyStatus.AlreadyApplied, null, null);
}

/// <summary>
/// Describes replica commit outcomes without silently overwriting conflicts.
/// </summary>
public enum SyncApplyStatus
{
    Applied,
    AlreadyApplied,
    Conflict
}
