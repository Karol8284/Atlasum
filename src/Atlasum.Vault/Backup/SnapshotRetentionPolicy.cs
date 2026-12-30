using System.Globalization;

namespace Atlasum.Vault;

/// <summary>
/// Selects project backup generations retained by UTC calendar-period windows.
/// </summary>
public static class SnapshotRetentionPolicy
{
    public const int HourlyPeriodCount = 24;
    public const int DailyPeriodCount = 7;
    public const int WeeklyPeriodCount = 13;
    public const int MonthlyPeriodCount = 12;
    public const int YearlyPeriodCount = 3;

    /// <summary>
    /// Returns generations retained by the configured GFS-style UTC policy.
    /// </summary>
    public static IReadOnlySet<ulong> SelectRetained(
        IEnumerable<(ulong Generation, DateTimeOffset CreatedAtUtc)> snapshots,
        DateTimeOffset utcNow,
        int minimumRecentGenerations)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        if (minimumRecentGenerations is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumRecentGenerations));
        }

        var currentTime = utcNow.ToUniversalTime();
        var ordered = snapshots
            .Where(snapshot => snapshot.CreatedAtUtc.ToUniversalTime() <= currentTime)
            .OrderByDescending(snapshot => snapshot.CreatedAtUtc)
            .ThenByDescending(snapshot => snapshot.Generation)
            .ToArray();
        var retained = ordered
            .Take(minimumRecentGenerations)
            .Select(snapshot => snapshot.Generation)
            .ToHashSet();

        SelectLatestInPeriods(
            ordered,
            retained,
            currentTime,
            HourlyPeriodCount,
            GetHourStart,
            bucket => bucket.AddHours(-HourlyPeriodCount + 1));
        SelectLatestInPeriods(
            ordered,
            retained,
            currentTime,
            DailyPeriodCount,
            GetDayStart,
            bucket => bucket.AddDays(-DailyPeriodCount + 1));
        SelectLatestInPeriods(
            ordered,
            retained,
            currentTime,
            WeeklyPeriodCount,
            GetWeekStart,
            bucket => bucket.AddDays((-WeeklyPeriodCount + 1) * 7));
        SelectLatestInPeriods(
            ordered,
            retained,
            currentTime,
            MonthlyPeriodCount,
            GetMonthStart,
            bucket => bucket.AddMonths(-MonthlyPeriodCount + 1));
        SelectLatestInPeriods(
            ordered,
            retained,
            currentTime,
            YearlyPeriodCount,
            GetYearStart,
            bucket => bucket.AddYears(-YearlyPeriodCount + 1));

        return retained;
    }

    /// <summary>
    /// Selects retained generations from project snapshot records.
    /// </summary>
    public static IReadOnlySet<ulong> SelectRetained(
        IEnumerable<ProjectSnapshotGeneration> snapshots,
        DateTimeOffset utcNow,
        int minimumRecentGenerations)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        return SelectRetained(
            snapshots.Select(snapshot => (snapshot.Generation, snapshot.CreatedAtUtc)),
            utcNow,
            minimumRecentGenerations);
    }

    private static void SelectLatestInPeriods(
        IReadOnlyList<(ulong Generation, DateTimeOffset CreatedAtUtc)> ordered,
        HashSet<ulong> retained,
        DateTimeOffset currentTime,
        int maximumPeriodCount,
        Func<DateTimeOffset, DateTimeOffset> getPeriodStart,
        Func<DateTimeOffset, DateTimeOffset> getEarliestPeriod)
    {
        var currentPeriod = getPeriodStart(currentTime);
        var earliestPeriod = getEarliestPeriod(currentPeriod);
        var selectedPeriods = new HashSet<DateTimeOffset>(maximumPeriodCount);
        foreach (var snapshot in ordered)
        {
            var period = getPeriodStart(snapshot.CreatedAtUtc);
            if (period < earliestPeriod || period > currentPeriod || !selectedPeriods.Add(period))
            {
                continue;
            }

            retained.Add(snapshot.Generation);
            if (selectedPeriods.Count == maximumPeriodCount)
            {
                return;
            }
        }
    }

    private static DateTimeOffset GetHourStart(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }

    private static DateTimeOffset GetDayStart(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
    }

    private static DateTimeOffset GetWeekStart(DateTimeOffset value)
    {
        var dayStart = GetDayStart(value);
        var mondayOffset = ((int)CultureInfo.InvariantCulture.Calendar.GetDayOfWeek(
            dayStart.UtcDateTime) + 6) % 7;
        return dayStart.AddDays(-mondayOffset);
    }

    private static DateTimeOffset GetMonthStart(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private static DateTimeOffset GetYearStart(DateTimeOffset value) =>
        new(value.ToUniversalTime().Year, 1, 1, 0, 0, 0, TimeSpan.Zero);
}
