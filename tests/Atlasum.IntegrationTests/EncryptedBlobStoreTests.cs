using System.Security.Cryptography;
using Atlasum.Infrastructure.Vault;
using Atlasum.Vault;

namespace Atlasum.IntegrationTests;

public sealed class EncryptedBlobStoreTests
{
    [Fact]
    public async Task Put_verify_commit_range_and_replay_are_provider_independent()
    {
        using var workspace = new BlobTestWorkspace();
        IEncryptedBlobStore store = new LocalEncryptedBlobStore(workspace.Root);
        var ciphertext = "ciphertext-only-synthetic-blob"u8.ToArray();
        var package = CreatePackage(ciphertext);

        var pending = await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        Assert.Equal(EncryptedBlobState.Pending, pending.State);
        Assert.False((await store.VerifyAsync(package)).State == EncryptedBlobState.Committed);

        var committed = await store.CommitAsync(package);
        Assert.Equal(EncryptedBlobState.Committed, committed.State);
        var replay = await store.CommitAsync(package);
        Assert.Equal(committed, replay);

        var verification = await store.VerifyAsync(package);
        Assert.True(verification.IsValid);
        Assert.Equal(EncryptedBlobState.Committed, verification.State);

        await using var range = await store.GetRangeAsync(
            package.ObjectId,
            package.Generation,
            10,
            8);
        using var memory = new MemoryStream();
        await range.CopyToAsync(memory);
        Assert.Equal(ciphertext.AsSpan(10, 8).ToArray(), memory.ToArray());
    }

    [Fact]
    public async Task Interrupted_put_keeps_only_pending_state_and_no_committed_object()
    {
        using var workspace = new BlobTestWorkspace();
        var store = new LocalEncryptedBlobStore(workspace.Root);
        var ciphertext = "interrupted-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);
        using var cancellation = new CancellationTokenSource();
        var source = new CancellingStream(cancellation, ciphertext);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => store.PutAsync(package, source, cancellation.Token));

        var verification = await store.VerifyAsync(package);
        Assert.False(verification.IsValid);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(workspace.Root, "*", SearchOption.AllDirectories),
            path => path.Contains($"{Path.DirectorySeparatorChar}committed{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Replay_put_with_same_package_is_idempotent()
    {
        using var workspace = new BlobTestWorkspace();
        var store = new LocalEncryptedBlobStore(workspace.Root);
        var ciphertext = "idempotent-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);

        var first = await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));
        var replay = await store.PutAsync(
            package,
            new MemoryStream(ciphertext, writable: false));

        Assert.Equal(first, replay);
        Assert.Single(Directory.EnumerateFiles(
            workspace.Root,
            "*.blob",
            SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Replay_put_with_different_hash_is_conflict()
    {
        using var workspace = new BlobTestWorkspace();
        var store = new LocalEncryptedBlobStore(workspace.Root);
        var original = "ciphertext-a"u8.ToArray();
        var conflicting = "ciphertext-b"u8.ToArray();
        var objectId = Guid.NewGuid();
        var package = new EncryptedObjectPackage(
            objectId,
            1,
            original.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(original)),
            1);
        var conflict = new EncryptedObjectPackage(
            objectId,
            1,
            conflicting.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(conflicting)),
            1);

        await store.PutAsync(package, new MemoryStream(original, writable: false));
        await Assert.ThrowsAsync<VaultMediaException>(
            () => store.PutAsync(conflict, new MemoryStream(conflicting, writable: false)));
    }

    [Fact]
    public async Task Delete_pending_removes_pending_but_not_committed()
    {
        using var workspace = new BlobTestWorkspace();
        var store = new LocalEncryptedBlobStore(workspace.Root);
        var ciphertext = "delete-pending-ciphertext"u8.ToArray();
        var package = CreatePackage(ciphertext);

        await store.PutAsync(package, new MemoryStream(ciphertext, writable: false));
        await store.DeletePendingAsync(package.ObjectId, package.Generation);
        Assert.False((await store.VerifyAsync(package)).IsValid);

        await store.PutAsync(package, new MemoryStream(ciphertext, writable: false));
        await store.CommitAsync(package);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.DeletePendingAsync(package.ObjectId, package.Generation));
        Assert.True((await store.VerifyAsync(package)).IsValid);
    }

    [Fact]
    public async Task Provider_receives_no_plaintext_marker()
    {
        using var workspace = new BlobTestWorkspace();
        var store = new LocalEncryptedBlobStore(workspace.Root);
        var plaintextMarker = "SYNTHETIC-PLAINTEXT-MUST-NOT-BE-STORED"u8.ToArray();
        var ciphertext = Enumerable.Range(0, 128)
            .Select(index => (byte)(index ^ 0xA5))
            .ToArray();
        var package = CreatePackage(ciphertext);

        await store.PutAsync(package, new MemoryStream(ciphertext, writable: false));
        await store.CommitAsync(package);

        var stored = await File.ReadAllBytesAsync(
            Directory.EnumerateFiles(workspace.Root, "*.blob", SearchOption.AllDirectories)
                .Single());
        Assert.DoesNotContain(plaintextMarker, stored);
        Assert.Equal(ciphertext, stored);
    }

    private static EncryptedObjectPackage CreatePackage(byte[] ciphertext) =>
        new(
            Guid.NewGuid(),
            1,
            ciphertext.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(ciphertext)),
            1);

    private sealed class CancellingStream(
        CancellationTokenSource cancellation,
        byte[] ciphertext) : MemoryStream(ciphertext, writable: false)
    {
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class BlobTestWorkspace : IDisposable
    {
        public BlobTestWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "AtlasumEncryptedBlobTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
