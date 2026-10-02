namespace Atlasum.Infrastructure.Persistence;

internal static class SqliteProviderBootstrap
{
    private static readonly Lazy<bool> IsInitialized = new(Initialize);

    public static void EnsureInitialized()
    {
        _ = IsInitialized.Value;
    }

    private static bool Initialize()
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        SQLitePCL.raw.FreezeProvider();
        return true;
    }
}