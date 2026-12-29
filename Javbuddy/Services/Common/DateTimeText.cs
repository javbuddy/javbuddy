using System.Globalization;

namespace Javbuddy.Services.Common;

/// <summary>How a date, or a date and time, is written on the pages. Not for a value that is sorted, compared with an input
/// or sent to a client: those are ISO 8601.</summary>
public static class DateTimeText
{
    private const string DateFormat = "MMM d yyyy";

    /// <summary>A stored time in the server's time zone: "Dec 9 2026, 08:05". One that is local already stays as it is.</summary>
    public static string LocalDateAndTime(DateTime value) =>
        value.ToLocalTime().ToString($"{DateFormat}, HH:mm", CultureInfo.InvariantCulture);

    /// <summary><see cref="LocalDateAndTime"/> with seconds, "Dec 9 2026, 08:05:30", for System &gt; Backups, where the time
    /// is what tells two backups apart.</summary>
    public static string LocalDateAndTimeWithSeconds(DateTime value) =>
        value.ToLocalTime().ToString($"{DateFormat}, HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The day of a stored time in the server's time zone: "Dec 9 2026".</summary>
    public static string LocalDate(DateTime value) => Date(value.ToLocalTime());

    /// <summary>A date as it is, in no time zone: "Dec 9 2026".</summary>
    public static string Date(DateTime value) => value.ToString(DateFormat, CultureInfo.InvariantCulture);
}
