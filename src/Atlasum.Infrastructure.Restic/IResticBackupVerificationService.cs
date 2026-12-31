using Atlasum.Application.Backup;

namespace Atlasum.Infrastructure.Restic;

public interface IResticBackupVerificationService
{
    Task<BackupVerificationResult> VerifyLatestAsync(
        string repositoryId,
        string sourcePath,
        CancellationToken cancellationToken = default);
}
