using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Statistics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class SystemStatisticsTests : BunitContext
{
    private const long Gb = 1024L * 1024 * 1024;

    private readonly ILibraryStatisticsService service = Substitute.For<ILibraryStatisticsService>();
    private readonly MovieFilterNavigationState filters = new(TimeProvider.System);

    public SystemStatisticsTests()
    {
        Services.AddSingleton(service);
        Services.AddSingleton(filters);
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(Overview);
        service.GetLibraryAsync(Arg.Any<CancellationToken>()).Returns(new LibraryTabStatistics([new StatRow("4K", 3)], [new StatRow("HEVC", 2)], [new MonthStat(new DateTime(2026, 12, 1), 5)]));
        service.GetStorageAsync(Arg.Any<CancellationToken>()).Returns(new StorageStatistics(
            [new StatRow("/library", 1, 100 * Gb)],
            new SceneRemovalSavings(10 * Gb, 40 * Gb, 2, 5, 3, [new StatRow("AAA-001", 1, 10 * Gb)], [new MonthStat(new DateTime(2026, 12, 1), 1, 10 * Gb)])));
        service.GetActorsAsync(Arg.Any<CancellationToken>()).Returns(new ActorStatistics([new StatRow("Sample Actor", 4)]));
        service.GetScenesAsync(Arg.Any<CancellationToken>()).Returns(new SceneStatistics([new TagStat("Long hair", "Hair › Long hair", 6)]));
    }

    private static readonly OverviewStatistics Overview = new(
        Movies: 7, MoviesGot: 5, MoviesMissing: 2, MoviesVr: 0, MoviesFavorite: 0, TotalBytes: 0, TotalRuntimeHours: 0,
        Actors: 0, ActorsFavorite: 0, Tags: 0, TagsNeedingReview: 0, Scenes: 0, Highlights: 0, Apexes: 0);

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<SystemStatistics> RenderAt(string address)
    {
        Navigation.NavigateTo(address);
        return Render<SystemStatistics>();
    }

    private static string OpenTab(IRenderedComponent<SystemStatistics> cut)
    {
        var tab = Assert.Single(cut.FindAll("[role=tab][aria-selected=true]"));
        var panel = Assert.Single(cut.FindAll("[role=tabpanel]:not([hidden])"));
        Assert.Equal(tab.Id, panel.GetAttribute("aria-labelledby"));
        Assert.Equal(panel.Id, tab.GetAttribute("aria-controls"));
        return tab.TextContent;
    }

    [Theory]
    [InlineData("/system/statistics", "Overview")]
    [InlineData("/system/statistics?view=storage", "Storage")]
    [InlineData("/system/statistics?view=nonsense", "Overview")]
    public void TheAddress_SaysWhichTabIsOpen(string address, string expected) => Assert.Equal(expected, OpenTab(RenderAt(address)));

    [Fact]
    public void ATab_LoadsWhenFirstOpened_AndOnlyThen()
    {
        var cut = RenderAt("/system/statistics");
        service.Received(1).GetOverviewAsync(Arg.Any<CancellationToken>());
        service.DidNotReceive().GetLibraryAsync(Arg.Any<CancellationToken>());

        cut.Find("#stats-tab-library").Click();

        Assert.Equal("Library", OpenTab(cut));
        Assert.EndsWith("/system/statistics?view=library", Navigation.Uri);
        cut.WaitForAssertion(() => Assert.Equal(["4K", "HEVC"], cut.FindAll(".bar-list-label").Select(l => l.TextContent)));
        Assert.Equal("Dec 2026: 5", cut.Find(".chart-hit").GetAttribute("data-tip"));

        cut.Find("#stats-tab-overview").Click();
        cut.Find("#stats-tab-library").Click();

        service.Received(1).GetOverviewAsync(Arg.Any<CancellationToken>());
        service.Received(1).GetLibraryAsync(Arg.Any<CancellationToken>());
        service.DidNotReceive().GetStorageAsync(Arg.Any<CancellationToken>());
        cut.Find("#stats-tab-overview").Click();
        Assert.EndsWith("/system/statistics", Navigation.Uri);
    }

    [Fact]
    public void Back_OpensTheTabInTheAddress()
    {
        var cut = RenderAt("/system/statistics?view=library");

        Navigation.NavigateTo("/system/statistics?view=storage");

        cut.WaitForAssertion(() => Assert.Equal("Storage", OpenTab(cut)));
        service.Received(1).GetStorageAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ArrowKeys_MoveTheFocus_WithoutOpeningATab()
    {
        var cut = RenderAt("/system/statistics");

        await cut.Find("#stats-tab-overview").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowLeft" });
        await cut.Find("#stats-tab-overview").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        JSInterop.VerifyFocusAsyncInvoke(calledTimes: 1);
        Assert.Equal("Overview", OpenTab(cut));
    }

    [Fact]
    public void UntilTheStatisticsResolve_TheTabsFrameStandsWithSlots_ThenRendersThem()
    {
        var tcs = new TaskCompletionSource<OverviewStatistics>();
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(tcs.Task);

        var cut = RenderAt("/system/statistics");

        Assert.Equal(8, cut.FindAll("[aria-busy] .stat-tile-value .skeleton").Count);
        Assert.Contains("Library size", cut.Markup);
        Assert.Equal("Status", cut.Find(".stat-card-title").TextContent);
        Assert.DoesNotContain("No data.", cut.Markup);

        tcs.SetResult(Overview);

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find(".stat-tile-value").TextContent.Trim()));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Empty(cut.FindAll("[aria-busy]"));
        Assert.Equal("Got 5, wanted 2", cut.Find(".stats-stack[role=img]").GetAttribute("aria-label"));
    }

    [Fact]
    public void Storage_ShowsWhatRemovingScenesSaves()
    {
        var cut = RenderAt("/system/statistics?view=storage");

        cut.WaitForAssertion(() => Assert.Equal(
            ["10 GB", "2", "5", "3\u00a0h", "5 GB", "+10%"],
            cut.FindAll(".stat-tile-value").Select(v => v.TextContent.Trim(' ', '\n', '\r'))));
        Assert.Contains("25%", cut.FindAll(".stat-tile-label")[4].TextContent);
        Assert.Equal(["10 GB", "1 movie · 100 GB"], cut.FindAll(".bar-list-value").Select(v => v.TextContent));
        Assert.Equal("/movies/AAA-001", cut.Find("a.bar-list-label").GetAttribute("href"));
    }

    [Fact]
    public void Actors_LinkToTheirPages()
    {
        var cut = RenderAt("/system/statistics?view=actors");

        cut.WaitForAssertion(() => Assert.Equal("/actors/Sample%20Actor", cut.Find("a.bar-list-label").GetAttribute("href")));
    }

    [Fact]
    public void ATag_OpensTheMoviesPageFilteredByItsOwnName()
    {
        var cut = RenderAt("/system/statistics?view=scenes");

        cut.WaitForElement("button.bar-list-label").Click();

        var id = Navigation.Uri.Split("?filter=")[1];
        Assert.Equal("Long hair", filters.PeekPendingFilter(id)?.Genre);
    }

    [Fact]
    public void ATabThatFailsToLoad_ShowsAnError_AndTheOthersStillWork()
    {
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));

        var cut = RenderAt("/system/statistics");
        cut.WaitForAssertion(() => Assert.Contains("Couldn't load the statistics", cut.Find("#stats-panel-overview [role=alert]").TextContent));

        cut.Find("#stats-tab-actors").Click();

        cut.WaitForAssertion(() => Assert.Equal("Sample Actor", cut.Find("#stats-panel-actors .bar-list-label").TextContent));
        Assert.Empty(cut.FindAll("#stats-panel-actors [role=alert]"));
    }
}
