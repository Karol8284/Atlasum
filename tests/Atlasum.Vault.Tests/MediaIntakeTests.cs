using Atlasum.Vault.Internal;

namespace Atlasum.Vault.Tests;

public sealed class MediaIntakeTests
{
    private const string Password = "media-intake-password-1234567890!";

    [Fact]
    public async Task Combined_range_read_preserves_bounds_and_rejects_active_file_substitution()
    {
        using var workspace = new VaultTestWorkspace();
        var path = workspace.Path("media.vault");
        using var creation = VaultStore.Create(path, Password.AsMemory());
        using var session = VaultStore.Open(path, Password.AsMemory());
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        var media = await session.ImportMediaAsync(new MemoryStream(content), content.Length);

        Assert.Equal(content[2..5], session.TryReadMediaRange(media.Id, 2, 3));
        Assert.Null(session.TryReadMediaRange(Guid.NewGuid(), 0, 1));
        Assert.Throws<VaultMediaException>(() => session.TryReadMediaRange(media.Id, 7, 2));
        var replaced = File.ReadAllBytes(path);
        replaced[^1] ^= 0x20;
        File.WriteAllBytes(path, replaced);

        Assert.Throws<VaultCorruptedException>(() => session.TryReadMediaRange(media.Id, 0, 1));
        Assert.Throws<VaultCorruptedException>(() => session.ValidateActiveFile());
    }

    public static TheoryData<string, byte[]> SupportedMedia => new()
    {
        { "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 1, 2] },
        { "application/pdf", "%PDF-1.7\nsynthetic-pdf"u8.ToArray() },
        {
            "video/mp4",
            [
                0, 0, 0, 24,
                (byte)'f', (byte)'t', (byte)'y', (byte)'p',
                (byte)'i', (byte)'s', (byte)'o', (byte)'m',
                0, 0, 2, 0,
                (byte)'i', (byte)'s', (byte)'o', (byte)'m',
                (byte)'i', (byte)'s', (byte)'o', (byte)'2'
            ]
        }
    };

    [Theory]
    [MemberData(nameof(SupportedMedia))]
    public async Task Intake_publishes_content_and_manifest_atomically(
        string expectedMimeType,
        byte[] content)
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        MediaObject imported;

        using (var session = VaultStore.Open(vaultPath, Password.AsMemory()))
        {
            imported = await session.ImportMediaAsync(
                new MemoryStream(content, writable: false),
                content.LongLength);

            Assert.Equal(expectedMimeType, imported.MimeType);
            Assert.Equal(content.LongLength, imported.Length);
            Assert.Equal(MediaAvailability.AvailableLocal, imported.Availability);
            Assert.Equal(imported.ContentHash, imported.ContentHash.ToLowerInvariant());
            Assert.Equal(Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(content)),
                imported.ContentHash);
            Assert.Equal(content, session.Read(imported.OpaquePath));
            Assert.Equal(imported, Assert.Single(session.ListMedia().Objects));
            Assert.True(session.VerifyIntegrity().IsValid);
        }

