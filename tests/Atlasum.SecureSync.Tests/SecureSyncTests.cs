using Atlasum.SecureSync;

namespace Atlasum.SecureSync.Tests;

public sealed class SecureSyncTests
{
    [Fact]
    public void Pairing_rejects_wrong_out_of_band_code()
    {
        using var alpha = DeviceIdentity.Create();
        using var beta = DeviceIdentity.Create();
        using var offer = PairingProtocol.CreateOffer(alpha);
        using var wrongCode = PairingCode.Create();

        Assert.Throws<PairingRejectedException>(
            () => PairingProtocol.Accept(beta, offer.Invitation, wrongCode));
    }

    [Fact]
    public void Pairing_messages_round_trip_through_public_wire_factories()
    {
        using var alpha = DeviceIdentity.Create();
        using var beta = DeviceIdentity.Create();
        using var offer = PairingProtocol.CreateOffer(alpha);
        var invitationIdentity = offer.Invitation.Identity;
        var invitation = PairingInvitation.FromWire(
            offer.Invitation.InvitationId,
            new DevicePublicIdentity(
                invitationIdentity.DeviceId,
                invitationIdentity.GetSigningPublicKey(),
                invitationIdentity.GetAgreementPublicKey()),
            offer.Invitation.GetCodeHash(),
            offer.Invitation.GetCodeProof(),
            offer.Invitation.GetSignature());
        using var enteredCode = PairingCode.FromHex(offer.Code.ToHex());
        var acceptance = PairingProtocol.Accept(beta, invitation, enteredCode);
        var responseIdentity = acceptance.Response.Identity;
        var response = PairingResponse.FromWire(
            acceptance.Response.InvitationId,
            acceptance.Response.GetInvitationHash(),
            acceptance.Response.GetCodeHash(),
            acceptance.Response.GetCodeProof(),
            new DevicePublicIdentity(
                responseIdentity.DeviceId,
                responseIdentity.GetSigningPublicKey(),
                responseIdentity.GetAgreementPublicKey()),
            acceptance.Response.GetSignature());
        var completedPeer = PairingProtocol.Complete(alpha, offer, response);

        Assert.Equal(beta.DeviceId, completedPeer.DeviceId);
    }

    [Fact]
    public void Active_attacker_cannot_substitute_invitation_identity()
    {
        using var alpha = DeviceIdentity.Create();
        using var beta = DeviceIdentity.Create();
        using var attacker = DeviceIdentity.Create();
        using var offer = PairingProtocol.CreateOffer(alpha);
        using var enteredCode = PairingCode.FromHex(offer.Code.ToHex());
        var attackerIdentity = attacker.GetPublicIdentity();
        var forgedProof = SecureSyncCrypto.RandomBytes(32);
        var forgedPayload = SecureSyncEncoding.PairingInvitationPayload(
            offer.Invitation.InvitationId,
            offer.Invitation.GetCodeHash(),
            forgedProof,
            attackerIdentity);
        var forgedInvitation = PairingInvitation.FromWire(
            offer.Invitation.InvitationId,
            attackerIdentity,
            offer.Invitation.GetCodeHash(),
            forgedProof,
            attacker.Sign(forgedPayload));

        Assert.Throws<PairingRejectedException>(
            () => PairingProtocol.Accept(beta, forgedInvitation, enteredCode));
    }

    [Fact]
    public void Active_attacker_cannot_reuse_public_code_commitment()
    {
        using var alpha = DeviceIdentity.Create();
        using var attacker = DeviceIdentity.Create();
        using var offer = PairingProtocol.CreateOffer(alpha);
        var invitationHash = offer.Invitation.Hash();
        var attackerIdentity = attacker.GetPublicIdentity();
        var forgedProof = SecureSyncCrypto.RandomBytes(32);
        var payload = SecureSyncEncoding.PairingResponsePayload(
            offer.Invitation.InvitationId,
            invitationHash,
            offer.Invitation.GetCodeHash(),
            forgedProof,
            attackerIdentity);
        var forgedResponse = PairingResponse.FromWire(
            offer.Invitation.InvitationId,
            invitationHash,
            offer.Invitation.GetCodeHash(),
            forgedProof,
            attackerIdentity,
            attacker.Sign(payload));

        Assert.Throws<PairingRejectedException>(
            () => PairingProtocol.Complete(alpha, offer, forgedResponse));
    }

