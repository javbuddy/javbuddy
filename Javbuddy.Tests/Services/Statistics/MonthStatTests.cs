using System.Globalization;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Services.Statistics;

public sealed class MonthStatTests
{
    /// <summary>A time that comes twice is the first of the two, one that is skipped is when the clocks go forward.</summary>
    [Theory]
    // Back from 01:00 to 00:00, and forward from 00:00 to 01:00.
    [InlineData("Atlantic/Azores", "2026-10-25T00:00", "2026-10-25T00:00Z")]
    [InlineData("Atlantic/Azores", "2026-10-26T00:00", "2026-10-26T01:00Z")]
    [InlineData("Atlantic/Azores", "2026-03-29T00:00", "2026-03-29T01:00Z")]
    [InlineData("Atlantic/Azores", "2026-03-30T00:00", "2026-03-30T00:00Z")]
    [InlineData("America/Havana", "2026-11-01T00:00", "2026-11-01T04:00Z")]
    // Back at 03:00 and forward at 02:00: midnight is an ordinary one before it, and another offset applies the day after.
    [InlineData("Europe/Berlin", "2026-10-25T00:00", "2026-10-24T22:00Z")]
    [InlineData("Europe/Berlin", "2026-10-26T00:00", "2026-10-25T23:00Z")]
    [InlineData("Europe/Berlin", "2026-03-29T00:00", "2026-03-28T23:00Z")]
    [InlineData("Europe/Berlin", "2026-03-30T00:00", "2026-03-29T22:00Z")]
    [InlineData("UTC", "2026-10-25T00:00", "2026-10-25T00:00Z")]
    public void Utc_IsWhereTheDayBegins(string zoneId, string local, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var day = DateTime.Parse(local, CultureInfo.InvariantCulture);

        var utc = MonthStat.Utc(day, zone);

        Assert.Equal(DateTime.Parse(expected, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        // The moment is on that day by the server's clock, and the one before it isn't.
        Assert.Equal(day.Date, MonthStat.Local(utc, zone).Date);
        Assert.Equal(day.Date.AddDays(-1), MonthStat.Local(utc.AddTicks(-1), zone).Date);
    }
}
