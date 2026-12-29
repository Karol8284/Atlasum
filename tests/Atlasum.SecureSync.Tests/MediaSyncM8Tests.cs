using System.Security.Cryptography;
using Atlasum.SecureSync;

namespace Atlasum.SecureSync.Tests;

public sealed class MediaSyncM8Tests
{
    [Fact]
    public async Task Media_upload_round_trips_ciphertext_through_sync_protocol()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var workspace = new MediaSyncTestWorkspace();
        var queue = new MediaSyncOfflineQueue(workspace.QueuePath);
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        var coordinator = new MediaSyncCoordinator(sender, queue);
        var receiverCoordinator = new MediaSyncCoordinator(receiver, queue);
        var ciphertext = "media-ciphertext-for-sync"u8.ToArray();
        var media = CreateMedia(ciphertext, baseVersion: 0, version: 1);

        using var upload = coordinator.CreateUpload(media);
        Assert.Equal(SyncPutResult.Created, await upload.UploadAsync(transport));

        var applied = await receiverCoordinator.ApplyAsync(
            transport,
            upload.Manifest.CommitId);

        Assert.Equal(SyncApplyStatus.Applied, applied.Status);
        Assert.NotNull(applied.Media);
        Assert.Equal(media.MediaId, applied.Media!.MediaId);
        Assert.Equal(media.OpaqueObjectId, applied.Media.OpaqueObjectId);
        Assert.Equal(media.MimeType, applied.Media.MimeType);
        Assert.Equal(ciphertext, applied.Media.Ciphertext);
        Assert.Single(queue.List());
        Assert.Equal(MediaSyncQueueState.Applied, queue.List()[0].State);
    }

    [Fact]
    public async Task Queued_upload_can_be_restored_and_retried()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var workspace = new MediaSyncTestWorkspace();
        var queue = new MediaSyncOfflineQueue(workspace.QueuePath);
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        var coordinator = new MediaSyncCoordinator(sender, queue);
        var ciphertext = "offline-media-ciphertext"u8.ToArray();
        var media = CreateMedia(ciphertext, baseVersion: 0, version: 1);

        using var original = coordinator.CreateUpload(media);
        var queued = queue.GetPending(original.Manifest.CommitId);
        Assert.NotNull(queued);

        using var restored = coordinator.RestoreUpload(queued!);
        Assert.Equal(original.Manifest.CommitId, restored.Manifest.CommitId);
        Assert.Equal(SyncPutResult.Created, await restored.UploadAsync(transport));
    }

    [Fact]
    public void Media_sync_queue_persists_without_plaintext()
    {
        using var workspace = new MediaSyncTestWorkspace();
        var queue = new MediaSyncOfflineQueue(workspace.QueuePath);
        var commitId = Guid.NewGuid();
        var wire = "ciphertext-only-encrypted-wire"u8.ToArray();
        queue.Enqueue(new MediaSyncQueuedUpload(
            commitId,
            "opaque-media-001",
            0,
            1,
            wire));

        var reopened = new MediaSyncOfflineQueue(workspace.QueuePath);
        var pending = reopened.GetPending(commitId);

        Assert.NotNull(pending);
        Assert.Equal(commitId, pending!.CommitId);
        Assert.Equal("opaque-media-001", pending.OpaqueObjectId);
        Assert.Equal(wire, pending.WireBytes);
    }

    [Fact]
    public async Task Media_sync_conflict_is_explicit_and_not_applied()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var workspace = new MediaSyncTestWorkspace();
        var senderQueue = new MediaSyncOfflineQueue(workspace.QueuePath);
        var receiverQueue = new MediaSyncOfflineQueue(
            Path.Combine(workspace.Root, "receiver.queue"));
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        var senderCoordinator = new MediaSyncCoordinator(sender, senderQueue);
        var receiverCoordinator = new MediaSyncCoordinator(receiver, receiverQueue);

        const string conflictObjectId = "opaque-conflict-media";
        using var initial = senderCoordinator.CreateUpload(
            CreateMedia("base"u8.ToArray(), 0, 1, conflictObjectId));
        await initial.UploadAsync(transport);
        await receiverCoordinator.ApplyAsync(transport, initial.Manifest.CommitId);

        using var competingA = senderCoordinator.CreateUpload(
            CreateMedia("alpha"u8.ToArray(), 1, 2, conflictObjectId));
        using var competingB = senderCoordinator.CreateUpload(
            CreateMedia("beta"u8.ToArray(), 1, 2, conflictObjectId));
        await competingA.UploadAsync(transport);
        await competingB.UploadAsync(transport);

        var first = await receiverCoordinator.ApplyAsync(
            transport,
            competingA.Manifest.CommitId);
        var second = await receiverCoordinator.ApplyAsync(
            transport,
            competingB.Manifest.CommitId);

        Assert.Equal(SyncApplyStatus.Applied, first.Status);
        Assert.Equal(SyncApplyStatus.Conflict, second.Status);
        Assert.Null(second.Media);
        receiverQueue.Enqueue(new MediaSyncQueuedUpload(
            competingB.Manifest.CommitId,
            competingB.Manifest.ObjectId,
            competingB.Manifest.BaseVersion,
            competingB.Manifest.Version,
            []));
        receiverCoordinator.MarkConflict(competingB.Manifest.CommitId);
        Assert.Contains(
            receiverQueue.List(),
            entry => entry.CommitId == competingB.Manifest.CommitId &&
                entry.State == MediaSyncQueueState.Conflict);
    }

    private static MediaSyncObject CreateMedia(
        byte[] ciphertext,
        long baseVersion,
        long version,
        string? opaqueObjectId = null) =>
        new(
            Guid.NewGuid(),
            opaqueObjectId ?? "opaque-media-" + Guid.NewGuid().ToString("N"),
            "application/pdf",
            ciphertext.Length,
            Convert.ToHexStringLower(SHA256.HashData(ciphertext)),
            1,
            baseVersion,
            version,
            ciphertext);

    private static PairedDevices CreatePairedDevices()
    {
        var alpha = DeviceIdentity.Create();
        var beta = DeviceIdentity.Create();
        var alphaTrust = new DeviceTrustRegistry(alpha.GetPublicIdentity());
        var betaTrust = new DeviceTrustRegistry(beta.GetPublicIdentity());
        using var offer = PairingProtocol.CreateOffer(alpha);
        using var enteredCode = PairingCode.FromHex(offer.Code.ToHex());
        var acceptance = PairingProtocol.Accept(beta, offer.Invitation, enteredCode);
        var peer = PairingProtocol.Complete(alpha, offer, acceptance.Response);
        alphaTrust.Trust(peer);
        betaTrust.Trust(acceptance.Peer);
        return new PairedDevices(alpha, beta, alphaTrust, betaTrust);
    }

    private sealed record PairedDevices(
        DeviceIdentity Alpha,
        DeviceIdentity Beta,
        DeviceTrustRegistry AlphaTrust,
        DeviceTrustRegistry BetaTrust) : IDisposable
    {
        public void Dispose()
        {
            Alpha.Dispose();
            Beta.Dispose();
        }
    }

    private sealed class MediaSyncTestWorkspace : IDisposable
    {
        public MediaSyncTestWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AtlasumMediaSyncTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            QueuePath = Path.Combine(Root, "media-sync.queue.json");
        }

        public string Root { get; }
        public string QueuePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
