namespace Atlasum.Application.Backup;

public enum BackupDataClassification
{
    Unclassified,
    A,
    B,
    C
}

public enum BackupStorageMedium
{
    Unknown,
    InternalDisk,
    RemovableDisk,
    LocalNetwork,
    CloudEncrypted
}

public sealed record BackupProtectionAssessment(
    Guid ProtectionSetId,
    string DisplayName,
    BackupDataClassification Classification,
    int CopyCount,
    int MediumCount,
    bool HasOffsiteCopy,
    bool AllCopiesVerified,
    DateTimeOffset? LastVerificationAtUtc,
    IReadOnlyList<string> Locations,
    bool IsProtected);

public static class BackupProtectionAssessmentService
{
    public static IReadOnlyList<BackupProtectionAssessment> Assess(
        IReadOnlyList<BackupWorkerJobPolicy> policies,
        IReadOnlyList<BackupJobStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(statuses);
        var statusesByJob = statuses.ToDictionary(status => status.JobId);
        return policies
            .GroupBy(policy => policy.ProtectionSetId ?? policy.JobId)
            .Select(group =>
            {
                var first = group.First();
                var repositoryCopies = group
                    .GroupBy(policy => policy.RepositoryId, StringComparer.Ordinal)
                    .Select(copyGroup => copyGroup.First())
                    .ToArray();
                var locations = repositoryCopies
                    .Select(policy => policy.RepositoryDisplayLocation ??
                                     policy.RepositoryId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var media = new HashSet<BackupStorageMedium>
                {
                    first.SourceMedium
                };
                foreach (var policy in repositoryCopies)
                {
                    media.Add(policy.RepositoryMedium);
                }

                media.Remove(BackupStorageMedium.Unknown);
                var copyCount = 1 + repositoryCopies.Length;
                var hasOffsiteCopy = repositoryCopies.Any(
                    policy => policy.IsRepositoryOffsite);
                var allVerified = repositoryCopies.All(policy =>
                    statusesByJob.TryGetValue(policy.JobId, out var status) &&
                    status.LastVerificationSucceeded == true);
                var verificationTimes = repositoryCopies
                    .Select(policy =>
                        statusesByJob.TryGetValue(policy.JobId, out var status)
                            ? status.LastVerificationAtUtc
                            : null)
                    .Where(value => value is not null)
                    .Select(value => value!.Value)
                    .ToArray();
                var isProtected =
                    first.Classification is not BackupDataClassification.Unclassified &&
                    copyCount >= 3 &&
                    media.Count >= 2 &&
                    hasOffsiteCopy &&
                    allVerified;
                return new BackupProtectionAssessment(
                    group.Key,
                    first.DisplayName,
                    first.Classification,
                    copyCount,
                    media.Count,
                    hasOffsiteCopy,
                    allVerified,
                    verificationTimes.Length > 0
                        ? verificationTimes.Min()
                        : null,
                    locations,
                    isProtected);
            })
            .OrderBy(assessment => assessment.DisplayName, StringComparer.Ordinal)
            .ToArray();
    }
}
