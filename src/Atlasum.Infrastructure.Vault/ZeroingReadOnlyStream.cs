using System.Security.Cryptography;

namespace Atlasum.Infrastructure.Vault;

internal sealed class ZeroingReadOnlyStream : Stream
{
    private readonly object _sync = new();
    private MemoryStream? _stream;
    private byte[]? _bytes;
    private bool _disposed;

    internal ZeroingReadOnlyStream(byte[] bytes)
    {
        _bytes = bytes;
        _stream = new MemoryStream(bytes, writable: false);
    }

    public override bool CanRead
    {
        get
        {
            lock (_sync)
            {
                return !_disposed;
            }
        }
    }

    public override bool CanSeek
    {
        get
        {
            lock (_sync)
            {
                return !_disposed;
            }
        }
    }

    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            lock (_sync)
            {
                EnsureOpen();
                return _stream!.Length;
            }
        }
    }

    public override long Position
    {
        get
        {
            lock (_sync)
            {
                EnsureOpen();
                return _stream!.Position;
            }
        }
        set
        {
            lock (_sync)
            {
                EnsureOpen();
                _stream!.Position = value;
            }
        }
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (_sync)
        {
            EnsureOpen();
            return _stream!.Read(buffer, offset, count);
        }
    }

    public override int Read(Span<byte> buffer)
    {
        lock (_sync)
        {
            EnsureOpen();
            return _stream!.Read(buffer);
        }
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(buffer, offset, count));
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override int ReadByte()
    {
        lock (_sync)
        {
            EnsureOpen();
            return _stream!.ReadByte();
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (_sync)
        {
            EnsureOpen();
            return _stream!.Seek(offset, origin);
        }
    }

    public override void SetLength(long value) =>
        throw new NotSupportedException("Vault preview streams are read-only.");

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Vault preview streams are read-only.");

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_sync)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _stream?.Dispose();
                    _stream = null;
                    if (_bytes is not null)
                    {
                        CryptographicOperations.ZeroMemory(_bytes);
                        _bytes = null;
                    }
                }
            }
        }

        base.Dispose(disposing);
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed || _stream is null, this);
    }
}
