using Atlasum.Application.Vault;
using Atlasum.Vault;

namespace Atlasum.Infrastructure.Vault;

/// <summary>
/// Owns an unlocked Vault session and exposes only bounded read-only preview operations.
/// </summary>
public sealed class LocalVaultPreviewProvider : IVaultPreviewProvider
{
    private readonly VaultSession _session;
    private readonly List<ZeroingReadOnlyStream> _streams = [];
    private readonly object _sync = new();
    private bool _disposed;

    private LocalVaultPreviewProvider(VaultSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>
    /// Explicitly unlocks a local Vault while keeping key material inside Atlasum.Vault.
    /// </summary>
    public static LocalVaultPreviewProvider Open(string vaultPath, ReadOnlyMemory<char> password)
    {
        var session = VaultStore.Open(vaultPath, password);
        return new LocalVaultPreviewProvider(session);
    }

    /// <inheritdoc />
    public bool IsOpen
    {
        get
        {
            lock (_sync)
            {
                return !_disposed && _session.Status == VaultStatus.Open;
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<VaultPreviewItem> List()
    {
        lock (_sync)
        {
            EnsureOpen();
            return _session.ListEntries()
                .Select(entry => new VaultPreviewItem(entry.Name, entry.Length))
                .ToArray();
        }
    }

    /// <inheritdoc />
    public Stream OpenRead(string entryName)
    {
        lock (_sync)
        {
            EnsureOpen();
            var stream = new ZeroingReadOnlyStream(_session.Read(entryName));
            _streams.Add(stream);
            return stream;
        }
    }

    /// <summary>
    /// Creates an encrypted backup while preserving the exclusive in-session verification state.
    /// </summary>
    internal string Backup(string outputPath)
    {
        lock (_sync)
        {
            EnsureOpen();
            return _session.Backup(outputPath);
        }
    }

    /// <inheritdoc />
    public void Lock()
    {
        if (_disposed)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var stream in _streams)
            {
                stream.Dispose();
            }

            _streams.Clear();
            _session.Lock();
            _disposed = true;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Lock();

    private void EnsureOpen()
    {
        if (_disposed || !IsOpen)
        {
            throw new InvalidOperationException("The Vault preview session is locked.");
        }
    }
}
