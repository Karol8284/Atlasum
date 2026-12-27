using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atlasum.SecureSync;

/// <summary>
/// Describes an opaque media object for encrypted multi-device synchronization.
/// </summary>
public sealed record MediaSyncObject(
    Guid MediaId,
    string OpaqueObjectId,
    string MimeType,
    long Length,
    string ContentHash,
    ulong EncryptionEpoch,
    long BaseVersion,
    long Version,
    byte[] Ciphertext);

/// <summary>
/// Holds a persisted media commit plus ciphertext chunks for offline retry.
/// </summary>
public sealed record MediaSyncQueuedUpload(
    Guid CommitId,
    string OpaqueObjectId,
    long BaseVersion,
    long Version,
    byte[] WireBytes);

/// <summary>
/// Orchestrates media-specific encrypted commits over the existing SecureSync protocol.
/// </summary>
public sealed class MediaSyncCoordinator
{
    private readonly SecureSyncReplica _replica;
    private readonly MediaSyncOfflineQueue _queue;

    /// <summary>
    /// Creates a media sync coordinator over one approved local replica.
    /// </summary>
    public MediaSyncCoordinator(
        SecureSyncReplica replica,
        MediaSyncOfflineQueue queue)
    {
        _replica = replica ?? throw new ArgumentNullException(nameof(replica));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    /// <summary>
    /// Creates a resumable encrypted media upload and persists an offline queue entry.
    /// </summary>
    public SyncUploadSession CreateUpload(
        MediaSyncObject media)
    {
        ArgumentNullException.ThrowIfNull(media);
        var payload = MediaSyncPayloadCodec.Serialize(media);
        try
        {
            var upload = _replica.CreateUpload(
                media.OpaqueObjectId,
                media.BaseVersion,
                media.Version,
                payload);
            var wire = PersistedUploadCodec.Serialize(
                upload.Manifest,
                upload.GetEncryptedChunks());
            _queue.Enqueue(new MediaSyncQueuedUpload(
                upload.Manifest.CommitId,
                media.OpaqueObjectId,
                media.BaseVersion,
                media.Version,
                wire));
            return upload;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    /// <summary>
    /// Restores a queued encrypted upload for one already approved local replica.
    /// </summary>
    public SyncUploadSession RestoreUpload(MediaSyncQueuedUpload queued)
    {
        ArgumentNullException.ThrowIfNull(queued);
        var package = PersistedUploadCodec.Deserialize(queued.WireBytes);
        if (package.Manifest.CommitId != queued.CommitId ||
            package.Manifest.ObjectId != queued.OpaqueObjectId ||
            package.Manifest.BaseVersion != queued.BaseVersion ||
            package.Manifest.Version != queued.Version)
        {
            throw new SecureSyncIntegrityException(
                "The queued media upload metadata does not match its encrypted package.");
        }

        return new SyncUploadSession(
            package,
            _replica.Trust);
    }

    /// <summary>
    /// Applies one commit and decodes the encrypted media payload.
    /// </summary>
    public async Task<MediaSyncApplyResult> ApplyAsync(
        ISyncTransport transport,
        Guid commitId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var applied = await _replica.ApplyAsync(
            transport,
            commitId,
            cancellationToken);
        if (applied.Status != SyncApplyStatus.Applied)
        {
            return new MediaSyncApplyResult(
                applied.Status,
                null,
                applied.Message);
        }

        try
        {
            var media = MediaSyncPayloadCodec.Parse(applied.Content!);
            _queue.MarkApplied(commitId);
            return new MediaSyncApplyResult(
                SyncApplyStatus.Applied,
                media,
                null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(applied.Content!);
        }
    }

    /// <summary>
    /// Marks a queued commit as conflicted without overwriting a selected version.
    /// </summary>
    public void MarkConflict(Guid commitId) => _queue.MarkConflict(commitId);

}

/// <summary>
/// Reports media-specific apply or conflict state.
/// </summary>
public sealed record MediaSyncApplyResult(
    SyncApplyStatus Status,
    MediaSyncObject? Media,
    string? Message);

/// <summary>
/// Persists only queue metadata and encrypted upload wire bytes.
/// </summary>
public sealed class MediaSyncOfflineQueue
{
    private readonly string _queuePath;
    private readonly Dictionary<Guid, MediaSyncQueueEntry> _entries =
        new();
    private readonly object _sync = new();

    /// <summary>
    /// Creates or restores a file-backed offline queue.
    /// </summary>
    public MediaSyncOfflineQueue(string queuePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queuePath);
        _queuePath = Path.GetFullPath(queuePath);
        var directory = Path.GetDirectoryName(_queuePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        Load();
    }

    /// <summary>
    /// Gets queued uploads in stable commit-ID order.
    /// </summary>
    public IReadOnlyList<MediaSyncQueueEntry> List()
    {
        lock (_sync)
        {
            return _entries.Values
                .OrderBy(entry => entry.OpaqueObjectId, StringComparer.Ordinal)
                .ThenBy(entry => entry.Version)
                .ToArray();
        }
    }

    internal void Enqueue(MediaSyncQueuedUpload upload)
    {
        lock (_sync)
        {
            _entries[upload.CommitId] = new MediaSyncQueueEntry(
                upload.CommitId,
                upload.OpaqueObjectId,
                upload.BaseVersion,
                upload.Version,
                MediaSyncQueueState.Pending,
                upload.WireBytes);
            SaveUnsafe();
        }
    }

    internal void MarkApplied(Guid commitId) =>
        SetState(commitId, MediaSyncQueueState.Applied);

    internal void MarkConflict(Guid commitId) =>
        SetState(commitId, MediaSyncQueueState.Conflict);

    /// <summary>
    /// Gets one pending queued upload for offline retry.
    /// </summary>
    public MediaSyncQueuedUpload? GetPending(Guid commitId)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(commitId, out var entry) ||
                entry.State != MediaSyncQueueState.Pending)
            {
                return null;
            }

            return new MediaSyncQueuedUpload(
                entry.CommitId,
                entry.OpaqueObjectId,
                entry.BaseVersion,
                entry.Version,
                entry.WireBytes.ToArray());
        }
    }

    private void SetState(Guid commitId, MediaSyncQueueState state)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(commitId, out var entry))
            {
                _entries[commitId] = entry with { State = state };
                SaveUnsafe();
            }
        }
    }

    private void Load()
    {
        if (!File.Exists(_queuePath))
        {
            return;
        }

        var entries = JsonSerializer.Deserialize<MediaSyncQueueEntry[]>(
            File.ReadAllBytes(_queuePath));
        if (entries is null)
        {
            return;
        }

        foreach (var entry in entries)
        {
            _entries[entry.CommitId] = entry;
        }
    }

    private void SaveUnsafe()
    {
        var temporaryPath = _queuePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(
                temporaryPath,
                JsonSerializer.SerializeToUtf8Bytes(_entries.Values.ToArray()));
            File.Move(temporaryPath, _queuePath, overwrite: true);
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

/// <summary>
/// Indicates whether an offline media commit is pending, applied or conflicted.
/// </summary>
public enum MediaSyncQueueState
{
    Pending,
    Applied,
    Conflict
}

/// <summary>
/// Stores queue metadata and an encrypted upload wire snapshot.
/// </summary>
public sealed record MediaSyncQueueEntry(
    Guid CommitId,
    string OpaqueObjectId,
    long BaseVersion,
    long Version,
    MediaSyncQueueState State,
    byte[] WireBytes);

internal static class MediaSyncPayloadCodec
{
    private static readonly byte[] Magic = "ASYN-MEDIA1"u8.ToArray();

    internal static byte[] Serialize(MediaSyncObject media)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.MediaId == Guid.Empty ||
            string.IsNullOrWhiteSpace(media.OpaqueObjectId) ||
            string.IsNullOrWhiteSpace(media.MimeType) ||
            media.Length <= 0 ||
            media.ContentHash.Length != 64 ||
            media.Ciphertext.Length == 0)
        {
            throw new ArgumentException("The media sync object is invalid.");
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(media.MediaId.ToByteArray());
        WriteString(writer, media.OpaqueObjectId);
        WriteString(writer, media.MimeType);
        writer.Write(media.Length);
        WriteString(writer, media.ContentHash);
        writer.Write(media.EncryptionEpoch);
        writer.Write(media.BaseVersion);
        writer.Write(media.Version);
        writer.Write(media.Ciphertext.Length);
        writer.Write(media.Ciphertext);
        return stream.ToArray();
    }

    internal static MediaSyncObject Parse(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            using var stream = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            var magic = reader.ReadBytes(Magic.Length);
            if (!magic.SequenceEqual(Magic))
            {
                throw new SecureSyncIntegrityException(
                    "The media sync payload magic is invalid.");
            }

            var mediaId = new Guid(reader.ReadBytes(16));
            var opaqueObjectId = ReadString(reader);
            var mimeType = ReadString(reader);
            var length = reader.ReadInt64();
            var contentHash = ReadString(reader);
            var encryptionEpoch = reader.ReadUInt64();
            var baseVersion = reader.ReadInt64();
            var version = reader.ReadInt64();
            var ciphertextLength = reader.ReadInt32();
            if (ciphertextLength <= 0)
            {
                throw new SecureSyncIntegrityException(
                    "The media sync ciphertext length is invalid.");
            }

            var ciphertext = reader.ReadBytes(ciphertextLength);
            if (ciphertext.Length != ciphertextLength ||
                stream.Position != stream.Length)
            {
                throw new SecureSyncIntegrityException(
                    "The media sync ciphertext is truncated or has trailing data.");
            }

            return new MediaSyncObject(
                mediaId,
                opaqueObjectId,
                mimeType,
                length,
                contentHash,
                encryptionEpoch,
                baseVersion,
                version,
                ciphertext);
        }
        catch (SecureSyncIntegrityException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException
            or IOException
            or ArgumentException)
        {
            throw new SecureSyncIntegrityException(
                "The media sync payload could not be parsed safely.",
                exception);
        }
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length is <= 0 or > 1024)
        {
            throw new SecureSyncIntegrityException(
                "The media sync string length is invalid.");
        }

        return Encoding.UTF8.GetString(
            reader.ReadBytes(length));
    }
}

