using System.Buffers;

namespace Atlasum.Vault;

/// <summary>
/// Describes a media read request without a password, key, physical path, or public URL.
/// </summary>
public sealed record MediaReadRequest(Guid MediaObjectId);

/// <summary>
/// Provides controlled, read-only media access for an explicitly unlocked Vault session.
/// </summary>
public interface IVaultMediaStreamProvider : IDisposable
{
    /// <summary>
    /// Gets whether the underlying Vault session is open.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Lists media metadata only while the Vault is open.
    /// </summary>
    IReadOnlyList<MediaObject> ListMedia();

    /// <summary>
    /// Opens a bounded lease for one media object.
    /// </summary>
    MediaStreamLease OpenRead(MediaReadRequest request);

    /// <summary>
    /// Locks the Vault and invalidates all active leases.
    /// </summary>
    void Lock();
}

/// <summary>
/// Exposes a safe Vault media failure without leaking content or storage details.
/// </summary>
public sealed class VaultMediaException : VaultException
{
    /// <summary>
    /// Creates a typed media failure.
    /// </summary>
    public VaultMediaException(
        MediaFailureState failureState,
        string message)
        : base(message)
    {
        FailureState = failureState;
    }

    /// <summary>
    /// Gets the machine-readable failure state.
    /// </summary>
    public MediaFailureState FailureState { get; }
}

/// <summary>
/// Wraps one plaintext stream with read-only, size, chunk, and lease controls.
/// </summary>
public sealed class MediaStreamLease : Stream
{
    private readonly Stream _source;
    private readonly MediaLimits _limits;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _invalidation = new();
    private readonly object _deliveryGate = new();
    private long _bytesRead;
    private int _disposed;
    private int _locked;

    private MediaStreamLease(
        MediaObject media,
        Stream source,
        MediaLimits limits,
        TimeProvider timeProvider)
    {
        _source = source;
        _limits = limits;
        _timeProvider = timeProvider;
        Media = media;
        ExpiresAtUtc = timeProvider.GetUtcNow().Add(limits.MaximumStreamDuration);
    }

    /// <summary>
    /// Creates a controlled stream lease. The provider remains responsible for invalidating it on lock.
    /// </summary>
    public static MediaStreamLease Create(
        MediaObject media,
        Stream source,
        MediaLimits? limits = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(source);
        limits ??= MediaLimits.Default;
        if (!source.CanRead)
        {
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media source is not readable.");
        }

        if (media.Length > limits.MaximumObjectBytes)
        {
            source.Dispose();
            throw new VaultMediaException(
                MediaFailureState.ObjectSizeLimitExceeded,
                "The media object exceeds the configured size limit.");
        }

        if (source.CanSeek && source.Length != media.Length)
        {
            source.Dispose();
            throw new VaultMediaException(
                MediaFailureState.Corrupted,
                "The media source length does not match its authenticated metadata.");
        }

        return new MediaStreamLease(
            media,
            source,
            limits,
            timeProvider ?? TimeProvider.System);
    }

    /// <summary>
    /// Gets the validated media metadata associated with this lease.
    /// </summary>
    public MediaObject Media { get; }

    /// <summary>
    /// Gets the exclusive-use expiry instant.
    /// </summary>
    public DateTimeOffset ExpiresAtUtc { get; }

