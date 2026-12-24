namespace Atlasum.Application.Vault;

/// <summary>
/// Orchestrates read-only preview access without receiving passwords or key material.
/// </summary>
public sealed class VaultPreviewService
{
    private readonly IVaultPreviewProvider _provider;

    /// <summary>
    /// Creates a preview use case over an explicitly unlocked provider.
    /// </summary>
    public VaultPreviewService(IVaultPreviewProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    /// <summary>
    /// Lists entries only while the provider is open.
    /// </summary>
    public IReadOnlyList<VaultPreviewItem> List()
    {
        EnsureOpen();
        return _provider.List();
    }

    /// <summary>
    /// Opens a controlled read-only stream for one entry.
    /// </summary>
    public Stream OpenRead(string entryName)
    {
        EnsureOpen();
        return _provider.OpenRead(entryName);
    }

    /// <summary>
    /// Locks the provider and invalidates active plaintext streams.
    /// </summary>
    public void Lock()
    {
        _provider.Lock();
    }

    private void EnsureOpen()
    {
        if (!_provider.IsOpen)
        {
            throw new InvalidOperationException("The Vault must be explicitly unlocked before preview.");
        }
    }
}
