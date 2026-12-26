using Atlasum.Vault.Internal;

namespace Atlasum.Vault.Tests;

public sealed class MediaContractTests
{
    public static TheoryData<MediaFormat, string, byte[]> SupportedSignatures => new()
    {
        { MediaFormat.Jpeg, "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0, 0] },
        { MediaFormat.Png, "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A] },
        { MediaFormat.WebP, "image/webp", "RIFF\x04\0\0\0WEBP"u8.ToArray() },
        { MediaFormat.Pdf, "application/pdf", "%PDF-1.7\n"u8.ToArray() },
        { MediaFormat.Mp4, "video/mp4", CreateMp4Signature() },
        { MediaFormat.WebM, "video/webm", CreateWebMSignature() }
    };

    [Fact]
    public void Allow_list_contains_only_the_six_M0_formats()
    {
        Assert.Equal(
            ["image/jpeg", "image/png", "image/webp", "application/pdf", "video/mp4", "video/webm"],
            MediaTypeAllowList.Items.Select(item => item.MimeType));
        Assert.False(MediaTypeAllowList.TryResolve("image/gif", out _));
        Assert.False(MediaTypeAllowList.TryResolve("application/octet-stream", out _));
    }

    [Theory]
    [MemberData(nameof(SupportedSignatures))]
    public void Supported_signatures_are_validated_independently_of_extension(
        MediaFormat expectedFormat,
        string mimeType,
        byte[] signature)
    {
        var result = MediaSignatureValidator.Validate(signature, contentLength: signature.Length, mimeType);

        Assert.True(result.IsValid);
        Assert.Equal(MediaFailureState.None, result.FailureState);
        Assert.Equal(expectedFormat, result.DetectedType!.Format);
        Assert.Equal(mimeType, result.DetectedType!.MimeType);
    }

    [Fact]
    public void Renamed_file_does_not_enable_preview_when_signature_is_unknown()
    {
        var fakeJpegNamedAsText = "not an image"u8.ToArray();

        var result = MediaSignatureValidator.Validate(
            fakeJpegNamedAsText,
            fakeJpegNamedAsText.Length,
            "image/jpeg");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.UnsupportedMediaType, result.FailureState);
    }

    [Fact]
    public void Signature_and_claimed_MIME_must_match()
    {
        var result = MediaSignatureValidator.Validate(
            [0xFF, 0xD8, 0xFF, 0xE0],
            contentLength: 4,
            "image/png");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.SignatureMismatch, result.FailureState);
    }