internal static class PersistedUploadCodec
{
    private static readonly byte[] Magic = "ASYN-MQUEUE1"u8.ToArray();

    internal static byte[] Serialize(
        SyncManifest manifest,
        IReadOnlyList<EncryptedSyncChunk> chunks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(manifest.PackageId.ToByteArray());
        writer.Write(manifest.CommitId.ToByteArray());
        WriteString(writer, manifest.ObjectId);
        writer.Write(manifest.OriginDeviceId.ToByteArray());
        writer.Write(manifest.Version);
        writer.Write(manifest.BaseVersion);
        writer.Write(manifest.PlaintextLength);
        writer.Write(manifest.GetPlaintextHash());
        writer.Write(manifest.GetSignature());

        writer.Write(manifest.Recipients.Count);
        foreach (var recipient in manifest.Recipients.OrderBy(item => item.RecipientDeviceId))
        {
            writer.Write(recipient.RecipientDeviceId.ToByteArray());
            writer.Write(recipient.GetEphemeralPublicKey());
            writer.Write(recipient.GetSalt());
            writer.Write(recipient.GetNonce());
            var wrappedKey = recipient.GetWrappedKey();
            writer.Write(wrappedKey.Length);
            writer.Write(wrappedKey);
        }

        writer.Write(manifest.Chunks.Count);
        foreach (var chunk in manifest.Chunks.OrderBy(item => item.Index))
        {
            writer.Write(chunk.Index);
            writer.Write(chunk.CiphertextLength);
            writer.Write(chunk.GetNonce());
            writer.Write(chunk.GetCiphertextHash());
        }

        writer.Write(chunks.Count);
        foreach (var chunk in chunks.OrderBy(item => item.Index))
        {
            writer.Write(chunk.PackageId.ToByteArray());
            writer.Write(chunk.Index);
            var ciphertext = chunk.GetCiphertextCopy();
            writer.Write(ciphertext.Length);
            writer.Write(ciphertext);
        }

        return stream.ToArray();
    }

