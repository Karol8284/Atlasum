using Atlasum.Core.Inventory;

namespace Atlasum.Core.ScanProfiles;

/// <summary>
/// Owns validation and update rules for named local scan profiles.
/// </summary>
public sealed class ScanProfileService
{
    private readonly IScanProfileRepository _repository;

    /// <summary>
    /// Creates the service over a profile repository.
    /// </summary>
    public ScanProfileService(IScanProfileRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    /// <summary>
    /// Creates or replaces a profile with the supplied root and scan preferences.
    /// </summary>
    public ScanProfile Save(string name, string rootPath, ScanOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(options);

        if (options.MaximumDepth is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The maximum scan depth cannot be negative.");
        }

        var existingProfile = _repository.GetByName(name.Trim());
        var profile = new ScanProfile(
            existingProfile?.Id ?? Guid.NewGuid(),
            name.Trim(),
            Path.GetFullPath(rootPath),
            options.IncludeHiddenAndSystemFiles,
            options.FollowReparsePoints,
            options.MaximumDepth,
            options.ExcludedDirectoryPaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            DateTime.UtcNow);

        _repository.Save(profile);
        return profile;
    }

    /// <summary>
    /// Returns one profile by name.
    /// </summary>
    public ScanProfile? Get(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return _repository.GetByName(name.Trim());
    }

    /// <summary>
    /// Lists all configured profiles.
    /// </summary>
    public IReadOnlyList<ScanProfile> List()
    {
        return _repository.List();
    }
}