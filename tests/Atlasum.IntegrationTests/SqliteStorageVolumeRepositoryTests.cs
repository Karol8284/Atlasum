using Atlasum.Core.Storage;
using Atlasum.Infrastructure.Persistence;

namespace Atlasum.IntegrationTests;

public sealed class SqliteStorageVolumeRepositoryTests
{
    [Fact]
    public void Register_reuses_identity_and_updates_last_seen()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "Atlasum.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var repository = new SqliteStorageVolumeRepository(
                Path.Combine(directory, "atlasum.db"));
            var identity = new StorageVolumeIdentity(
                "windows-volume:ABCDEF01",
                "ABCDEF01",
                1000,
                "Archive");

            var firstId = repository.Register(
                identity,
                DateTime.UnixEpoch);
            var secondId = repository.Register(
                identity with { TotalBytes = 2000 },
                DateTime.UnixEpoch.AddDays(1));

            Assert.Equal(firstId, secondId);
            var stored = Assert.Single(repository.List());
            Assert.Equal(firstId, stored.Id);
            Assert.Equal(identity.Identity, stored.Identity);
            Assert.Equal(identity.SerialNumber, stored.SerialNumber);
            Assert.Equal(2000, stored.TotalBytes);
            Assert.Equal(DateTime.UnixEpoch, stored.FirstSeenUtc);
            Assert.Equal(
                DateTime.UnixEpoch.AddDays(1),
                stored.LastSeenUtc);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