    internal static EncryptedSyncPackage Deserialize(byte[] wire)
    {
        ArgumentNullException.ThrowIfNull(wire);
        try
        {
            using var stream = new MemoryStream(wire, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            var magic = reader.ReadBytes(Magic.Length);
            if (!magic.SequenceEqual(Magic))
            {
                throw new SecureSyncIntegrityException(
                    "The queued media upload magic is invalid.");
            }

            var packageId = new Guid(reader.ReadBytes(16));
            var commitId = new Guid(reader.ReadBytes(16));
            var objectId = ReadString(reader);
            var originDeviceId = new Guid(reader.ReadBytes(16));
            var version = reader.ReadInt64();
            var baseVersion = reader.ReadInt64();
            var plaintextLength = reader.ReadInt64();
            var plaintextHash = ReadFixed(reader, 32, "plaintext hash");
            var signature = ReadFixed(reader, 64, "manifest signature");

            var recipientCount = reader.ReadInt32();
            if (recipientCount is <= 0 or > 100)
            {
                throw new SecureSyncIntegrityException(
                    "The queued recipient count is invalid.");
            }

            var recipients = new List<SyncRecipientEnvelope>(recipientCount);
            for (var index = 0; index < recipientCount; index++)
            {
                var recipientId = new Guid(reader.ReadBytes(16));
                recipients.Add(new SyncRecipientEnvelope(
                    recipientId,
                    ReadFixed(reader, 32, "ephemeral key"),
                    ReadFixed(reader, 32, "salt"),
                    ReadFixed(reader, SecureSyncCrypto.NonceLength, "nonce"),
                    ReadWrappedKey(reader)));
            }

            var descriptorCount = reader.ReadInt32();
            if (descriptorCount <= 0)
            {
                throw new SecureSyncIntegrityException(
                    "The queued chunk descriptor count is invalid.");
            }

            var descriptors = new List<SyncChunkDescriptor>(descriptorCount);
            for (var index = 0; index < descriptorCount; index++)
            {
                var chunkIndex = reader.ReadInt32();
                var ciphertextLength = reader.ReadInt32();
                descriptors.Add(new SyncChunkDescriptor(
                    chunkIndex,
                    ReadFixed(reader, SecureSyncCrypto.NonceLength, "chunk nonce"),
                    ciphertextLength,
                    ReadFixed(reader, 32, "chunk hash")));
            }

            var manifest = SyncManifest.FromWire(
                packageId,
                commitId,
                objectId,
                originDeviceId,
                version,
                baseVersion,
                plaintextLength,
                plaintextHash,
                recipients,
                descriptors,
                signature);

            var chunkCount = reader.ReadInt32();
            if (chunkCount != descriptorCount)
            {
                throw new SecureSyncIntegrityException(
                    "The queued encrypted chunk count does not match its manifest.");
            }

            var chunks = new List<EncryptedSyncChunk>(chunkCount);
            for (var index = 0; index < chunkCount; index++)
            {
                var chunkPackageId = new Guid(reader.ReadBytes(16));
                var chunkIndex = reader.ReadInt32();
                var ciphertextLength = reader.ReadInt32();
                var ciphertext = ReadFixedBytes(
                    reader,
                    ciphertextLength,
                    "encrypted chunk",
                    256 * 1024 + SecureSyncCrypto.TagLength);
                chunks.Add(new EncryptedSyncChunk(
                    chunkPackageId,
                    chunkIndex,
                    ciphertext));
            }

            if (stream.Position != stream.Length)
            {
                throw new SecureSyncIntegrityException(
                    "The queued media upload contains trailing data.");
            }

            return new EncryptedSyncPackage
            {
                Manifest = manifest,
                Chunks = chunks
            };
        }
        catch (SecureSyncIntegrityException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is EndOfStreamException
            or IOException
            or ArgumentException)
        {
            throw new SecureSyncIntegrityException(
                "The queued media upload could not be restored.",
                exception);
        }
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length is <= 0 or > 1024)
        {
            throw new SecureSyncIntegrityException(
                "The queued media string length is invalid.");
        }

        return Encoding.UTF8.GetString(reader.ReadBytes(length));
    }

    private static byte[] ReadFixed(
        BinaryReader reader,
        int length,
        string name)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new SecureSyncIntegrityException(
                $"The queued media {name} is truncated.");
        }

        return bytes;
    }

    private static byte[] ReadFixedBytes(
        BinaryReader reader,
        int length,
        string name,
        int maximum)
    {
        if (length <= 0 || length > maximum)
        {
            throw new SecureSyncIntegrityException(
                $"The queued media {name} length is invalid.");
        }

        return ReadFixed(reader, length, name);
    }

    private static byte[] ReadWrappedKey(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length != SecureSyncCrypto.KeyLength + SecureSyncCrypto.TagLength)
        {
            throw new SecureSyncIntegrityException(
                "The queued recipient wrapped key length is invalid.");
        }

        return ReadFixed(reader, length, "wrapped key");
    }
}
