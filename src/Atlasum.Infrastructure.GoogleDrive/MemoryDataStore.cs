using Google.Apis.Util.Store;

namespace Atlasum.Infrastructure.GoogleDrive;

internal sealed class MemoryDataStore : IDataStore
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public Task StoreAsync<T>(string key, T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_sync)
        {
            _values[key] = value;
        }

        return Task.CompletedTask;
    }

    public Task DeleteAsync<T>(string key)
    {
        lock (_sync)
        {
            _values.Remove(key);
        }

        return Task.CompletedTask;
    }

    public Task<T> GetAsync<T>(string key)
    {
        lock (_sync)
        {
            if (_values.TryGetValue(key, out var value) && value is T typed)
            {
                return Task.FromResult(typed);
            }
        }

        return Task.FromResult(default(T)!);
    }

    public Task ClearAsync()
    {
        Clear();
        return Task.CompletedTask;
    }

    internal void Clear()
    {
        lock (_sync)
        {
            _values.Clear();
        }
    }
}