        using var reopened = VaultStore.Open(vaultPath, Password.AsMemory());
        Assert.Equal(imported, Assert.Single(reopened.ListMedia().Objects));
        Assert.Equal(content, reopened.Read(imported.OpaquePath));
        Assert.True(reopened.VerifyIntegrity().IsValid);
    }

    [Fact]
    public async Task Oversized_intake_is_rejected_before_source_read_or_allocation()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());
        var source = new ThrowOnReadStream();
        var limits = new MediaLimits(
            maximumObjectBytes: 16,
            maximumChunkBytes: 8,
            maximumChunkCount: 2,
            maximumSignatureBytes: 16,
            maximumStreamDuration: TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<VaultMediaException>(
            () => session.ImportMediaAsync(source, contentLength: 17, limits));

        Assert.Equal(MediaFailureState.ObjectSizeLimitExceeded, exception.FailureState);
        Assert.Equal(0, source.ReadCalls);
        Assert.Empty(session.ListMedia().Objects);
        Assert.Empty(session.ListEntries());
    }

    [Fact]
    public async Task Cancelled_intake_does_not_change_active_vault()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());
        var before = File.ReadAllBytes(vaultPath);
        using var cancellation = new CancellationTokenSource();
        var source = new CancellingStream(
            cancellation,
            [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[20]]);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => session.ImportMediaAsync(
                source,
                source.Length,
                cancellationToken: cancellation.Token));

        Assert.Equal(before, File.ReadAllBytes(vaultPath));
        Assert.Empty(session.ListMedia().Objects);
        Assert.Empty(session.ListEntries());
        Assert.True(session.VerifyIntegrity().IsValid);
    }

    [Fact]
    public async Task Interrupted_commit_does_not_publish_partial_media()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());
        var before = File.ReadAllBytes(vaultPath);
        session.CommitFault = new ThrowBeforeReplaceFault();
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

        await Assert.ThrowsAsync<VaultUnavailableException>(
            () => session.ImportMediaAsync(
                new MemoryStream(content, writable: false),
                content.LongLength));

        Assert.Equal(before, File.ReadAllBytes(vaultPath));
        Assert.Empty(session.ListMedia().Objects);
        Assert.Empty(session.ListEntries());
        Assert.True(session.VerifyIntegrity().IsValid);
    }

    [Fact]
    public async Task Cancellation_at_commit_boundary_does_not_publish_media()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());
        var before = File.ReadAllBytes(vaultPath);
        using var cancellation = new CancellationTokenSource();
        session.CommitFault = new CancelBeforeReplaceFault(cancellation);
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => session.ImportMediaAsync(
                new MemoryStream(content, writable: false),
                content.LongLength,
                cancellationToken: cancellation.Token));

        Assert.Equal(before, File.ReadAllBytes(vaultPath));
        Assert.Empty(session.ListMedia().Objects);
        Assert.Empty(session.ListEntries());
        Assert.True(session.VerifyIntegrity().IsValid);
        Assert.Empty(Directory.GetFiles(workspace.Root, "*.tmp"));
    }

    [Fact]
    public async Task Intake_does_not_change_original_file_path_size_or_modified_time()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        var sourcePath = workspace.Path("renamed-source.txt");
        byte[] content = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
        File.WriteAllBytes(sourcePath, content);
        var modifiedAt = DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(sourcePath, modifiedAt);
        var originalLength = new FileInfo(sourcePath).Length;
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());

        await using (var source = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await session.ImportMediaAsync(source, originalLength);
        }

        Assert.True(File.Exists(sourcePath));
        Assert.Equal(originalLength, new FileInfo(sourcePath).Length);
        Assert.Equal(
            modifiedAt,
            File.GetLastWriteTimeUtc(sourcePath),
            TimeSpan.FromSeconds(1));
        Assert.Equal(content, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public async Task Intake_rejects_unknown_signature_and_declared_length_mismatch()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());

        var unsupported = await Assert.ThrowsAsync<VaultMediaException>(
            () => session.ImportMediaAsync(
                new MemoryStream("not-an-image"u8.ToArray(), writable: false),
                12));
        var mismatch = await Assert.ThrowsAsync<VaultMediaException>(
            () => session.ImportMediaAsync(
                new MemoryStream([0xFF, 0xD8, 0xFF, 0xE0, 1], writable: false),
                4));

        Assert.Equal(MediaFailureState.UnsupportedMediaType, unsupported.FailureState);
        Assert.Equal(MediaFailureState.Corrupted, mismatch.FailureState);
        Assert.Empty(session.ListMedia().Objects);
        Assert.Empty(session.ListEntries());
    }

    [Fact]
    public async Task Intake_remains_bounded_by_configured_chunk_count()
    {
        using var workspace = new VaultTestWorkspace();
        var vaultPath = workspace.Path("media.vault");
        using var creation = VaultStore.Create(vaultPath, Password.AsMemory());
        using var session = VaultStore.Open(vaultPath, Password.AsMemory());
        var limits = new MediaLimits(16, 4, 3, 16, TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<VaultMediaException>(
            () => session.ImportMediaAsync(
                new MemoryStream(new byte[16], writable: false),
                16,
                limits));

        Assert.Equal(MediaFailureState.ChunkCountLimitExceeded, exception.FailureState);
    }

    private sealed class ThrowOnReadStream : Stream
    {
        public int ReadCalls { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            throw new InvalidOperationException("Read must not be attempted.");
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            throw new InvalidOperationException("Read must not be attempted.");
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class CancellingStream(
        CancellationTokenSource cancellation,
        byte[] content) : MemoryStream(content, writable: false)
    {
        private int _reads;

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (++_reads == 2)
            {
                cancellation.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class ThrowBeforeReplaceFault : IVaultCommitFault
    {
        public void BeforeReplace() => throw new IOException("Synthetic interruption before media commit.");
    }

    private sealed class CancelBeforeReplaceFault(
        CancellationTokenSource cancellation) : IVaultCommitFault
    {
        public void BeforeReplace() => cancellation.Cancel();
    }

    private sealed class VaultTestWorkspace : IDisposable
    {
        public VaultTestWorkspace()
        {
            Root = global::System.IO.Path.Combine(
                global::System.IO.Path.GetTempPath(),
                "AtlasumMediaIntakeTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string Path(string name) => global::System.IO.Path.Combine(Root, name);

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
