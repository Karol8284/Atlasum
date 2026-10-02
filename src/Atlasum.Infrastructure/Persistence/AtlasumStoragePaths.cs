namespace Atlasum.Infrastructure.Persistence;

/// <summary>
/// Provides the default private location for Atlasum's local database.
/// </summary>
public static class AtlasumStoragePaths
{
    /// <summary>
    /// Gets the database path without creating or modifying any user data directory.
    /// </summary>
    public static string GetDefaultDatabasePath()
    {
        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var basePath = string.IsNullOrWhiteSpace(localApplicationData)
            ? Path.GetTempPath()
            : localApplicationData;

        return Path.Combine(basePath, "Atlasum", "atlasum.db");
    }
}