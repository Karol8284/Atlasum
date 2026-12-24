namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Describes whether a SQLite database is structurally safe to use as an Atlasum recovery source.
/// </summary>
public sealed record SqliteDatabaseVerificationResult(bool IsValid, IReadOnlyList<string> Errors);
