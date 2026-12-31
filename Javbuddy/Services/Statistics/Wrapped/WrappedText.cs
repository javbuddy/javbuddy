using System.Globalization;

namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>How the numbers on the Wrapped cards are written. The spaces inside a value don't break.</summary>
public static class WrappedText
{
    /// <summary>"2 h 40" or "52 min".</summary>
    public static string Duration(double seconds)
    {
        var minutes = (int)Math.Round(seconds / 60);
        return minutes < 60 ? $"{Math.Max(1, minutes)}\u00a0min" : $"{minutes / 60}\u00a0h\u00a0{minutes % 60:00}";
    }

    /// <summary>"3 hours", or minutes below one.</summary>
    public static (string Value, string Unit) Total(double seconds) => seconds switch
    {
        < 3570 => Counted((int)Math.Max(1, Math.Round(seconds / 60)), "minute"),
        _ => Counted((int)Math.Round(seconds / 3600), "hour"),
    };

    private static (string, string) Counted(int count, string unit) => ($"{count:N0}", count == 1 ? unit : unit + "s");

    /// <summary>"1 play" or "3 plays".</summary>
    public static string Count(int count, string noun) => $"{count:N0}\u00a0{noun}{(count == 1 ? "" : "s")}";

    /// <summary>"6 May".</summary>
    public static string Day(DateTime day) => day.ToString("d MMM", CultureInfo.InvariantCulture).Replace(' ', '\u00a0');

    public static string Month(int month) => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month);

    public static string ShortMonth(int month) => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month);

    public static string Percent(double share) => $"{Math.Round(share * 100):0}%";

    /// <summary>"4th".</summary>
    public static string Rank(int rank) => rank + (rank % 100 is >= 11 and <= 13 ? "th" : (rank % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    /// <summary>"10 in the evening", to follow "Mostly at" or "Mostly around".</summary>
    public static string Hour(int hour) => hour switch
    {
        0 => "around midnight",
        < 5 => $"at {hour} at night",
        < 12 => $"at {hour} in the morning",
        12 => "around noon",
        < 18 => $"at {hour - 12} in the afternoon",
        _ => $"at {hour - 12} in the evening",
    };

    /// <summary>"5 days", "11 months" or "3 years".</summary>
    public static string Span(TimeSpan span) => span.TotalDays switch
    {
        < 60 => Count(Math.Max(1, (int)Math.Round(span.TotalDays)), "day"),
        < 700 => Count((int)Math.Round(span.TotalDays / 30.44), "month"),
        var days => Count((int)Math.Round(days / 365.25), "year"),
    };
}
