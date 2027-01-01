using Atlasum.Core.Storage;

namespace Atlasum.Application.Scanning;

public sealed class StorageVolumeRegistrationService
{
    private readonly IStorageVolumeIdentityProvider _provider;
    private readonly IStorageVolumeRepository _repository;
    private readonly TimeProvider _timeProvider;

    public StorageVolumeRegistrationService(
        IStorageVolumeIdentityProvider provider,
        IStorageVolumeRepository repository,
        TimeProvider? timeProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public long? RegisterRoot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return _provider.TryResolve(Path.GetFullPath(path), out var identity) &&
               identity is not null
            ? _repository.Register(identity, _timeProvider.GetUtcNow().UtcDateTime)
            : null;
    }
}
