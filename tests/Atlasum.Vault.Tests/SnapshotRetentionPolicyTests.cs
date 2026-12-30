using Atlasum.Vault;

namespace Atlasum.Vault.Tests;

public sealed class SnapshotRetentionPolicyTests
{
    [Fact]
    public void SelectRetained_ShouldBoundHistory()
    {
        const int retentionCount = 3;
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var snapshots = Enumerable.Range(0, 2 * 365 * 4)
            .Select(index => (
                Generation: (ulong)(index + 1),
                CreatedAtUtc: start.AddHours(index * 6)))
            .ToArray();
        var currentTime = snapshots[^1].CreatedAtUtc.AddMinutes(1);

        var retained = SnapshotRetentionPolicy.SelectRetained(
            snapshots,
            currentTime,
            retentionCount);

        Assert.True(retained.Count <= 59 + retentionCount);
        Assert.Contains(snapshots[^1].Generation, retained);
    }

    [Fact]
    public void SelectRetained_ShouldKeepNewestGenerationInUtcCalendarBuckets()
    {
        var currentTime = new DateTimeOffset(2026, 1, 8, 12, 30, 0, TimeSpan.Zero);
        (ulong Generation, DateTimeOffset CreatedAtUtc)[] snapshots =
        [
            (1, new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero)),
            (2, new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.Zero)),
            (3, new DateTimeOffset(2026, 1, 8, 12, 0, 0, TimeSpan.Zero)),
            (4, new DateTimeOffset(2026, 1, 8, 12, 15, 0, TimeSpan.Zero))
        ];

        var retained = SnapshotRetentionPolicy.SelectRetained(snapshots, currentTime, 1);

        Assert.Contains((ulong)2, retained);
        Assert.DoesNotContain((ulong)1, retained);
        Assert.Contains((ulong)4, retained);
        Assert.DoesNotContain((ulong)3, retained);
    }
}
