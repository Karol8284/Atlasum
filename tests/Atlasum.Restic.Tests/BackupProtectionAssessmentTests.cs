using Atlasum.Application.Backup;

namespace Atlasum.Restic.Tests;

public sealed class BackupProtectionAssessmentTests
{
    [Fact]
    public void Assess_ShouldRequireThreeCopiesTwoMediaOffsiteAndVerification()
    {
        var setId = Guid.NewGuid();
        var localJobId = Guid.NewGuid();
        var offsiteJobId = Guid.NewGuid();
        BackupWorkerJobPolicy[] policies =
        [
            new(
                localJobId,
                "Dokumenty",
                "local",
                new BackupTriggerPolicy(),
                setId,
                BackupDataClassification.A,
                BackupStorageMedium.InternalDisk,
                BackupStorageMedium.RemovableDisk,
                false,
                "Dysk USB"),
            new(
                offsiteJobId,
                "Dokumenty",
                "offsite",
                new BackupTriggerPolicy(),
                setId,
                BackupDataClassification.A,
                BackupStorageMedium.InternalDisk,
                BackupStorageMedium.CloudEncrypted,
                true,
                "Kopia zaszyfrowana")
        ];
        BackupJobStatus[] statuses =
        [
            new(
                localJobId,
                BackupJobState.Complete,
                LastVerificationSucceeded: true,
                LastVerificationAtUtc: DateTimeOffset.UtcNow),
            new(
                offsiteJobId,
                BackupJobState.Complete,
                LastVerificationSucceeded: true,
                LastVerificationAtUtc: DateTimeOffset.UtcNow)
        ];

        var assessment = Assert.Single(
            BackupProtectionAssessmentService.Assess(policies, statuses));

        Assert.True(assessment.IsProtected);
        Assert.Equal(3, assessment.CopyCount);
        Assert.Equal(3, assessment.MediumCount);
        Assert.True(assessment.HasOffsiteCopy);
        Assert.True(assessment.AllCopiesVerified);
    }

    [Fact]
    public void Assess_ShouldRemainNotReady_WhenOneCopyHasFailedVerification()
    {
        var setId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        BackupWorkerJobPolicy[] policies =
        [
            new(first, "Projects", "usb", new(), setId, BackupDataClassification.B,
                BackupStorageMedium.InternalDisk, BackupStorageMedium.RemovableDisk),
            new(second, "Projects", "cloud", new(), setId, BackupDataClassification.B,
                BackupStorageMedium.InternalDisk, BackupStorageMedium.CloudEncrypted,
                true)
        ];
        BackupJobStatus[] statuses =
        [
            new(first, BackupJobState.Complete, LastVerificationSucceeded: true),
            new(second, BackupJobState.Failed, LastVerificationSucceeded: false)
        ];

        var assessment = Assert.Single(
            BackupProtectionAssessmentService.Assess(policies, statuses));

        Assert.False(assessment.IsProtected);
        Assert.False(assessment.AllCopiesVerified);
    }
}
