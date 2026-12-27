using Javbuddy.Services.Playback;

namespace Javbuddy.Tests.Services.Playback;

public class WatchTimeFormatTests
{
    [Theory]
    [InlineData(0, "0 h")]
    [InlineData(1, "1 min")]
    [InlineData(150, "3 min")]
    [InlineData(3569, "59 min")]
    [InlineData(3570, "1 h")]
    [InlineData(5400, "1.5 h")]
    [InlineData(36000, "10 h")]
    [InlineData(4_500_000, "1,250 h")]
    public void Format_IsInMinutes_ThenHours(double seconds, string expected) =>
        Assert.Equal(expected, WatchTimeFormat.Format(seconds).Replace('\u00a0', ' '));
}
