namespace Atlasum.Infrastructure.Restic;

public sealed class ResticOptions
{
    public string ExecutablePath { get; init; } = "restic";
    public required IReadOnlyDictionary<string, string> Repositories { get; init; }
    public string? CacheDirectory { get; init; }
}
