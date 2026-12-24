namespace Atlasum.Vault;

/// <summary>
/// Describes a safe vault failure without exposing key or payload material.
/// </summary>
public class VaultException : Exception
{
    /// <summary>
    /// Creates a vault failure with a safe, user-facing message.
    /// </summary>
    protected VaultException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Indicates that the password did not unlock the selected wrapper or the wrapper was modified.
/// </summary>
public sealed class VaultCredentialException : VaultException
{
    /// <summary>
    /// Creates an ambiguous credential/wrapper rejection.
    /// </summary>
    public VaultCredentialException(Exception? innerException = null)
        : base("The password or encrypted key wrapper was rejected.", innerException)
    {
    }
}

/// <summary>
/// Indicates that the vault cannot be parsed or fails authenticated integrity checks.
/// </summary>
public sealed class VaultCorruptedException : VaultException
{
    /// <summary>
    /// Creates an integrity failure without including plaintext data.
    /// </summary>
    public VaultCorruptedException(string message = "The vault failed integrity verification.", Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Indicates that storage or an exclusive vault lock is unavailable.
/// </summary>
public sealed class VaultUnavailableException : VaultException
{
    /// <summary>
    /// Creates an unavailable-vault failure.
    /// </summary>
    public VaultUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
