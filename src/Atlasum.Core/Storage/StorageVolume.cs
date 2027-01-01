namespace Atlasum.Core.Storage;

public sealed record StorageVolume(
    long Id,
    string Identity,
    string? SerialNumber,
    long TotalBytes,
    string DisplayName,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc);

public sealed record StorageVolumeIdentity(
    string Identity,
    string? SerialNumber,
    long TotalBytes,
    string DisplayName);

public interface IStorageVolumeRepository
{
    long Register(StorageVolumeIdentity identity, DateTime observedAtUtc);

    StorageVolume? Get(long id);

    StorageVolume? GetByIdentity(string identity);

    IReadOnlyList<StorageVolume> List();
}

public interface IStorageVolumeIdentityProvider
{
    bool TryResolve(string path, out StorageVolumeIdentity? identity);
}
