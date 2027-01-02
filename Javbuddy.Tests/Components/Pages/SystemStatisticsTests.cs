using AngleSharp.Dom;
using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class SystemStatisticsTests : BunitContext
{
    private const long Gb = 1024L * 1024 * 1024;

    private readonly ILibraryStatisticsService service = Substitute.For<ILibraryStatisticsService>();
    private readonly IWatchHistorySettingsService watchHistory = Substitute.For<IWatchHistorySettingsService>();
    private readonly FakeTimeProvider time = new();
    private readonly MovieFilterNavigationState filters = new(TimeProvider.System);

    public SystemStatisticsTests()
    {
        Services.AddSingleton(service);
        watchHistory.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(watchHistory);
        Services.AddSingleton<TimeProvider>(time);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(filters);
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(Overview);
        service.GetLibraryAsync(Arg.Any<CancellationToken>()).Returns(new LibraryTabStatistics(
            [new StatRow("4K", 3)], [new StatRow("HEVC", 2)], [new MonthStat(new DateTime(2026, 12, 1), 5)],
            LocalMovies: 5,
            new TopMakers([new StatRow("Studio North", 4)], [new StatRow("Label One", 3)], [], [new StatRow("Director A", 1)]),
            new ReleaseYears([.. Enumerable.Range(2009, 18).Select(y => new StatRow($"{y}", 1))], new ReleasedMovie(1, "OLD-001", new DateTime(2009, 3, 1)), new ReleasedMovie(2, "NEW-001", new DateTime(2026, 12, 1))),
            new ExtraVersions(1, 6 * Gb),
            [new StatRow("Subtitle file", 1), new StatRow("Inside the video", 0), new StatRow("None", 4)]));
        service.GetStorageAsync(Arg.Any<CancellationToken>()).Returns(new StorageStatistics(
            [new StatRow("/library", 1, 100 * Gb)],
            new SceneRemovalSavings(10 * Gb, 40 * Gb, 2, 5, 3, [new StatRow("AAA-001", 1, 10 * Gb)], [new MonthStat(new DateTime(2026, 12, 1), 1, 10 * Gb)]),
            new DeletionSavings(30 * Gb, 2, [new StatRow("GONE-001", 1, 25 * Gb)], [new MonthStat(new DateTime(2026, 12, 1), 2, 30 * Gb)]),
            new SpaceHogs([new StatRow("BIG-001", 1, 48 * Gb)], [new StatRow("HOUR-001", 1, 21 * Gb)]),
            new FileAverages([new FileAverage("4K", 18 * Gb, 24.04), new FileAverage("Unknown", Gb, null)], [new FileAverage("HEVC", 14 * Gb, 21)]),
            [new MonthStat(new DateTime(2026, 11, 1), 0), new MonthStat(new DateTime(2026, 12, 1), 2, 7 * Gb)],
            [new StatRow("Indexer A", 3)]));
        service.GetActorsAsync(Arg.Any<CancellationToken>()).Returns(new ActorStatistics(
            new TopActors(
                [.. Enumerable.Range(1, 5).Select(i => new ActorStat(i, $"Sample Actor{i}", i == 2 ? 77 : null, 60 - i * 10))],
                [new ActorStat(2, "Sample Actor2", 77, 131.2 * 3600)], [new ActorStat(1, "Sample Actor1", null, 910 * Gb)], [], [new ActorStat(3, "Sample Actor3", null, 9)]),
            [new RangeStat("20–24", 4, 20, 24), new RangeStat("25–29", 1, 25, 29)], [new RangeStat("150–154", 3, 150, 154), new RangeStat("155–159", 1, 155, 159)], [new CupSizeStat("H+", 2, ["H", "M"])],
            [new StatRow("One movie", 1), new StatRow("Two to four", 2), new StatRow("Five or more", 1)]));
        service.GetScenesAsync(Arg.Any<CancellationToken>()).Returns(Scenes);
        service.GetWatchedAsync(Arg.Any<CancellationToken>()).Returns(Watched);
    }

    private static readonly WatchedStatistics Watched = new(
        Seconds: 46800, ClipSeconds: 7200, Plays: 3, ClipPlays: 6, LocalMovies: 5, Watched: 2,
        new MostWatched([new WatchedMovie("WAT-001", 2, 1)], [new WatchedMovie("WAT-002", 5400, 2), new WatchedMovie("WAT-003", 20, MovieId: null)]),
        new MostPlayedClips([new PlayedClip(7, 1, "WAT-001", "Scene 2", 600, 3)], [new PlayedClip(8, 1, "WAT-001", "Best", 700, 2)], [new PlayedClip(9, 2, "WAT-002", "Apex", 715.5, 1)]),
        new MostWatchedActors([new ActorStat(2, "Sample Actor2", 77, 9000)], [new ActorStat(1, "Sample Actor1", null, 6)]),
        [new WatchedMonth(new DateTime(2026, 11, 1), 0, 0), new WatchedMonth(new DateTime(2026, 12, 1), 5400, 1800)],
        Since: new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc));

    private static readonly SceneStatistics Scenes = new(
        AverageSceneSeconds: 738, ScenesPerMovie: 5.29, AverageHighlightSeconds: 34.4, ApexesPerHour: 1.86,
        ApexPositions: [.. Enumerable.Range(1, 20)],
        new ApexMovies([new ApexMovie(1, "APX-001", 14)], [new ApexMovie(2, "APX-002", 7.14)]),
        new TopTags([new TagStat("Long hair", "Hair › Long hair", 6)], [new TagStat("Night", "Night", 5)], []),
        [new StatRow("Drama + Office", 88)]);

    private static readonly OverviewStatistics Overview = new(
        Movies: 7, MoviesGot: 5, MoviesMissing: 2, MoviesVr: 0, MoviesFavorite: 0, TotalBytes: 3 * Gb, TotalRuntimeHours: 0,
        Actors: 0, ActorsFavorite: 0, Tags: 0, TagsNeedingReview: 0, Scenes: 0, Highlights: 0, Apexes: 0,
        LocalMovies: 5, Growth: Growth(new DateTime(2024, 11, 1), 26), SceneCoverage: [new StatRow("Scenes", 1), new StatRow("None of them", 4)]);

    private static MonthStat[] Growth(DateTime first, int months) =>
        [.. Enumerable.Range(0, months).Select(i => new MonthStat(first.AddMonths(i), 5, i == months - 1 ? 3 * Gb : Gb / 2))];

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
        cut.WaitForAssertion(() => Assert.Equal(["Studio North", "4K", "HEVC", "Subtitle file", "Inside the video", "None"], cut.FindAll("#stats-panel-library .bar-list-label").Select(l => l.TextContent)));
        Assert.Equal("Dec 2026: 5", cut.Find("#stats-panel-library .chart-hit").GetAttribute("data-tip"));

        cut.Find("#stats-tab-overview").Click();
        cut.Find("#stats-tab-library").Click();

        service.Received(1).GetOverviewAsync(Arg.Any<CancellationToken>());
        service.Received(1).GetLibraryAsync(Arg.Any<CancellationToken>());
        service.DidNotReceive().GetStorageAsync(Arg.Any<CancellationToken>());
        cut.Find("#stats-tab-overview").Click();
        Assert.EndsWith("/system/statistics", Navigation.Uri);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewTab_ReplacesTheOldOneOnceItHasLoaded_OrTakesTooLong(bool slow)
    {
        var library = new TaskCompletionSource<LibraryTabStatistics>();
        var loaded = await service.GetLibraryAsync();
        service.GetLibraryAsync(Arg.Any<CancellationToken>()).Returns(library.Task);
        var cut = RenderAt("/system/statistics");
        string Shown() => Assert.Single(cut.FindAll("[role=tabpanel]:not([hidden])")).Id!;

        cut.Find("#stats-tab-library").Click();

        Assert.Equal("true", cut.Find("#stats-tab-library").GetAttribute("aria-selected"));
        Assert.Equal("stats-panel-overview", Shown());

        if (slow) time.Advance(TimeSpan.FromMilliseconds(300));
        else library.SetResult(loaded);

        cut.WaitForAssertion(() => Assert.Equal("stats-panel-library", Shown()));
        Assert.Equal(slow, cut.FindAll("#stats-panel-library .skeleton").Count > 0);
    }

    [Fact]
    public void ATabLeftWhileItLoads_DoesNotComeUpLater()
    {
        var library = new TaskCompletionSource<LibraryTabStatistics>();
        service.GetLibraryAsync(Arg.Any<CancellationToken>()).Returns(library.Task);
        var cut = RenderAt("/system/statistics");

        cut.Find("#stats-tab-library").Click();
        cut.Find("#stats-tab-storage").Click();
        time.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Equal("Storage", OpenTab(cut)));
        Assert.Equal("stats-panel-storage", Assert.Single(cut.FindAll("[role=tabpanel]:not([hidden])")).Id);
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
        Assert.Equal(["Library growth", "Status", "Scene coverage"], cut.FindAll(".stat-card-title").Select(t => t.TextContent));
        Assert.DoesNotContain("No data.", cut.Markup);

        tcs.SetResult(Overview);

        cut.WaitForAssertion(() => Assert.Equal("7", cut.Find(".stat-tile-value").TextContent.Trim()));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Empty(cut.FindAll("[aria-busy]"));
        Assert.Equal("Got 5, wanted 2", cut.Find(".stats-stack[role=img]").GetAttribute("aria-label"));
    }

    [Fact]
    public void Growth_IsInTheLibrarysOwnUnit_AndSwitchesToMovies()
    {
        var cut = RenderAt("/system/statistics");

        cut.WaitForAssertion(() => Assert.Equal(["4 GB", "2 GB", "0"], cut.FindAll(".line-chart-scale span").Select(s => s.TextContent)));
        Assert.Equal("Nov 2024: 512 MB", cut.Find(".chart-hit").GetAttribute("data-tip"));

        cut.FindAll(".option-switch button")[1].Click();

        // A scale to 6, for 5 movies.
        Assert.Equal(["6", "3", "0"], cut.FindAll(".line-chart-scale span").Select(s => s.TextContent));
        Assert.Equal("Dec 2026: 5", cut.FindAll(".chart-hit")[^1].GetAttribute("data-tip"));
    }

    [Theory]
    [InlineData(2026, 12, 1, "Now")]
    [InlineData(2026, 11, 2, "2026,Now")]
    [InlineData(2024, 11, 26, "2025,2026,Now")] // 2024 would stand too close to 2025
    [InlineData(2024, 3, 23, "2024,2025,Now")] // up to January 2026
    [InlineData(2017, 1, 120, "2018,2020,2022,2024,Now")] // every other one
    public void Growth_LabelsTheYears(int year, int month, int months, string expected)
    {
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).Returns(Overview with { Growth = Growth(new DateTime(year, month, 1), months) });

        var cut = RenderAt("/system/statistics");

        cut.WaitForAssertion(() => Assert.Equal(expected.Split(','), cut.FindAll(".line-chart-axis span").Select(s => s.TextContent)));
    }

    private MovieFilterNavigationTarget? OpenedFilter => filters.PeekPendingFilter(Navigation.Uri.Split("?filter=")[^1]);

    [Fact]
    public void Overview_SceneCoverageOpensItsMovies()
    {
        var cut = RenderAt("/system/statistics");
        cut.WaitForElement("button.bar-list-label");

        cut.FindAll("button.bar-list-label")[0].Click();
        Assert.Equal(new(Status: MovieStatus.Got, Counts: new() { Scenes = new(Min: 1) }), OpenedFilter);
        cut.FindAll("button.bar-list-label")[1].Click();
        Assert.Equal(new(Status: MovieStatus.Got, Counts: new() { Scenes = new(Max: 0), Highlights = new(Max: 0), Apexes = new(Max: 0) }), OpenedFilter);
    }

    [Fact]
    public void ALinkToAnotherPage_LeavesTheTabOpen()
    {
        var cut = RenderAt("/system/statistics?view=actors");
        cut.WaitForElement("button.chart-hit").Click();

        Assert.DoesNotContain("statistics", Navigation.Uri);
        cut.Render();
        Assert.Equal("Actors", OpenTab(cut));
    }

    [Fact]
    public void Library_EachBarOpensItsMovies()
    {
        var cut = RenderAt("/system/statistics?view=library");
        cut.WaitForElement("button.bar-list-label");
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);
        MovieFilterNavigationTarget? Open(string title, string selector = "button.bar-list-label")
        {
            Card(title).QuerySelector(selector)!.Click();
            return OpenedFilter;
        }
        void Switch(int option) => Card("Top makers").QuerySelectorAll(".option-switch button")[option].Click();

        Assert.Equal(new(Studio: "Studio North"), Open("Top makers"));
        Switch(1);
        Assert.Equal(new(Label: "Label One"), Open("Top makers"));
        Switch(2);
        Assert.Contains("No data.", Card("Top makers").TextContent);
        Switch(3);
        Assert.Equal(new(Director: "Director A"), Open("Top makers"));
        Assert.Equal(new(Resolution: MovieResolutionFilterOption.FourK), Open("Resolution"));
        Assert.Equal(new(Codec: "HEVC"), Open("Video codec"));
        Assert.Equal(new(Feature: MovieFeatureFilterOption.HasSubtitles), Open("Subtitles"));
        Assert.Single(Card("Subtitles").QuerySelectorAll("button"));
        Assert.Equal(new(ReleaseYear: 2009), Open("Release year", "button.chart-hit"));
        Assert.Empty(Card("Added per month").QuerySelectorAll("button"));
    }

    [Fact]
    public void Storage_RootsAndAveragesOpenTheirMovies_ButNotTheUnknownOnes()
    {
        var cut = RenderAt("/system/statistics?view=storage");
        cut.WaitForElement(".bar-list-label");
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);

        Assert.Equal("Unknown", Card("Average file size").QuerySelector("span.bar-list-label")!.TextContent);
        Card("Average file size").QuerySelector("button.bar-list-label")!.Click();
        Assert.Equal(new(Resolution: MovieResolutionFilterOption.FourK), OpenedFilter);
        Card("By library root").QuerySelector("button.bar-list-label")!.Click();
        Assert.Equal(new(Library: "/library"), OpenedFilter);
    }

    [Fact]
    public void Actors_AgesOpenTheMovies_HeightsAndCupSizesTheActors()
    {
        var cut = RenderAt("/system/statistics?view=actors");
        void Open(int column) => cut.FindAll("button.chart-hit")[column].Click();
        cut.WaitForElement("button.chart-hit");

        Open(0);
        Assert.Equal(new(ActorAge: new(20, 24)), OpenedFilter);
        Open(2);
        Assert.EndsWith("/actors?heightMin=150&heightMax=154", Navigation.Uri);
        Open(4);
        Assert.EndsWith("/actors?cup=H&cup=M", Navigation.Uri);
    }

    [Fact]
    public void Library_NamesTheOldestAndNewestMovie_AndTheExtraVersions()
    {
        var cut = RenderAt("/system/statistics?view=library");

        cut.WaitForAssertion(() => Assert.Equal("Oldest: OLD-001 (March 2009). Newest: NEW-001 (December 2026).", cut.Find(".stats-years-ends").TextContent.Trim()));
        Assert.Equal(["/movies/OLD-001", "/movies/NEW-001"], cut.FindAll(".stats-years-ends a").Select(a => a.GetAttribute("href")));
        Assert.Equal(["2009", "2012", "2015", "2018", "2021", "2024"], cut.FindAll(".column-chart-axis span").Select(s => s.TextContent).Where(t => t.StartsWith("20")));
        Assert.Equal(["1", "6 GB"], cut.FindAll(".stats-versions-value").Select(v => v.TextContent.Trim()));
    }

    [Fact]
    public void Storage_ShowsWhatRemovingScenesSaves()
    {
        var cut = RenderAt("/system/statistics?view=storage");

        cut.WaitForAssertion(() => Assert.Equal(
            ["10 GB", "2", "5", "3\u00a0h", "5 GB", "+10%", "30 GB"],
            cut.FindAll(".stat-tile-value").Select(v => v.TextContent.Trim(' ', '\n', '\r'))));
        Assert.Contains("25%", cut.FindAll(".stat-tile-label")[4].TextContent);
        Assert.Equal("Freed by deleting 2 movies", cut.FindAll(".stat-tile-label")[6].TextContent.Trim());
        Assert.Equal(["10 GB", "48 GB", "18 GB", "1 GB", "24 Mbps", "1 movie · 100 GB", "3"], cut.FindAll(".bar-list-value").Select(v => v.TextContent));
        Assert.Equal("/movies/AAA-001", cut.Find("a.bar-list-label").GetAttribute("href"));
    }

    [Fact]
    public void Storage_ShowsWhatDeletingMoviesFreed_WithoutLinks()
    {
        var cut = RenderAt("/system/statistics?view=storage");
        cut.WaitForElement(".bar-list-label");
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);

        Assert.Equal("Dec 2026\nRemoving scenes: 10 GB\nDeleting movies: 30 GB", Card("Space freed per month").QuerySelector(".chart-hit")!.GetAttribute("data-tip"));
        Card("Biggest savings").QuerySelectorAll(".option-switch button")[1].Click();

        Assert.Equal("GONE-001", Card("Biggest savings").QuerySelector("span.bar-list-label")!.TextContent);
        Assert.Null(Card("Biggest savings").QuerySelector("a"));
    }

    [Fact]
    public void Storage_SwitchesTheHogsAndTheAverages_EachOnItsOwn()
    {
        var cut = RenderAt("/system/statistics?view=storage");
        cut.WaitForElement(".bar-list-label");
        void Switch(string card, int option) => Card(card).QuerySelectorAll(".option-switch button")[option].Click();
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);
        string Bars(string title) => string.Join(",", Card(title).QuerySelectorAll(".bar-list-row").Select(r => $"{r.QuerySelector(".bar-list-label")!.TextContent} {r.QuerySelector(".bar-list-value")!.TextContent}"));

        Assert.Equal("/movies/BIG-001", Card("Space hogs").QuerySelector("a")!.GetAttribute("href"));
        Switch("Space hogs", 1);
        Switch("Average file size", 1);

        Assert.Equal("HOUR-001 21 GB/h", Bars("Space hogs"));
        Assert.Equal("/movies/HOUR-001", Card("Space hogs").QuerySelector("a")!.GetAttribute("href"));
        Assert.Equal("HEVC 14 GB", Bars("Average file size"));
        // A group without any known bitrate has no bar.
        Assert.Equal("4K 24 Mbps", Bars("Average bitrate"));
        Assert.Equal(["Nov 2026: 0 B", "Dec 2026: 7 GB"], Card("Grabbed per month").QuerySelectorAll(".chart-hit").Select(h => h.GetAttribute("data-tip")));
    }

    [Fact]
    public void Actors_TheTopThreeStandAboveTheRest_WhichCompareWithTheFirst()
    {
        var cut = RenderAt("/system/statistics?view=actors");
        var places = cut.WaitForElements(".actor-podium-place", 3);

        Assert.Equal(["50", "40", "30"], places.Select(p => p.QuerySelector(".actor-podium-value")!.TextContent));
        Assert.Equal("/actors/Sample%20Actor1", places[0].QuerySelector("a")!.GetAttribute("href"));
        // Only the second one has a photo.
        Assert.Equal(["SA", "", "SA"], places.Select(p => p.QuerySelector(".stat-avatar")!.TextContent.Trim()));
        Assert.Equal("/actor-image/2/thumb?v=77", Assert.Single(cut.FindAll(".stat-avatar img")).GetAttribute("src"));

        var rows = cut.FindAll(".stat-card-wide .bar-list-row");
        Assert.Equal(["/actors/Sample%20Actor4", "/actors/Sample%20Actor5"], rows.Select(r => r.QuerySelector("a")!.GetAttribute("href")));
        Assert.Equal(["20", "10"], rows.Select(r => r.QuerySelector(".bar-list-value")!.TextContent));
        Assert.Equal(["width:40%", "width:20%"], rows.Select(r => r.QuerySelector(".bar-list-fill")!.GetAttribute("style")));
        Assert.All(rows, r => Assert.NotNull(r.QuerySelector(".stat-avatar")));
    }

    [Theory]
    [InlineData(1, "Sample Actor2", "131\u00a0h")]
    [InlineData(2, "Sample Actor1", "910 GB")]
    [InlineData(4, "Sample Actor3", "9")]
    public void Actors_SwitchWhatTheyAreRankedBy(int option, string name, string value)
    {
        var cut = RenderAt("/system/statistics?view=actors");
        cut.WaitForElement(".actor-podium-place a");

        cut.FindAll(".option-switch button")[option].Click();

        var place = Assert.Single(cut.FindAll(".actor-podium-place"));
        Assert.EndsWith(name, place.QuerySelector("a")!.TextContent.Trim());
        Assert.Equal(value, place.QuerySelector(".actor-podium-value")!.TextContent);
        Assert.Empty(cut.FindAll(".stat-card-wide .bar-list, .bar-list-empty"));
    }

    [Fact]
    public void Actors_WithoutAnyOfTheValue_SayNoData()
    {
        var cut = RenderAt("/system/statistics?view=actors");
        cut.WaitForElement(".actor-podium-place a");

        cut.FindAll(".option-switch button")[3].Click();

        Assert.Empty(cut.FindAll(".actor-podium"));
        Assert.Contains("No data.", cut.Find(".stat-card-wide").TextContent);
    }

    [Fact]
    public void Actors_ShowTheirAgesHeightsCupSizesAndMovieCounts()
    {
        var cut = RenderAt("/system/statistics?view=actors");

        cut.WaitForAssertion(() => Assert.Equal(["20–24: 4", "25–29: 1", "150–154: 3", "155–159: 1", "H+: 2"], cut.FindAll(".chart-hit").Select(h => h.GetAttribute("data-tip"))));
        Assert.Equal(["1 · 25%", "2 · 50%", "1 · 25%"], cut.FindAll(".stat-card")[^1].QuerySelectorAll(".bar-list-value").Select(v => v.TextContent));
    }

    [Fact]
    public void Actors_WhileLoading_LeaveRoomForTen()
    {
        service.GetActorsAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<ActorStatistics>().Task);

        var cut = RenderAt("/system/statistics?view=actors");

        Assert.Equal(3, cut.FindAll(".actor-podium-place .skeleton-circle").Count);
        Assert.Equal(7, cut.FindAll(".actor-ranking-slot .skeleton").Count);
        Assert.DoesNotContain("No data.", cut.Markup);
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
    public void Scenes_ShowTheirAverages_AndWhereApexesFall()
    {
        var cut = RenderAt("/system/statistics?view=scenes");

        cut.WaitForAssertion(() => Assert.Equal(["12.3\u00a0min", "5.3", "34\u00a0s", "1.9"], cut.FindAll(".stat-tile-value").Select(v => v.TextContent.Trim(' ', '\n', '\r'))));
        var tips = cut.FindAll(".chart-hit").Select(h => h.GetAttribute("data-tip")).ToList();
        Assert.Equal(20, tips.Count);
        Assert.Equal(("0–5%: 1", "95–100%: 20"), (tips[0], tips[^1]));
        Assert.Equal(["0%", "20%", "40%", "60%", "80%"], cut.FindAll(".column-chart-axis span").Select(l => l.TextContent).Where(l => l != ""));
        Assert.Contains("Drama + Office", cut.FindAll("span.bar-list-label").Select(l => l.TextContent));
    }

    [Fact]
    public void Scenes_WithoutAny_HaveNoAverages()
    {
        service.GetScenesAsync(Arg.Any<CancellationToken>()).Returns(new SceneStatistics(null, null, null, null, new int[20], new ApexMovies([], []), new TopTags([], [], []), []));

        var cut = RenderAt("/system/statistics?view=scenes");

        cut.WaitForAssertion(() => Assert.Equal(["—", "—", "—", "—"], cut.FindAll(".stat-tile-value").Select(v => v.TextContent.Trim())));
        Assert.Empty(cut.FindAll(".chart-hit, .bar-list"));
    }

    [Fact]
    public void Scenes_SwitchTheApexMoviesAndTheTags_OnlyMovieTagsOpenAPage()
    {
        var cut = RenderAt("/system/statistics?view=scenes");
        cut.WaitForElement(".bar-list-label");
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);
        string Row(string title) => $"{Card(title).QuerySelector(".bar-list-label")!.TextContent} {Card(title).QuerySelector(".bar-list-value")!.TextContent}";
        void Switch(string title, int option) => Card(title).QuerySelectorAll(".option-switch button")[option].Click();

        Assert.Equal("APX-001 14", Row("Movies with the most apexes"));
        Switch("Movies with the most apexes", 1);
        Assert.Equal("APX-002 7.1/h", Row("Movies with the most apexes"));
        Assert.Equal("/movies/APX-002", Card("Movies with the most apexes").QuerySelector("a")!.GetAttribute("href"));

        Assert.Equal("Hair › Long hair 6", Row("Top tags"));
        Switch("Top tags", 1);
        Assert.Equal("Night 5", Row("Top tags"));
        Assert.NotNull(Card("Top tags").QuerySelector("span.bar-list-label"));
        Switch("Top tags", 2);
        Assert.Contains("No data.", Card("Top tags").TextContent);
    }

    [Fact]
    public void Watched_ShowsTheHistory_AndNeverWatchedOpensThoseMovies()
    {
        var cut = RenderAt("/system/statistics?view=watched");
        cut.WaitForElement(".bar-list-label");
        IElement Card(string title) => cut.FindAll(".stat-card").Single(c => c.QuerySelector(".stat-card-title")!.TextContent == title);

        Assert.Equal(["13\u00a0h", "2\u00a0h", "3", "6", "2", "3"], cut.FindAll(".stat-tile-value").Select(v => v.TextContent.Trim()));
        Assert.Contains("Recorded since Nov 15 2026.", Card("Watch history").TextContent);
        Assert.Empty(Card("Watch history").QuerySelectorAll("button"));
        Assert.Equal("/movies/WAT-001", Card("Most played movies").QuerySelector("a")!.GetAttribute("href"));
        Card("Most played movies").QuerySelectorAll(".option-switch button")[1].Click();
        Assert.Equal(["1.5\u00a0h", "1\u00a0min"], Card("Most played movies").QuerySelectorAll(".bar-list-value").Select(v => v.TextContent));

        Assert.Equal(["WAT-002", "WAT-003 (deleted)"], Card("Most played movies").QuerySelectorAll(".bar-list-label").Select(l => l.TextContent));
        Assert.Single(Card("Most played movies").QuerySelectorAll("a"));

        string TopActor() => $"{Card("Most watched actors").QuerySelector(".actor-podium-name")!.TextContent.Trim()} {Card("Most watched actors").QuerySelector(".actor-podium-value")!.TextContent}";
        Assert.Equal("Sample Actor2 2.5\u00a0h", TopActor());
        Card("Most watched actors").QuerySelectorAll(".option-switch button")[1].Click();
        Assert.EndsWith("Sample Actor1 6", TopActor());

        Assert.Contains("Movies: 1\u00a0h\nClips: 30\u00a0min", System.Net.WebUtility.HtmlDecode(Card("Watched per month").InnerHtml));
        var clips = new List<(string, string)>();
        foreach (var kind in new[] { 0, 1, 2 })
        {
            Card("Most played clips").QuerySelectorAll(".option-switch button")[kind].Click();
            var link = Card("Most played clips").QuerySelector("a")!;
            clips.Add((link.TextContent.Trim(), link.GetAttribute("href")!));
        }
        Assert.Equal([("WAT-001 · Scene 2", "/movies/WAT-001?scene=7"), ("WAT-001 · Best", "/movies/WAT-001?highlight=8"), ("WAT-002 · Apex", "/movies/WAT-002?t=715.5")], clips);

        Assert.Single(Card("Watched or not").QuerySelectorAll("button")).Click();
        Assert.Equal(new(Status: MovieStatus.Got, Feature: MovieFeatureFilterOption.NeverWatched), OpenedFilter);
    }

    [Fact]
    public void Watched_AMonthOpensWhatWasWatchedInIt_AndMovesOn()
    {
        var scene = new MonthClip(PlaybackKind.Scene, 7, 1, "WAT-001", "Scene 2", 600, 5, null, true, 2, 72);
        WatchedMonthDetails December(params WatchedDay[] days) => new(
            new DateTime(2026, 12, 1), true, false, 5400, 1, 2,
            [new MonthMovie("WAT-001", "WAT-001 A title", false, 1, 5400), new MonthMovie("GONE-001", null, true, 0, 20)], [scene], days);
        service.GetWatchedMonthAsync(new DateTime(2026, 12, 1), Arg.Any<CancellationToken>()).Returns(December(
            new WatchedDay(new DateTime(2026, 12, 5), 92,
            [
                new DayPlayback(new DateTime(2026, 12, 5, 21, 4, 0), 72, PlaybackKind.Scene, "WAT-001", "A title", false, scene),
                new DayPlayback(new DateTime(2026, 12, 5, 20, 0, 0), 20, PlaybackKind.Highlight, "GONE-001", null, true, null),
            ])));
        service.GetWatchedMonthAsync(new DateTime(2026, 11, 1), Arg.Any<CancellationToken>()).Returns(
            new WatchedMonthDetails(new DateTime(2026, 11, 1), false, true, 0, 0, 0, [], [], []));
        var cut = RenderAt("/system/statistics?view=watched");
        cut.WaitForElement(".bar-list-label");
        string[] Rows() => [.. cut.FindAll(".watched-month-row").Select(r => string.Join(" ", r.GetDescendants().OfType<IText>()
            .Select(t => t.Data.Replace('\u00a0', ' ').Trim()).Where(t => t.Length > 0)))];
        void Click(string label) => cut.FindAll(".modal-shell-panel button").Single(b => b.TextContent.Trim() == label).Click();

        // Only December was watched at all.
        cut.Find("[aria-label^='Watched per month'] button, button[aria-label^='Dec 2026']").Click();

        cut.WaitForAssertion(() => Assert.Equal("December 2026", cut.Find(".modal-shell-title").TextContent));
        Assert.Contains("1.5\u00a0h watched · 1 movie play · 2 clip plays", cut.Find(".watched-month-bar").TextContent);
        Assert.Equal(["WAT-001 A title 1.5 h 1 play", "GONE-001 (deleted) 1 min 0 plays"], Rows());
        Assert.Equal("/movies/WAT-001", Assert.Single(cut.FindAll(".watched-month-row a")).GetAttribute("href"));
        Click("Clips");
        Assert.Equal(["Scene 2 WAT-001 · Scene 1:12 2 plays"], Rows());
        Assert.Equal("/scene-image/7/thumb?v=5", cut.Find(".watched-month-row img").GetAttribute("src"));
        Click("Days");
        Assert.Equal("Sat 5 Dec · 2\u00a0min", cut.Find(".watched-month-day").TextContent);
        Assert.Equal(["21:04 WAT-001 · Scene 2 A title 1:12", "20:00 GONE-001 (deleted) · Highlight 0:20"], Rows());

        Assert.True(cut.Find("[aria-label='Next month']").HasAttribute("disabled"));
        cut.Find("[aria-label='Previous month']").Click();
        Assert.Equal("November 2026", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("Nothing was watched in this month.", cut.Markup);
        Assert.True(cut.Find("[aria-label='Previous month']").HasAttribute("disabled"));
        cut.Find(".modal-shell-close-btn").Click();
        Assert.Empty(cut.FindAll(".modal-shell-panel"));
    }

    [Fact]
    public void Watched_AMonthWithManyPlays_ShowsThemBitByBit()
    {
        var month = new DateTime(2026, 12, 1);
        WatchedDay Day(int day, int plays) => new(month.AddDays(day), plays, [.. Enumerable.Range(0, plays)
            .Select(i => new DayPlayback(month.AddDays(day).AddMinutes(i), 1, PlaybackKind.Movie, "WAT-001", null, false, null))]);
        service.GetWatchedMonthAsync(month, Arg.Any<CancellationToken>()).Returns(new WatchedMonthDetails(
            month, false, false, 230, 0, 0, [new MonthMovie("WAT-001", null, false, 0, 230)], [], [Day(4, 80), Day(3, 90), Day(2, 60)]));
        var cut = RenderAt("/system/statistics?view=watched");
        cut.WaitForElement(".bar-list-label");
        cut.Find("[aria-label^='Watched per month'] button, button[aria-label^='Dec 2026']").Click();
        cut.WaitForElement(".watched-month-row");
        Assert.Empty(cut.FindAll(".watched-month-more"));
        (int Days, int Rows) Shown() => (cut.FindAll(".watched-month-day").Count, cut.FindAll(".watched-month-row").Count);

        cut.FindAll(".modal-shell-panel button").Single(b => b.TextContent.Trim() == "Days").Click();

        Assert.Equal((2, 100), Shown());
        Assert.Equal("Show more (130 left)", cut.Find(".watched-month-more").TextContent);
        cut.Find(".watched-month-more").Click();
        cut.Find(".watched-month-more").Click();
        Assert.Equal((3, 230), Shown());
        Assert.Empty(cut.FindAll(".watched-month-more"));
    }

    [Fact]
    public void TheAddressChangingBeforeTheTabsAreKnown_OpensTheNewOne()
    {
        var enabled = new TaskCompletionSource<bool>();
        watchHistory.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(enabled.Task);
        var cut = RenderAt("/system/statistics");

        Services.GetRequiredService<NavigationManager>().NavigateTo("/system/statistics?view=watched");
        enabled.SetResult(true);

        cut.WaitForAssertion(() => Assert.Equal("Watched", cut.Find("[role=tab][aria-selected=true]").TextContent.Trim()));
    }

    [Fact]
    public void Watched_IsGoneWhileTheWatchHistoryIsOff()
    {
        watchHistory.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);

        var cut = RenderAt("/system/statistics?view=watched");

        Assert.Equal(["Overview", "Library", "Storage", "Actors", "Scenes"], cut.FindAll("[role=tab]").Select(t => t.TextContent.Trim()));
        Assert.Equal("Overview", cut.Find("[role=tab][aria-selected=true]").TextContent.Trim());
        service.DidNotReceive().GetWatchedAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ATabThatFailsToLoad_ShowsAnError_AndTheOthersStillWork()
    {
        service.GetOverviewAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));

        var cut = RenderAt("/system/statistics");
        cut.WaitForAssertion(() => Assert.Contains("Couldn't load the statistics", cut.Find("#stats-panel-overview [role=alert]").TextContent));

        cut.Find("#stats-tab-actors").Click();

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("#stats-panel-actors .actor-podium-place a").Count));
        Assert.Empty(cut.FindAll("#stats-panel-actors [role=alert]"));
    }
}