    /// <inheritdoc />
    public override bool CanRead
    {
        get
        {
            return Volatile.Read(ref _disposed) == 0 &&
                Volatile.Read(ref _locked) == 0 &&
                _timeProvider.GetUtcNow() < ExpiresAtUtc;
        }
    }

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length
    {
        get
        {
            _gate.Wait();
            try
            {
                EnsureLive();
                return Media.Length;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <inheritdoc />
    public override long Position
    {
        get
        {
            _gate.Wait();
            try
            {
                EnsureLive();
                return _bytesRead;
            }
            finally
            {
                _gate.Release();
            }
        }
        set => throw new NotSupportedException("Media leases are forward-only and read-only.");
    }

    /// <summary>
    /// Invalidates this lease because its Vault session is locked.
    /// </summary>
    public void Invalidate()
    {
        bool disposeSource;
        lock (_deliveryGate)
        {
            Interlocked.Exchange(ref _locked, 1);
            disposeSource = Interlocked.Exchange(ref _disposed, 1) == 0;
        }

        _invalidation.Cancel();
        if (disposeSource)
        {
            _source.Dispose();
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ValidateBuffer(buffer, offset, count);
        _gate.Wait();
        byte[]? rented = null;
        try
        {
            EnsureLive();
            var readLength = GetReadLength(count);
            if (readLength == 0)
            {
                return 0;
            }

            rented = ArrayPool<byte>.Shared.Rent(readLength);
            var read = _source.Read(rented, 0, readLength);
            Deliver(rented.AsSpan(0, read), buffer.AsSpan(offset, read));
            return read;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }
        catch (IOException)
        {
            ThrowIfInvalidated();
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media stream could not be read.");
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }

            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        _gate.Wait();
        byte[]? rented = null;
        try
        {
            EnsureLive();
            var readLength = GetReadLength(buffer.Length);
            if (readLength == 0)
            {
                return 0;
            }

            rented = ArrayPool<byte>.Shared.Rent(readLength);
            var read = _source.Read(rented, 0, readLength);
            Deliver(rented.AsSpan(0, read), buffer[..read]);
            return read;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }
        catch (IOException)
        {
            ThrowIfInvalidated();
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media stream could not be read.");
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }

            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ValidateBuffer(buffer, offset, count);
        await _gate.WaitAsync(cancellationToken);
        byte[]? rented = null;
        try
        {
            EnsureLive();
            var readLength = GetReadLength(count);
            if (readLength == 0)
            {
                return 0;
            }

            rented = ArrayPool<byte>.Shared.Rent(readLength);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _invalidation.Token);
            timeout.CancelAfter(GetRemainingLeaseDuration());
            int read;
            try
            {
                read = await _source.ReadAsync(
                    rented.AsMemory(0, readLength),
                    timeout.Token);
            }
            catch (OperationCanceledException)
            {
                ThrowIfInvalidated();
                throw;
            }

            Deliver(rented.AsSpan(0, read), buffer.AsSpan(offset, read));
            return read;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }
        catch (IOException)
        {
            ThrowIfInvalidated();
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media stream could not be read.");
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }

            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        byte[]? rented = null;
        try
        {
            EnsureLive();
            var readLength = GetReadLength(buffer.Length);
            if (readLength == 0)
            {
                return 0;
            }

            rented = ArrayPool<byte>.Shared.Rent(readLength);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _invalidation.Token);
            timeout.CancelAfter(GetRemainingLeaseDuration());
            int read;
            try
            {
                read = await _source.ReadAsync(
                    rented.AsMemory(0, readLength),
                    timeout.Token);
            }
            catch (OperationCanceledException)
            {
                ThrowIfInvalidated();
                throw;
            }

            Deliver(rented.AsSpan(0, read), buffer.Span[..read]);
            return read;
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }
        catch (IOException)
        {
            ThrowIfInvalidated();
            throw new VaultMediaException(
                MediaFailureState.Unavailable,
                "The media stream could not be read.");
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }

            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException("Media leases are forward-only.");

    /// <inheritdoc />
    public override void SetLength(long value) =>
        throw new NotSupportedException("Media leases are read-only.");

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Media leases are read-only.");

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) =>
        throw new NotSupportedException("Media leases are read-only.");

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            bool disposeSource;
            lock (_deliveryGate)
            {
                disposeSource = Interlocked.Exchange(ref _disposed, 1) == 0;
            }

            if (disposeSource)
            {
                _invalidation.Cancel();
                _source.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        bool disposeSource;
        lock (_deliveryGate)
        {
            disposeSource = Interlocked.Exchange(ref _disposed, 1) == 0;
        }

        if (disposeSource)
        {
            _invalidation.Cancel();
            await _source.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private void Deliver(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        lock (_deliveryGate)
        {
            EnsureLive();
            TrackRead(source.Length);
            source.CopyTo(destination);
        }
    }

    private void EnsureLive()
    {
        if (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            ObjectDisposedException.ThrowIf(true, this);
        }

        if (_timeProvider.GetUtcNow() >= ExpiresAtUtc)
        {
            throw new VaultMediaException(
                MediaFailureState.StreamExpired,
                "The media stream lease expired.");
        }
    }

    private int GetReadLength(int requestedBytes)
    {
        if (requestedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedBytes));
        }

        if (requestedBytes > _limits.MaximumChunkBytes)
        {
            throw new VaultMediaException(
                MediaFailureState.ChunkSizeLimitExceeded,
                "The requested media chunk exceeds the configured limit.");
        }

        var objectBytesRemaining = Math.Max(
            0,
            Math.Min(Media.Length - _bytesRead, _limits.MaximumObjectBytes - _bytesRead));
        if (objectBytesRemaining == 0)
        {
            return 0;
        }

        var chunkBytesRemaining = checked(
            ((long)_limits.MaximumChunkCount * _limits.MaximumChunkBytes) - _bytesRead);
        if (chunkBytesRemaining <= 0)
        {
            throw new VaultMediaException(
                MediaFailureState.ChunkCountLimitExceeded,
                "The media stream exceeded the configured chunk count.");
        }

        return checked((int)Math.Min(
            requestedBytes,
            Math.Min(objectBytesRemaining, chunkBytesRemaining)));
    }

    private void TrackRead(int read)
    {
        if (read <= 0)
        {
            return;
        }

        _bytesRead = checked(_bytesRead + read);
        if (_bytesRead > Media.Length || _bytesRead > _limits.MaximumObjectBytes)
        {
            throw new VaultMediaException(
                MediaFailureState.ObjectSizeLimitExceeded,
                "The media source exceeded its declared or configured size.");
        }

        var consumedChunks = (_bytesRead + _limits.MaximumChunkBytes - 1) /
            _limits.MaximumChunkBytes;
        if (consumedChunks > _limits.MaximumChunkCount)
        {
            throw new VaultMediaException(
                MediaFailureState.ChunkCountLimitExceeded,
                "The media stream exceeded the configured chunk count.");
        }
    }

    private TimeSpan GetRemainingLeaseDuration()
    {
        var remaining = ExpiresAtUtc - _timeProvider.GetUtcNow();
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private void ThrowIfInvalidated()
    {
        if (Volatile.Read(ref _locked) != 0)
        {
            throw CreateLockedException();
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            ObjectDisposedException.ThrowIf(true, this);
        }

        if (_timeProvider.GetUtcNow() >= ExpiresAtUtc)
        {
            throw new VaultMediaException(
                MediaFailureState.StreamExpired,
                "The media stream lease expired.");
        }
    }

    private static VaultMediaException CreateLockedException() =>
        new(
            MediaFailureState.Locked,
            "The Vault was locked before the media lease completed.");

    private static void ValidateBuffer(byte[] buffer, int offset, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset > buffer.Length - count)
        {
            throw new ArgumentException("The offset and count exceed the buffer length.");
        }
    }
}