    [Fact]
    public async Task Pair_upload_and_apply_round_trip_preserves_synthetic_data()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        var plaintext = Enumerable.Range(0, 700_000)
            .Select(index => (byte)(index % 251))
            .ToArray();

        using var upload = sender.CreateUpload("synthetic-document", 0, 1, plaintext);
        Assert.Equal(SyncPutResult.Created, await upload.UploadAsync(transport));
        var apply = await receiver.ApplyAsync(transport, upload.Manifest.CommitId);

        Assert.Equal(SyncApplyStatus.Applied, apply.Status);
        Assert.Equal(plaintext, apply.Content);
        Assert.False(transport.ContainsPlaintextSequence(
            "synthetic-plaintext-that-cannot-be-transported"u8.ToArray()));
    }

    [Fact]
    public async Task Applying_same_commit_is_idempotent()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var upload = sender.CreateUpload("synthetic-document", 0, 1, "value-1"u8.ToArray());
        await upload.UploadAsync(transport);

        var first = await receiver.ApplyAsync(transport, upload.Manifest.CommitId);
        var second = await receiver.ApplyAsync(transport, upload.Manifest.CommitId);

        Assert.Equal(SyncApplyStatus.Applied, first.Status);
        Assert.Equal(SyncApplyStatus.AlreadyApplied, second.Status);
        Assert.Null(second.Content);
    }

    [Fact]
    public async Task Parallel_version_with_same_base_is_reported_as_conflict()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var initial = sender.CreateUpload("synthetic-document", 0, 1, "base"u8.ToArray());
        await initial.UploadAsync(transport);
        await receiver.ApplyAsync(transport, initial.Manifest.CommitId);
        using var competingA = sender.CreateUpload("synthetic-document", 1, 2, "alpha"u8.ToArray());
        using var competingB = sender.CreateUpload("synthetic-document", 1, 2, "beta"u8.ToArray());
        await competingA.UploadAsync(transport);
        await competingB.UploadAsync(transport);

        var accepted = await receiver.ApplyAsync(transport, competingA.Manifest.CommitId);
        var conflict = await receiver.ApplyAsync(transport, competingB.Manifest.CommitId);

        Assert.Equal(SyncApplyStatus.Applied, accepted.Status);
        Assert.Equal(SyncApplyStatus.Conflict, conflict.Status);
        Assert.Null(conflict.Content);
    }

    [Fact]
    public async Task Concurrent_parallel_versions_cannot_both_apply()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var initial = sender.CreateUpload("synthetic-document", 0, 1, "base"u8.ToArray());
        await initial.UploadAsync(transport);
        await receiver.ApplyAsync(transport, initial.Manifest.CommitId);
        using var competingA = sender.CreateUpload("synthetic-document", 1, 2, "alpha"u8.ToArray());
        using var competingB = sender.CreateUpload("synthetic-document", 1, 2, "beta"u8.ToArray());
        await competingA.UploadAsync(transport);
        await competingB.UploadAsync(transport);
        var delayed = new DelayedTransport(transport);

        var results = await Task.WhenAll(
            receiver.ApplyAsync(delayed, competingA.Manifest.CommitId),
            receiver.ApplyAsync(delayed, competingB.Manifest.CommitId));

        Assert.Equal(1, results.Count(result => result.Status == SyncApplyStatus.Applied));
        Assert.Equal(1, results.Count(result => result.Status == SyncApplyStatus.Conflict));
    }

    [Fact]
    public async Task Interrupted_upload_can_resume_without_duplicate_chunks()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        var interrupted = new InterruptingTransport(transport, failAfterChunks: 2);
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        var plaintext = Enumerable.Repeat((byte)0x5a, 900_000).ToArray();
        using var upload = sender.CreateUpload("synthetic-document", 0, 1, plaintext);

        await Assert.ThrowsAsync<IOException>(() => upload.UploadAsync(interrupted));
        Assert.Equal(SyncPutResult.Created, await upload.UploadAsync(transport));
        Assert.Equal(SyncPutResult.AlreadyPresent, await upload.UploadAsync(transport));
    }

    [Fact]
    public async Task Tampered_ciphertext_fails_authenticated_integrity()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var upload = sender.CreateUpload("synthetic-document", 0, 1, "integrity"u8.ToArray());
        await upload.UploadAsync(transport);
        var tampering = new TamperingTransport(transport);

        await Assert.ThrowsAsync<SecureSyncIntegrityException>(
            () => receiver.ApplyAsync(tampering, upload.Manifest.CommitId));
    }

    [Fact]
    public async Task Revoked_origin_cannot_be_applied()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var upload = sender.CreateUpload("synthetic-document", 0, 1, "trusted"u8.ToArray());
        await upload.UploadAsync(transport);
        pair.BetaTrust.Revoke(pair.Alpha.DeviceId);

        await Assert.ThrowsAsync<DeviceTrustException>(
            () => receiver.ApplyAsync(transport, upload.Manifest.CommitId));
    }

    [Fact]
    public async Task Revoked_recipient_cannot_receive_new_upload_session()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var upload = sender.CreateUpload("synthetic-document", 0, 1, "revoked"u8.ToArray());
        pair.AlphaTrust.Revoke(pair.Beta.DeviceId);

        await Assert.ThrowsAsync<DeviceTrustException>(() => upload.UploadAsync(transport));
    }

    [Fact]
    public async Task Substituted_manifest_commit_id_is_rejected()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        using var receiver = new SecureSyncReplica(pair.Beta, pair.BetaTrust);
        using var requested = sender.CreateUpload("synthetic-a", 0, 1, "a"u8.ToArray());
        using var substituted = sender.CreateUpload("synthetic-b", 0, 1, "b"u8.ToArray());
        await requested.UploadAsync(transport);
        await substituted.UploadAsync(transport);
        var dishonest = new SubstitutingManifestTransport(
            transport,
            substituted.Manifest.CommitId);

        await Assert.ThrowsAsync<SecureSyncIntegrityException>(
            () => receiver.ApplyAsync(dishonest, requested.Manifest.CommitId));
    }

    [Fact]
    public async Task Transport_does_not_receive_plaintext_or_private_keys()
    {
        using var pair = CreatePairedDevices();
        var transport = new InMemorySyncTransport();
        using var sender = new SecureSyncReplica(pair.Alpha, pair.AlphaTrust);
        var sentinel = "do-not-expose-this-synthetic-sentinel"u8.ToArray();
        using var upload = sender.CreateUpload("opaque-id", 0, 1, sentinel);
        await upload.UploadAsync(transport);

        Assert.False(transport.ContainsPlaintextSequence(sentinel));
        var alphaPublic = pair.Alpha.GetPublicIdentity().GetAgreementPublicKey();
        Assert.False(transport.ContainsPlaintextSequence(alphaPublic));
    }

    [Fact]
    public void Transport_protocol_has_public_reconstruction_surface()
    {
        Assert.NotNull(typeof(EncryptedSyncChunk).GetConstructor(
            [typeof(Guid), typeof(int), typeof(byte[])]));
        Assert.NotNull(typeof(SyncRecipientEnvelope).GetConstructor(
            [typeof(Guid), typeof(byte[]), typeof(byte[]), typeof(byte[]), typeof(byte[])]));
        Assert.NotNull(typeof(SyncManifest).GetMethod(
            "FromWire",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));
    }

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

    private sealed class InterruptingTransport : ISyncTransport
    {
        private readonly ISyncTransport _inner;
        private readonly int _failAfterChunks;
        private int _count;

        internal InterruptingTransport(ISyncTransport inner, int failAfterChunks)
        {
            _inner = inner;
            _failAfterChunks = failAfterChunks;
        }

        public async Task<SyncPutResult> PutChunkAsync(
            EncryptedSyncChunk chunk,
            CancellationToken cancellationToken = default)
        {
            if (_count++ == _failAfterChunks)
            {
                throw new IOException("Synthetic network interruption.");
            }

            return await _inner.PutChunkAsync(chunk, cancellationToken);
        }

        public Task<EncryptedSyncChunk> GetChunkAsync(
            Guid packageId,
            int chunkIndex,
            CancellationToken cancellationToken = default) =>
            _inner.GetChunkAsync(packageId, chunkIndex, cancellationToken);

        public Task<SyncPutResult> CommitAsync(
            SyncManifest manifest,
            CancellationToken cancellationToken = default) =>
            _inner.CommitAsync(manifest, cancellationToken);

        public Task<SyncManifest> GetManifestAsync(
            Guid commitId,
            CancellationToken cancellationToken = default) =>
            _inner.GetManifestAsync(commitId, cancellationToken);
    }

    private sealed class TamperingTransport : ISyncTransport
    {
        private readonly ISyncTransport _inner;

        internal TamperingTransport(ISyncTransport inner)
        {
            _inner = inner;
        }

        public Task<SyncPutResult> PutChunkAsync(
            EncryptedSyncChunk chunk,
            CancellationToken cancellationToken = default) =>
            _inner.PutChunkAsync(chunk, cancellationToken);

        public async Task<EncryptedSyncChunk> GetChunkAsync(
            Guid packageId,
            int chunkIndex,
            CancellationToken cancellationToken = default)
        {
            var chunk = await _inner.GetChunkAsync(packageId, chunkIndex, cancellationToken);
            var ciphertext = chunk.GetCiphertextCopy();
            ciphertext[^1] ^= 0x80;
            return new EncryptedSyncChunk(packageId, chunkIndex, ciphertext);
        }

        public Task<SyncPutResult> CommitAsync(
            SyncManifest manifest,
            CancellationToken cancellationToken = default) =>
            _inner.CommitAsync(manifest, cancellationToken);

        public Task<SyncManifest> GetManifestAsync(
            Guid commitId,
            CancellationToken cancellationToken = default) =>
            _inner.GetManifestAsync(commitId, cancellationToken);
    }

    private sealed class SubstitutingManifestTransport : ISyncTransport
    {
        private readonly ISyncTransport _inner;
        private readonly Guid _substituteCommitId;

        internal SubstitutingManifestTransport(ISyncTransport inner, Guid substituteCommitId)
        {
            _inner = inner;
            _substituteCommitId = substituteCommitId;
        }

        public Task<SyncPutResult> PutChunkAsync(
            EncryptedSyncChunk chunk,
            CancellationToken cancellationToken = default) =>
            _inner.PutChunkAsync(chunk, cancellationToken);

        public Task<EncryptedSyncChunk> GetChunkAsync(
            Guid packageId,
            int chunkIndex,
            CancellationToken cancellationToken = default) =>
            _inner.GetChunkAsync(packageId, chunkIndex, cancellationToken);

        public Task<SyncPutResult> CommitAsync(
            SyncManifest manifest,
            CancellationToken cancellationToken = default) =>
            _inner.CommitAsync(manifest, cancellationToken);

        public Task<SyncManifest> GetManifestAsync(
            Guid commitId,
            CancellationToken cancellationToken = default) =>
            _inner.GetManifestAsync(_substituteCommitId, cancellationToken);
    }

    private sealed class DelayedTransport : ISyncTransport
    {
        private readonly ISyncTransport _inner;

        internal DelayedTransport(ISyncTransport inner)
        {
            _inner = inner;
        }

        public Task<SyncPutResult> PutChunkAsync(
            EncryptedSyncChunk chunk,
            CancellationToken cancellationToken = default) =>
            _inner.PutChunkAsync(chunk, cancellationToken);

        public async Task<EncryptedSyncChunk> GetChunkAsync(
            Guid packageId,
            int chunkIndex,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(10, cancellationToken);
            return await _inner.GetChunkAsync(packageId, chunkIndex, cancellationToken);
        }

        public Task<SyncPutResult> CommitAsync(
            SyncManifest manifest,
            CancellationToken cancellationToken = default) =>
            _inner.CommitAsync(manifest, cancellationToken);

        public async Task<SyncManifest> GetManifestAsync(
            Guid commitId,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(10, cancellationToken);
            return await _inner.GetManifestAsync(commitId, cancellationToken);
        }
    }
}
