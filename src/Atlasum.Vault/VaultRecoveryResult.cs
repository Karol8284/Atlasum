namespace Atlasum.Vault;

/// <summary>
/// Describes a completed vault recovery and its replacement recovery token.
/// </summary>
public sealed class VaultRecoveryResult : IDisposable
{
    private byte[]? _recoveryToken;

    internal VaultRecoveryResult(string vaultPath, byte[] recoveryToken)
    {
        VaultPath = vaultPath;
        _recoveryToken = recoveryToken;
    }

    /// <summary>
    /// Gets the absolute vault file path.
    /// </summary>
    public string VaultPath { get; }

    /// <summary>
    /// Encodes the replacement recovery token.
    /// </summary>
    public string GetRecoveryToken()
    {
        ObjectDisposedException.ThrowIf(_recoveryToken is null, this);
        return Convert.ToHexString(_recoveryToken).ToLowerInvariant();
    }

    /// <summary>
    /// Clears the in-process recovery token reference.
    /// </summary>
    public void Dispose()
    {
        if (_recoveryToken is not null)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(_recoveryToken);
            _recoveryToken = null;
        }
    }
}
