using Atlasum.Infrastructure.Restic;

namespace Atlasum.Restic.Tests;

public sealed class ResticBackupConfigurationTests
{
    [Fact]
    public void Load_ShouldAcceptJobScheduleAndLogicalRepository()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                path,
                """
                {
                  "version": 1,
                  "executablePath": "restic",
                  "repositories": { "projects": "/synthetic/repository" },
                  "jobs": [{
                    "jobId": "11111111-2222-3333-4444-555555555555",
                    "repositoryId": "projects",
                    "sourcePath": "/synthetic/source",
                    "triggers": {
                      "runOnStartup": true,
                      "runOnShutdown": true,
                      "runOnNetworkConnection": true,
                      "runOnDeviceConnection": true,
                      "interval": "06:00:00",
                      "dailyLocalTimes": ["02:00"],
                      "allowedNetworkNames": ["Home"],
                      "allowedDeviceIds": ["nas-bluetooth"],
                      "allowMeteredNetwork": false
                    },
                    "exclusionPatterns": ["*.tmp"]
                  }]
                }
                """);

            var configuration = ResticBackupConfiguration.Load(path);

            var job = Assert.Single(configuration.Jobs);
            Assert.True(job.Triggers.RunOnStartup);
            Assert.True(job.Triggers.RunOnShutdown);
            Assert.Equal(
                TimeSpan.FromHours(6),
                job.Triggers.Interval);
            Assert.Equal(["Home"], job.Triggers.AllowedNetworkNames);
            Assert.Equal(["nas-bluetooth"], job.Triggers.AllowedDeviceIds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Load_ShouldRejectUnknownLogicalRepository()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                path,
                """
                {
                  "version": 1,
                  "repositories": { "projects": "/synthetic/repository" },
                  "jobs": [{
                    "jobId": "11111111-2222-3333-4444-555555555555",
                    "repositoryId": "photos",
                    "sourcePath": "/synthetic/source",
                    "triggers": {}
                  }]
                }
                """);

            var exception = Assert.Throws<InvalidDataException>(
                () => ResticBackupConfiguration.Load(path));
            Assert.Contains("unknown repository", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
