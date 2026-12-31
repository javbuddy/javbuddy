using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Components.Layout;

public class WrappedBadgeTests : InteractiveBunitContext
{
    private readonly ILibraryStatisticsService statistics = Substitute.For<ILibraryStatisticsService>();
    private readonly IWatchHistorySettingsService history = Substitute.For<IWatchHistorySettingsService>();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    public WrappedBadgeTests()
    {
        Services.AddSingleton(statistics);
        Services.AddSingleton(history);
        Services.AddSingleton<TimeProvider>(time);
        history.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([2026]);
    }

    private IRenderedComponent<WrappedBadge> Render(string? opened = null)
    {
        JSInterop.Setup<string?>("lsJsonCookie.get", "wrapped-opened").SetResult(opened);
        return Render<WrappedBadge>(p => p.Add(b => b.Linked, true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2025")]
    [InlineData("nonsense")]
    public void InSeason_ItLeadsToTheRecap_UntilThatWasOpened(string? opened) =>
        Assert.Equal("system/wrapped/2026", Render(opened).Find("a").GetAttribute("href"));

    [Fact]
    public void OnceOpened_ItIsGone() => Assert.Empty(Render("2026").Markup.Trim());

    [Fact]
    public void WithoutARecapOrAHistory_ThereIsNone()
    {
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([2025]);
        Assert.Empty(Render().Markup.Trim());

        history.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);
        statistics.GetWrappedYearsAsync(Arg.Any<CancellationToken>()).Returns([2026]);
        Assert.Empty(Render().Markup.Trim());
    }

    [Fact]
    public void OutOfSeason_ItAsksNothing()
    {
        time.SetUtcNow(new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Empty(Render().Markup.Trim());
        statistics.DidNotReceiveWithAnyArgs().GetWrappedYearsAsync(default);
    }
}
