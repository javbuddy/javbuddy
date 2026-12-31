using Bunit;
using Javbuddy.Components.Pages.WrappedSections;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.WrappedSections;

public class WrappedDayTests : InteractiveBunitContext
{
    private static readonly DateTime Day = new(2025, 5, 1);
    private readonly ILibraryStatisticsService statistics = Substitute.For<ILibraryStatisticsService>();
    private readonly ISceneMediaService sceneMedia = Substitute.For<ISceneMediaService>();
    private readonly List<DateTime?> picked = [];

    public WrappedDayTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        sceneMedia.ServesVariant(Arg.Any<string>()).Returns(true);
        Services.AddSingleton(statistics);
        Services.AddSingleton(sceneMedia);
        Services.AddSingleton(Substitute.For<IHighlightMediaService>());
        Services.AddSingleton(Substitute.For<IApexMediaService>());
        Services.AddSingleton(new SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), NullLogger<SceneMediaQueue>.Instance, TimeProvider.System, new DatabaseMaintenanceGate()));
    }

    private static WatchedMonthDetails Month(DateTime day, long? thumb)
    {
        var clip = new MonthClip(PlaybackKind.Scene, 7, 1, "AAA-001", "Beach", 60, thumb, thumb, true, 1, 90);
        return new WatchedMonthDetails(
            new DateTime(day.Year, day.Month, 1), false, false, 90, 0, 1, [], [clip],
            [new WatchedDay(day, 90, [new DayPlayback(day.AddHours(20), 90, PlaybackKind.Scene, "AAA-001", "Beach", false, clip)])]);
    }

    private IRenderedComponent<WrappedDay> Open(DateTime day, DateTime? next = null) => Render<WrappedDay>(p => p
        .Add(d => d.Day, day).Add(d => d.Seconds, 90).Add(d => d.Next, next)
        .Add(d => d.OnPick, EventCallback.Factory.Create<DateTime?>(this, picked.Add)));

    [Fact]
    public void AButtonPressedOnceMore_AtTheLastDay_DoesntCloseTheDay()
    {
        statistics.GetWatchedMonthAsync(default).ReturnsForAnyArgs(Month(Day, 1));
        var cut = Open(Day);

        cut.Find("[title='Next day']").Click();
        cut.Find("[title='Previous day']").Click();
        Assert.Empty(picked);

        cut.Render(p => p.Add(d => d.Next, Day.AddDays(2)));
        cut.Find("[title='Next day']").Click();
        Assert.Equal([Day.AddDays(2)], picked);
    }

    /// <summary>Nothing tells the day about a picture that was ready before the day was on screen.</summary>
    [Fact]
    public void APictureMadeWhileTheDayLoaded_IsShown()
    {
        statistics.GetWatchedMonthAsync(default).ReturnsForAnyArgs(Month(Day, null), Month(Day, 5));
        sceneMedia.GetFilePathAsync(default, default!).ReturnsForAnyArgs("/cache/7.webp");

        var cut = Open(Day);

        cut.WaitForAssertion(() => Assert.Equal("/scene-image/7/thumb?v=5", cut.Find(".wr-still img").GetAttribute("src")));
        Assert.Empty(cut.FindAll(".wr-still-waits"));
    }

    [Fact]
    public void AMonthDroppedForAnotherDay_IsReadAgain()
    {
        var other = Day.AddMonths(1);
        var slow = new TaskCompletionSource<WatchedMonthDetails>();
        statistics.GetWatchedMonthAsync(Day).Returns(Month(Day, 1));
        statistics.GetWatchedMonthAsync(other).Returns(slow.Task);
        statistics.GetWatchedMonthAsync(Day.AddDays(1)).Returns(Month(Day, 1));
        var cut = Open(Day);
        cut.Render(p => p.Add(d => d.Day, other));

        // Back before the other month is there; that month was read in place of an outdated one.
        cut.Render(p => p.Add(d => d.Day, Day));
        slow.SetResult(Month(other, 1));
        cut.Render(p => p.Add(d => d.Day, Day.AddDays(1)));

        cut.WaitForAssertion(() => statistics.Received(1).GetWatchedMonthAsync(Day.AddDays(1)));
    }
}
