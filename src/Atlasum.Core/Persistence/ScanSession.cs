using Atlasum.Core.Inventory;

namespace Atlasum.Core.Persistence;

/// <summary>
/// Represents one immutable result of scanning a root directory.
/// </summary>
public sealed record ScanSession(
    Guid Id,
    string RootPath,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    IReadOnlyList<FileRecord> Files,
    IReadOnlyList<ScanError> Errors,
    long? StorageVolumeId = null)
{
    /// <summary>
    /// Gets whether publication must retain missing baseline files because enumeration was scoped.
    /// This write policy is not part of the reconstructed effective snapshot.
    /// </summary>
    public bool PreserveMissingFiles { get; init; }

    /// <summary>
    /// Creates a new scan session after validating its identifying data.
    /// </summary>
    public static ScanSession Create(
        string rootPath,
        DateTime startedAtUtc,
        DateTime completedAtUtc,
        IReadOnlyList<FileRecord> files,
        IReadOnlyList<ScanError> errors,
        long? storageVolumeId = null,
        bool preserveMissingFiles = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(errors);

        if (completedAtUtc < startedAtUtc)
        {
            throw new ArgumentOutOfRangeException(
                nameof(completedAtUtc),
                "A scan cannot complete before it starts.");
        }

        return new ScanSession(
            Guid.NewGuid(),
            Path.GetFullPath(rootPath),
            startedAtUtc.ToUniversalTime(),
            completedAtUtc.ToUniversalTime(),
            files.ToArray(),
            errors.ToArray(),
            storageVolumeId)
        {
            PreserveMissingFiles = preserveMissingFiles
        };
    }
}