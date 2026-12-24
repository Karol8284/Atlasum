namespace Atlasum.Vault;

/// <summary>
/// Describes the level and outcome of vault verification.
/// </summary>
public sealed record VaultVerificationResult(
    bool IsValid,
    VaultVerificationLevel Level,
    IReadOnlyList<string> Errors)
{
    /// <summary>
    /// Gets a successful result.
    /// </summary>
    public static VaultVerificationResult Success(VaultVerificationLevel level) =>
        new(true, level, Array.Empty<string>());

    /// <summary>
    /// Gets a failed result.
    /// </summary>
    public static VaultVerificationResult Failure(VaultVerificationLevel level, params string[] errors) =>
        new(false, level, errors);
}

/// <summary>
/// Distinguishes parsing-only verification from authenticated cryptographic verification.
/// </summary>
public enum VaultVerificationLevel
{
    /// <summary>
    /// Validates version, lengths, references, and required file structure without deriving a key.
    /// </summary>
    Structural,
    /// <summary>
    /// Validates authenticated wrappers, catalog, manifest, and payload with the data key.
    /// </summary>
    Cryptographic
}
