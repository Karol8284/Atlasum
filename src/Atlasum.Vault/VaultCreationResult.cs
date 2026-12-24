namespace Atlasum.Vault;

/// <summary>
/// Describes a newly created vault and the recovery token that must be kept independently.
/// </summary>
public sealed class VaultCreationResult : IDisposable
{
    private byte[]? _recoveryToken;

    internal VaultCreationResult(string vaultPath, byte[] recoveryToken)
    {
        VaultPath = vaultPath;
        _recoveryToken = recoveryToken;
    }

    /// <summary>
    /// Gets the absolute vault file path.
    /// </summary>
    public string VaultPath { get; }

    /// <summary>
    /// Encodes the one-time recovery token in an unambiguous textual representation.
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
