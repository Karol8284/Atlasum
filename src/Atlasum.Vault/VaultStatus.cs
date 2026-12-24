namespace Atlasum.Vault;

/// <summary>
/// Represents the externally visible state of a local vault.
/// </summary>
public enum VaultStatus
{
    /// <summary>
    /// No vault is currently selected by the process.
    /// </summary>
    Closed,
    /// <summary>
    /// A structurally recognized vault is selected but its data key is unavailable.
    /// </summary>
    Locked,
    /// <summary>
    /// The vault is authenticated and owns an exclusive lock and data key.
    /// </summary>
    Open,
    /// <summary>
    /// Parsing or authenticated integrity verification detected corruption.
    /// </summary>
    Corrupted,
    /// <summary>
    /// The vault storage, format provider, or required access is unavailable.
    /// </summary>
    Unavailable
}
