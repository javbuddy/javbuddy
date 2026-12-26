namespace Javbuddy.Services.Statistics;

/// <summary>One month's count (and optionally a byte total). <paramref name="Month"/> is its first day.</summary>
public sealed record MonthStat(DateTime Month, int Count, long Bytes = 0)
{
    /// <summary>How many months the per-month statistics cover, the current one included.</summary>
    public const int Months = 12;

    /// <summary>The first of the months covered.</summary>
    public static DateTime Since(DateTime now) => new DateTime(now.Year, now.Month, 1).AddMonths(1 - Months);

    /// <summary>Every month covered, oldest first, with a zero for one that isn't in <paramref name="months"/>.</summary>
    public static IReadOnlyList<MonthStat> FillGaps(DateTime since, IEnumerable<MonthStat> months)
    {
        var byMonth = months.ToDictionary(m => m.Month);
        return [.. Enumerable.Range(0, Months)
            .Select(i => since.AddMonths(i))
            .Select(month => byMonth.GetValueOrDefault(month) ?? new MonthStat(month, 0))];
    }
}
