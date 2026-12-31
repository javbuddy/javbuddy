namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>When the recap is pointed out, and of which year.</summary>
public static class WrappedSeason
{
    /// <summary>The year whose recap is due: from 15 December on the current one, through January the one that ended. Null in
    /// the rest of the year.</summary>
    public static int? YearOn(DateTime today) => today switch
    {
        { Month: 12, Day: >= 15 } => today.Year,
        { Month: 1 } => today.Year - 1,
        _ => null,
    };

    /// <summary>The year to offer first: the one that is due if it has a recap, else the latest that does.</summary>
    /// <param name="years">Those with a recap, latest first.</param>
    /// <param name="today">In the server's time zone.</param>
    public static int? Featured(IReadOnlyList<int> years, DateTime today) =>
        YearOn(today) is { } due && years.Contains(due) ? due : years.Count > 0 ? years[0] : null;
}
