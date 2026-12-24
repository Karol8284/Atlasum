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
        SQLitePCL.Batteries_V2.Init();
        return true;
    }
}