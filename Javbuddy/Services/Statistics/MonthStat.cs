namespace Javbuddy.Services.Statistics;

/// <summary>One month's count (and optionally a byte total). <paramref name="Month"/> is its first day, in the server's time
/// zone.</summary>
public sealed record MonthStat(DateTime Month, int Count, long Bytes = 0)
{
    /// <summary>How many months the per-month statistics cover, the current one included.</summary>
    public const int Months = 12;

    /// <summary>The first of the months covered.</summary>
    /// <param name="now">In the server's time zone, like the months.</param>
    public static DateTime Since(DateTime now) => MonthOf(now).AddMonths(1 - Months);

    /// <summary>The first day of the month <paramref name="day"/> is in.</summary>
    public static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);

    public static DateTime Local(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    /// <summary>The other way round: where a day or month that starts at <paramref name="local"/> begins. For a midnight that
    /// comes twice when the clocks go back, that is the first one; for one they skip, the moment they go forward. Not
    /// ConvertTimeToUtc, which takes the second and throws for a skipped one.</summary>
    public static DateTime Utc(DateTime local, TimeZoneInfo zone)
    {
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).UtcDateTime;
    }

    /// <summary>The months in <paramref name="zone"/> that something happened in, added up. SQL can't tell them on both
    /// providers, so this is for rows already read.</summary>
    public static IEnumerable<MonthStat> PerMonth<T>(IEnumerable<T> items, Func<T, DateTime> utc, Func<T, long> bytes, TimeZoneInfo zone) =>
        items.GroupBy(i => MonthOf(Local(utc(i), zone))).Select(g => new MonthStat(g.Key, g.Count(), g.Sum(bytes)));

    /// <summary>Every month covered, oldest first, with a zero for one that isn't in <paramref name="months"/>. One that is
    /// there but not covered is left out.</summary>
    public static IReadOnlyList<MonthStat> FillGaps(DateTime since, IEnumerable<MonthStat> months)
    {
        var byMonth = months.ToDictionary(m => m.Month);
        return [.. Enumerable.Range(0, Months)
            .Select(i => since.AddMonths(i))
            .Select(month => byMonth.GetValueOrDefault(month) ?? new MonthStat(month, 0))];
    }
}