    [Fact]
    public void Signature_window_cannot_exceed_declared_content_length()
    {
        var result = MediaSignatureValidator.Validate(
            [0xFF, 0xD8, 0xFF, 0xE0],
            contentLength: 3,
            "image/jpeg");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.Corrupted, result.FailureState);
    }

    [Fact]
    public void Unsupported_claimed_MIME_is_rejected_even_for_known_signature()
    {
        var result = MediaSignatureValidator.Validate(
            [0xFF, 0xD8, 0xFF, 0xE0],
            contentLength: 4,
            "image/jpg");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.UnsupportedMediaType, result.FailureState);
    }

    [Fact]
    public void Malformed_RIFF_header_is_not_accepted_as_WebP()
    {
        var malformed = "RIFF\x00\x00\x00\x00WEBP"u8.ToArray();

        var result = MediaSignatureValidator.Validate(
            malformed,
            malformed.Length,
            "image/webp");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.UnsupportedMediaType, result.FailureState);
    }

    [Fact]
    public async Task Oversized_content_is_rejected_before_reading()
    {
        var source = new ThrowOnReadStream();
        var limits = new MediaLimits(16, 8, 2, 16, TimeSpan.FromSeconds(5));

        var result = await MediaSignatureValidator.ValidateAsync(
            source,
            contentLength: 17,
            "image/jpeg",
            limits);

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.ObjectSizeLimitExceeded, result.FailureState);
        Assert.Equal(0, source.ReadCalls);
    }

    [Fact]
    public async Task Signature_probe_is_bounded_and_zeroed_after_validation()
    {
        var source = new TrackingReadStream([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5]);
        var limits = new MediaLimits(64, 8, 8, 16, TimeSpan.FromSeconds(5));

        var result = await MediaSignatureValidator.ValidateAsync(
            source,
            contentLength: 9,
            "image/jpeg",
            limits);

        Assert.True(result.IsValid);
        Assert.Equal(9, source.BytesRead);
    }

    [Fact]
    public async Task Signature_validator_rejects_declared_length_mismatch_before_reading()
    {
        using var source = new MemoryStream([0xFF, 0xD8, 0xFF, 0xE0]);

        var result = await MediaSignatureValidator.ValidateAsync(
            source,
            contentLength: 3,
            "image/jpeg");

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.Corrupted, result.FailureState);
        Assert.Equal(0, source.Position);
    }

    [Fact]
    public async Task Cancelled_signature_probe_has_explicit_failure_state()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await MediaSignatureValidator.ValidateAsync(
            new MemoryStream([0xFF, 0xD8, 0xFF]),
            contentLength: 3,
            cancellationToken: cancellation.Token);

        Assert.False(result.IsValid);
        Assert.Equal(MediaFailureState.Cancelled, result.FailureState);
    }

    [Fact]
    public void Stream_lease_rejects_an_oversized_read_before_source_access()
    {
        var source = new ThrowOnReadStream();
        var media = CreateMedia(sourceLength: 16);
        var limits = new MediaLimits(16, 8, 2, 16, TimeSpan.FromSeconds(5));
        using var lease = MediaStreamLease.Create(media, source, limits);

        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(new byte[9], 0, 9));

        Assert.Equal(MediaFailureState.ChunkSizeLimitExceeded, exception.FailureState);
        Assert.Equal(0, source.ReadCalls);
    }

    [Fact]
    public void Stream_lease_rejects_source_length_mismatch()
    {
        var exception = Assert.Throws<VaultMediaException>(
            () => MediaStreamLease.Create(
                CreateMedia(sourceLength: 8),
                new MemoryStream(new byte[16])));

        Assert.Equal(MediaFailureState.Corrupted, exception.FailureState);
    }

    [Fact]
    public void Stream_lease_rejects_more_than_allowed_chunks()
    {
        var media = CreateMedia(sourceLength: 16);
        var limits = new MediaLimits(16, 8, 1, 16, TimeSpan.FromSeconds(5));
        using var lease = MediaStreamLease.Create(
            media,
            new MemoryStream(new byte[16]),
            limits);

        Assert.Equal(8, lease.Read(new byte[8]));
        var destination = Enumerable.Repeat((byte)0x7B, 8).ToArray();
        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(destination));

        Assert.Equal(MediaFailureState.ChunkCountLimitExceeded, exception.FailureState);
        Assert.All(destination, value => Assert.Equal(0x7B, value));
    }

    [Fact]
    public void Stream_lease_does_not_release_bytes_read_after_expiry()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-25T00:00:00Z"));
        var source = new ExpiringReadStream(time);
        var limits = new MediaLimits(8, 8, 1, 16, TimeSpan.FromSeconds(5));
        using var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            source,
            limits,
            time);
        var destination = Enumerable.Repeat((byte)0x7B, 8).ToArray();

        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(destination));

        Assert.Equal(MediaFailureState.StreamExpired, exception.FailureState);
        Assert.All(destination, value => Assert.Equal(0x7B, value));
    }

    [Fact]
    public void Stream_lease_rejects_a_read_after_expiry()
    {
        var time = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-25T00:00:00Z"));
        var limits = new MediaLimits(16, 8, 2, 16, TimeSpan.FromSeconds(5));
        using var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            new MemoryStream(new byte[8]),
            limits,
            time);
        time.Advance(TimeSpan.FromSeconds(5));

        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(new byte[8]));

        Assert.Equal(MediaFailureState.StreamExpired, exception.FailureState);
        Assert.False(lease.CanRead);
    }

    [Fact]
    public void Lock_invalidates_an_active_stream_lease()
    {
        var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            new MemoryStream(new byte[8]));
        lease.Invalidate();

        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(new byte[8]));

        Assert.Equal(MediaFailureState.Locked, exception.FailureState);
        Assert.False(lease.CanRead);
    }

    [Fact]
    public async Task Lock_cancels_an_active_asynchronous_read_without_waiting_for_source_completion()
    {
        var source = new CancellableReadStream();
        var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            source);
        var destination = Enumerable.Repeat((byte)0x7B, 8).ToArray();
        var read = lease.ReadAsync(destination).AsTask();
        await source.ReadStarted.Task;

        lease.Invalidate();

        var exception = await Assert.ThrowsAsync<VaultMediaException>(() => read);
        Assert.Equal(MediaFailureState.Locked, exception.FailureState);
        Assert.All(destination, value => Assert.Equal(0x7B, value));
    }

    [Fact]
    public void Source_IO_exception_is_not_exposed_from_media_failure()
    {
        using var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            new FailingReadStream());

        var exception = Assert.Throws<VaultMediaException>(
            () => lease.Read(new byte[8]));

        Assert.Equal(MediaFailureState.Unavailable, exception.FailureState);
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void Media_stream_is_forward_only_and_read_only()
    {
        using var lease = MediaStreamLease.Create(
            CreateMedia(sourceLength: 8),
            new MemoryStream(new byte[8]));

        Assert.False(lease.CanSeek);
        Assert.False(lease.CanWrite);
        Assert.Throws<NotSupportedException>(() => lease.Position = 1);
        Assert.Throws<NotSupportedException>(() => lease.Write(new byte[1]));
    }

    [Fact]
    public void Media_manifest_round_trips_with_entries_inside_encrypted_payload_codec()
    {
        var media = CreateMedia(sourceLength: 4096);
        var document = new VaultDocument();
        document.Entries.Add("document-001", "synthetic private archive"u8.ToArray());
        document.MediaObjects.Add(media);

        var payload = VaultPayloadCodec.Serialize(document);
        var parsed = VaultPayloadCodec.Parse(payload);

        try
        {
            Assert.Equal("synthetic private archive"u8.ToArray(), parsed.Entries["document-001"]);
            var actual = Assert.Single(parsed.MediaObjects);
            Assert.Equal(media, actual);
            Assert.Equal(MediaManifest.CurrentVersion, new MediaManifest(parsed.MediaObjects).Version);
        }
        finally
        {
            VaultPayloadCodec.Clear(parsed);
            VaultPayloadCodec.Clear(document);
        }
    }

    [Fact]
    public void Legacy_payload_without_media_manifest_remains_readable()
    {
        var entries = new Dictionary<string, byte[]>
        {
            ["legacy-entry"] = "legacy synthetic bytes"u8.ToArray()
        };

        var payload = VaultPayloadCodec.Serialize(entries);
        var parsed = VaultPayloadCodec.Parse(payload);

        try
        {
            Assert.Empty(parsed.MediaObjects);
            Assert.Equal(entries["legacy-entry"], parsed.Entries["legacy-entry"]);
        }
        finally
        {
            VaultPayloadCodec.Clear(parsed);
            foreach (var entry in entries)
            {
                Array.Clear(entry.Value);
            }
        }
    }

    [Fact]
    public void Manifest_rejects_duplicate_object_IDs_and_paths()
    {
        var first = CreateMedia(sourceLength: 8);
        var duplicateId = new MediaObject(
            first.Id,
            "media-other",
            first.MimeType,
            first.Length,
            first.CreatedAtUtc,
            first.ModifiedAtUtc,
            first.ContentHash,
            first.EncryptionEpoch);
        var duplicatePath = new MediaObject(
            Guid.NewGuid(),
            first.OpaquePath,
            first.MimeType,
            first.Length,
            first.CreatedAtUtc,
            first.ModifiedAtUtc,
            first.ContentHash,
            first.EncryptionEpoch);

        Assert.Throws<ArgumentException>(() => new MediaManifest([first, duplicateId]));
        Assert.Throws<ArgumentException>(() => new MediaManifest([first, duplicatePath]));
    }

    [Fact]
    public void Media_metadata_rejects_physical_path_and_unsupported_MIME()
    {
        Assert.Throws<ArgumentException>(() => new MediaObject(
            Guid.NewGuid(),
            "/private/image.jpg",
            "image/jpeg",
            8,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            new string('a', 64),
            1));
        Assert.Throws<ArgumentException>(() => new MediaObject(
            Guid.NewGuid(),
            "media-001",
            "image/gif",
            8,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            new string('a', 64),
            1));
    }

    [Fact]
    public void Locked_session_does_not_return_media_metadata()
    {
        using var workspace = new VaultTestWorkspace();
        var path = workspace.Path("media.vault");
        using var creation = VaultStore.Create(path, "correct-horse-media-password!".AsMemory());
        var session = VaultStore.Open(path, "correct-horse-media-password!".AsMemory());
        session.Lock();

        Assert.Throws<ObjectDisposedException>(() => session.ListMedia());
    }

    private static MediaObject CreateMedia(long sourceLength) =>
        new(
            Guid.NewGuid(),
            "media-" + Guid.NewGuid().ToString("N"),
            "image/jpeg",
            sourceLength,
            DateTimeOffset.Parse("2026-12-25T00:00:00Z"),
            DateTimeOffset.Parse("2026-12-25T00:00:00Z"),
            new string('a', 64),
            1);

    private static byte[] CreateMp4Signature() =>
    [
        0, 0, 0, 24,
        (byte)'f', (byte)'t', (byte)'y', (byte)'p',
        (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        0, 0, 2, 0,
        (byte)'i', (byte)'s', (byte)'o', (byte)'m',
        (byte)'i', (byte)'s', (byte)'o', (byte)'2'
    ];

    private static byte[] CreateWebMSignature() =>
    [
        0x1A, 0x45, 0xDF, 0xA3,
        0x9F, 0x01, 0x42, 0x82, 0x84,
        (byte)'w', (byte)'e', (byte)'b', (byte)'m'
    ];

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

        public override int Read(Span<byte> buffer)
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

    private sealed class TrackingReadStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public int BytesRead { get; private set; }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = base.ReadAsync(buffer, cancellationToken);
            BytesRead += buffer.Length;
            return read;
        }
    }

    private sealed class ExpiringReadStream(ManualTimeProvider time) : Stream
    {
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
            buffer.AsSpan(offset, count).Fill(0x2A);
            time.Advance(TimeSpan.FromSeconds(5));
            return count;
        }

        public override int Read(Span<byte> buffer)
        {
            buffer.Fill(0x2A);
            time.Advance(TimeSpan.FromSeconds(5));
            return buffer.Length;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class CancellableReadStream : Stream
    {
        public TaskCompletionSource ReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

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

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class FailingReadStream : Stream
    {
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

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("/private/storage/path.vault");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }

    private sealed class VaultTestWorkspace : IDisposable
    {
        public VaultTestWorkspace()
        {
            Root = global::System.IO.Path.Combine(
                global::System.IO.Path.GetTempPath(),
                "AtlasumMediaTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string Path(string name) => System.IO.Path.Combine(Root, name);

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
