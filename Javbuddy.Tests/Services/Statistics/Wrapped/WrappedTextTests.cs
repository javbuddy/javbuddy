using Javbuddy.Services.Statistics.Wrapped;

namespace Javbuddy.Tests.Services.Statistics.Wrapped;

public class WrappedTextTests
{
    private static string Plain(string text) => text.Replace('\u00a0', ' ');

    [Theory]
    [InlineData(5, "1 min")]
    [InlineData(52 * 60, "52 min")]
    [InlineData(59.6 * 60, "1 h 00")]
    [InlineData(2 * 3600 + 5 * 60, "2 h 05")]
    public void Duration_IsInMinutesBelowAnHour(double seconds, string expected) => Assert.Equal(expected, Plain(WrappedText.Duration(seconds)));

    [Theory]
    [InlineData(0, "1", "minute")]
    [InlineData(59 * 60, "59", "minutes")]
    [InlineData(59.6 * 60, "1", "hour")]
    [InlineData(1234.4 * 3600, "1,234", "hours")]
    public void Total_NeverSaysSixtyMinutes(double seconds, string value, string unit) => Assert.Equal((value, unit), WrappedText.Total(seconds));

    [Theory]
    [InlineData(1, "1st")]
    [InlineData(2, "2nd")]
    [InlineData(3, "3rd")]
    [InlineData(4, "4th")]
    [InlineData(11, "11th")]
    [InlineData(12, "12th")]
    [InlineData(21, "21st")]
    [InlineData(113, "113th")]
    public void Rank_HasTheRightEnding(int rank, string expected) => Assert.Equal(expected, WrappedText.Rank(rank));

    [Theory]
    [InlineData(0, "around midnight")]
    [InlineData(1, "at 1 at night")]
    [InlineData(5, "at 5 in the morning")]
    [InlineData(12, "around noon")]
    [InlineData(13, "at 1 in the afternoon")]
    [InlineData(18, "at 6 in the evening")]
    public void Hour_ReadsAsATimeOfDay(int hour, string expected) => Assert.Equal(expected, WrappedText.Hour(hour));

    [Theory]
    [InlineData(0.2, "1 day")]
    [InlineData(59, "59 days")]
    [InlineData(61, "2 months")]
    [InlineData(730, "2 years")]
    public void Span_TakesTheUnitThatFits(double days, string expected) => Assert.Equal(expected, Plain(WrappedText.Span(TimeSpan.FromDays(days))));

    [Theory]
    [InlineData("2026-12-14", null)]
    [InlineData("2026-12-15", 2026)]
    [InlineData("2027-01-31", 2026)]
    [InlineData("2027-02-01", null)]
    public void TheRecap_IsDueFromMidDecemberThroughJanuary(string today, int? expected) =>
        Assert.Equal(expected, WrappedSeason.YearOn(DateTime.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Featured_IsTheOneThatIsDue_OrElseTheLatest()
    {
        var january = new DateTime(2027, 1, 5);

        Assert.Equal(2026, WrappedSeason.Featured([2027, 2026, 2025], january));
        Assert.Equal(2025, WrappedSeason.Featured([2025], january));
        Assert.Equal(2027, WrappedSeason.Featured([2027, 2026], new DateTime(2027, 6, 1)));
        Assert.Null(WrappedSeason.Featured([], january));
    }

    [Fact]
    public void Comparisons_AreThoseItIsEnoughForTwice()
    {
        Assert.Empty(WrappedComparisons.For(19 * 60));
        Assert.Equal([(WrappedComparison.Egg, 2)], WrappedComparisons.For(20 * 60));
        Assert.Contains((WrappedComparison.Shinkansen, 4), WrappedComparisons.For(10 * 3600));
        Assert.Equal(Enum.GetValues<WrappedComparison>().Length, WrappedComparisons.For(1000 * 3600).Count);
        Assert.All(Enum.GetValues<WrappedComparison>(), what => Assert.NotEmpty(WrappedComparisons.Text(what)));
    }
}
