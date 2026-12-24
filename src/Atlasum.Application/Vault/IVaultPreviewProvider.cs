namespace Atlasum.Application.Vault;

/// <summary>
/// Provides controlled read-only access to an already unlocked Vault session.
/// </summary>
public interface IVaultPreviewProvider : IDisposable
{
    /// <summary>
    /// Gets whether the provider currently owns an unlocked Vault session.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Lists opaque, user-selected entry metadata without exposing a physical Vault path.
    /// </summary>
    IReadOnlyList<VaultPreviewItem> List();

    /// <summary>
    /// Opens a bounded, read-only stream owned by the active Vault session.
    /// </summary>
    Stream OpenRead(string entryName);

    /// <summary>
    /// Clears active plaintext streams and locks the Vault.
    /// </summary>
    void Lock();
}

/// <summary>
/// Indicates whether a host can expose local Vault creation and lifecycle management.
/// </summary>
public interface IVaultHostCapability
{
    /// <summary>
    /// Gets whether the host can manage local Vaults.
    /// </summary>
    bool CanManageLocalVaults { get; }
}

/// <summary>
/// Describes one decrypted Vault entry without exposing its storage location.
/// </summary>
public sealed record VaultPreviewItem(string Name, long Length);
