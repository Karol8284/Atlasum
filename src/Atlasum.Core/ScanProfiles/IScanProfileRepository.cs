namespace Atlasum.Core.ScanProfiles;

/// <summary>
/// Stores reusable scan profiles without coupling them to the console parser.
/// </summary>
public interface IScanProfileRepository
{
    /// <summary>
    /// Creates or updates a named profile.
    /// </summary>
    void Save(ScanProfile profile);

    /// <summary>
    /// Returns a profile by name, or <see langword="null"/> when it does not exist.
    /// </summary>
    ScanProfile? GetByName(string name);

    /// <summary>
    /// Lists all profiles in case-insensitive name order.
    /// </summary>
    IReadOnlyList<ScanProfile> List();
}