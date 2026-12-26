using System.Globalization;
using Javbuddy.Services.Common;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Components.Pages.SystemStatisticsSections;

/// <summary>One bar of a <see cref="BarList"/>. Its label is a link with <paramref name="Href"/>, and a button with
/// <paramref name="OnOpen"/> (for a target whose address is only made on the click, such as a filtered Movies page), unless
/// its value is 0.
/// With <paramref name="Actor"/>, their photo stands in front of it.</summary>
public sealed record ChartRow(string Label, double Value, string Text, string? Href = null, Action? OnOpen = null, ActorStat? Actor = null)
{
    public static ChartRow Count(StatRow row) => new(row.Label, row.Count, row.Count.ToString("N0"));

    public static ChartRow Bytes(StatRow row) => new(row.Label, row.Bytes, ByteSizeFormatter.Format(row.Bytes));
}

/// <summary>One column of a <see cref="ColumnChart"/> or one point of a <see cref="LineChart"/>.
/// <paramref name="AxisLabel"/> is what stands under it: a column without one shows its label, a point nothing. A column
/// with <paramref name="OnOpen"/> can be clicked.</summary>
public sealed record ChartPoint(string Label, double Value, string Text, string? AxisLabel = null, Action? OnOpen = null)
{
    public static ChartPoint ForMonth(DateTime month, double value, string text) =>
        new(month.ToString("MMM yyyy", CultureInfo.InvariantCulture), value, text, month.ToString("MMM", CultureInfo.InvariantCulture));

    /// <summary>Columns that each open a range filter. When only one has a value, it opens nothing: its range covers all the
    /// filter offers, which the filter takes for no limit, so everything would be listed.</summary>
    public static List<ChartPoint> ForRanges(IEnumerable<ChartPoint> points)
    {
        var list = points.ToList();
        return list.Count(p => p.Value > 0) > 1 ? list : [.. list.Select(p => p with { OnOpen = null })];
    }
}

internal static class ChartFormat
{
    /// <summary><paramref name="value"/> as a CSS percentage of <paramref name="max"/>.</summary>
    public static string Percent(double value, double max) => Number(max == 0 ? 0 : value * 100 / max) + "%";

    public static string Number(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
