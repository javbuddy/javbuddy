using System.Globalization;
using Javbuddy.Services.Common;

namespace Javbuddy.Tests.Services.Common;

public class DateTimeTextTests
{
    // An hour either side of midnight, so one of them is another day in any other time zone.
    [Theory]
    [InlineData(0, 30)]
    [InlineData(12, 5)]
    [InlineData(23, 30)]
    public void LocalForms_UseTheServersTimeZone(int hour, int minute)
    {
        var local = new DateTime(2026, 12, 9, hour, minute, 45, DateTimeKind.Local);

        foreach (var stored in new[] { local, local.ToUniversalTime(), DateTime.SpecifyKind(local.ToUniversalTime(), DateTimeKind.Unspecified) })
        {
            Assert.Equal($"Dec 9 2026, {hour:00}:{minute:00}", DateTimeText.LocalDateAndTime(stored));
            Assert.Equal($"Dec 9 2026, {hour:00}:{minute:00}:45", DateTimeText.LocalDateAndTimeWithSeconds(stored));
            Assert.Equal("Dec 9 2026", DateTimeText.LocalDate(stored));
        }
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Unspecified)]
    public void Date_StaysTheDayItIs_WhateverTheCulture(DateTimeKind kind)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ja-JP");
        try
        {
            Assert.Equal("Jan 1 2026", DateTimeText.Date(new DateTime(2026, 1, 1, 0, 0, 0, kind)));
            Assert.Equal("Dec 31 2026", DateTimeText.Date(new DateTime(2026, 12, 31, 23, 59, 0, kind)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
