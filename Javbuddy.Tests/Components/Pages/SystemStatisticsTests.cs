using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Services.Statistics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class SystemStatisticsTests : BunitContext
{
    private static LibraryStatistics Stats() => new(
        Movies: 7, MoviesGot: 5, MoviesMissing: 2, MoviesVr: 0, MoviesFavorite: 0, TotalBytes: 0, TotalRuntimeHours: 0,
        Actors: 0, ActorsFavorite: 0, Tags: 0, TagsNeedingReview: 0, Scenes: 0, Highlights: 0, Apexes: 0,
        [], [], [], [], [], [], SceneRemovalSavings.None);

    [Fact]
    public void UntilTheStatisticsResolve_ThePagesFrameStandsWithSlots_ThenRendersThem()
    {
        var tcs = new TaskCompletionSource<LibraryStatistics>();
        var service = Substitute.For<ILibraryStatisticsService>();
        service.GetAsync(Arg.Any<CancellationToken>()).Returns(tcs.Task);
        Services.AddSingleton(service);

        var cut = Render<SystemStatistics>();

        Assert.Equal(["Overview", "Movies", "Saved by removing scenes", "Actors & tags"], cut.FindAll(".stats-title").Select(t => t.TextContent));
        Assert.Equal(14, cut.FindAll(".stats-tiles[aria-busy] .stats-tile-value .skeleton").Count);
        Assert.Contains("Library size", cut.Markup);
        Assert.Equal(9, cut.FindAll(".stats-card").Count);
        Assert.DoesNotContain("No data.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        tcs.SetResult(Stats());

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find(".stats-tile-value").TextContent));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Empty(cut.FindAll("[aria-busy]"));
        Assert.Equal("Got 5, wanted 2", cut.Find(".stats-stack[role=img]").GetAttribute("aria-label"));
    }

    [Fact]
    public void ShowsWhatRemovingScenesSaves()
    {
        const long gb = 1024L * 1024 * 1024;
        var service = Substitute.For<ILibraryStatisticsService>();
        service.GetAsync(Arg.Any<CancellationToken>()).Returns(Stats() with
        {
            TotalBytes = 100 * gb,
            SceneRemovals = new SceneRemovalSavings(10 * gb, 40 * gb, 2, 5, 3, [new StatRow("AAA-001", 1, 10 * gb)], []),
        });
        Services.AddSingleton(service);

        var cut = Render<SystemStatistics>();

        cut.WaitForAssertion(() => Assert.Equal(
            ["10 GB", "2", "5", "3\u00a0h", "5 GB", "+10%"],
            cut.FindAll(".stats-tiles")[1].QuerySelectorAll(".stats-tile-value").Select(v => v.TextContent)));
        Assert.Contains("(25% of its size)", cut.Markup);
        Assert.Equal("10 GB", cut.Find(".bar-list-value").TextContent);
    }

    [Fact]
    public void ShowsAnErrorInsteadOfTheSpinner_WhenLoadingFails()
    {
        var service = Substitute.For<ILibraryStatisticsService>();
        service.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<LibraryStatistics>(new InvalidOperationException("boom")));
        Services.AddSingleton(service);

        var cut = Render<SystemStatistics>();

        cut.WaitForAssertion(() => Assert.Contains("Couldn't load the statistics", cut.Markup));
        Assert.DoesNotContain("loading", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }
}
