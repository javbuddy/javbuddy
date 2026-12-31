using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

public sealed class WantedReleaseSearchTaskTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Pause = WantedReleaseSearchTask.Pause;

    private readonly TestDbContextFactory factory = new();
    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();
    private readonly List<string> searched = [];

    public WantedReleaseSearchTaskTests()
    {
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(true);
        prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (call.Arg<string>().Length > 0) searched.Add(call.Arg<string>());
            return new ProwlarrSearchResult(true, [], null);
        });
    }

    public void Dispose() => factory.Dispose();

    private Task<string?> RunAsync(bool enabled = true, TimeProvider? time = null, bool all = false, params (string Name, string Value)[] settings)
    {
        time ??= new SkippingTimeProvider(Now, Pause);
        var options = TestServices.WantedReleaseOptionsCache(factory, enabled, settings);
        var wanted = TestServices.WantedReleaseService(factory, time, options: options);
        return new WantedReleaseSearchTask(factory, prowlarr, TestServices.ReleaseSearchService(prowlarr, wanted), wanted, options, time) { All = all }
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());
    }

    private void Add(string code, double? searchedDaysAgo = null, double? triedDaysAgo = null, DateTime? released = null, MovieStatus status = MovieStatus.Missing)
    {
        var movie = new Movie { Code = code, MetaReleaseDate = released, Status = status };
        factory.Add(movie);
        if (searchedDaysAgo is null && triedDaysAgo is null) return;
        factory.Add(new MovieReleaseCheck
        {
            MovieId = movie.Id,
            LastSearchedAt = searchedDaysAgo is { } s ? Now.UtcDateTime.AddDays(-s) : null,
            LastTriedAt = (triedDaysAgo ?? searchedDaysAgo) is { } t ? Now.UtcDateTime.AddDays(-t) : null,
            NothingFoundSince = searchedDaysAgo is { } n ? Now.UtcDateTime.AddDays(-n) : null,
        });
    }

    private async Task<MovieReleaseCheck?> CheckAsync(string code)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.MovieReleaseChecks.AsNoTracking().SingleOrDefaultAsync(c => c.Movie!.Code == code);
    }

    [Fact]
    public async Task Off_AsksProwlarrNothing()
    {
        Add("AAA-001");

        var summary = await RunAsync(enabled: false);

        Assert.StartsWith("the search for wanted movies is off", summary);
        Assert.Empty(prowlarr.ReceivedCalls());
    }

    [Fact]
    public async Task SearchesTheDueMovies_LongestNotTriedFirst()
    {
        Add("AAA-001", searchedDaysAgo: 2);
        Add("AAA-002", searchedDaysAgo: 5);
        Add("AAA-003");
        // Its search failed an hour ago, so it waits behind the others.
        Add("AAA-004", triedDaysAgo: 0.04);
        Add("DAY-001", searchedDaysAgo: 0.5);
        Add("FUT-001", released: Now.UtcDateTime.AddDays(3));
        Add("GOT-001", status: MovieStatus.Got);
        Add("DWN-001");
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = await db.Movies.SingleAsync(m => m.Code == "DWN-001");
            db.TorrentDownloads.Add(new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, Status = TorrentDownloadStatus.Queued });
            await db.SaveChangesAsync();
        }

        var summary = await RunAsync();

        Assert.Equal(["AAA-003", "AAA-002", "AAA-001", "AAA-004"], searched);
        Assert.Equal("searched 4, 0 newly available", summary);
        Assert.Equal(Now.UtcDateTime, (await CheckAsync("AAA-003"))!.LastSearchedAt);
    }

    [Fact]
    public async Task SearchesAtMostTenPerRun()
    {
        for (var i = 1; i <= 13; i++) Add($"AAA-{i:000}");

        await RunAsync();
        Assert.Equal(10, searched.Count);

        await RunAsync();
        Assert.Equal(13, searched.Distinct().Count());
        Assert.Equal(13, searched.Count);
    }

    [Fact]
    public async Task CountsWhatTheNewestListAndTheSearchesFound()
    {
        Add("AAA-001", searchedDaysAgo: 0.1);
        Add("AAA-002");
        prowlarr.SearchAsync("", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [new() { Title = "AAA-001", Seeders = 1 }], null));
        prowlarr.SearchAsync("AAA-002", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [new() { Title = "AAA-002", Seeders = 9 }], null));

        Assert.Equal("searched 1, 2 newly available", await RunAsync());

        Assert.Equal((1, true), ((await CheckAsync("AAA-001"))!.ReleaseCount, (await CheckAsync("AAA-001"))!.IsNew));
        Assert.Equal(9, (await CheckAsync("AAA-002"))!.BestSeeders);
    }

    [Fact]
    public async Task ProwlarrUnreachable_FailsBeforeAnySearch()
    {
        Add("AAA-001");
        prowlarr.SearchAsync("", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Could not reach Prowlarr"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync());

        Assert.Equal("Could not reach Prowlarr", failure.Message);
        Assert.Empty(searched);
        Assert.Null(await CheckAsync("AAA-001"));
    }

    [Fact]
    public async Task AFailedSearch_StopsTheRun_AndDoesNotCountAsNothingFound()
    {
        Add("AAA-001");
        Add("AAA-002");
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "timed out"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync());

        Assert.Contains("timed out", failure.Message);
        Assert.Empty(searched);
        var check = (await CheckAsync("AAA-001"))!;
        Assert.Equal((null, null, Now.UtcDateTime), (check.LastSearchedAt, check.NothingFoundSince, check.LastTriedAt));
    }

    [Fact]
    public async Task EveryIndexerSkipped_StopsTheRun_AndDoesNotCountAsNothingFound()
    {
        Add("AAA-001");
        Add("AAA-002");
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(false);

        var summary = await RunAsync();

        Assert.Contains("no indexer it can search", summary);
        Assert.Equal(["AAA-001"], searched);
        Assert.Null((await CheckAsync("AAA-001"))!.LastSearchedAt);
    }

    [Fact]
    public async Task AMovieNoLongerWanted_IsForgotten()
    {
        Add("GOT-001", searchedDaysAgo: 1, status: MovieStatus.Got);

        Assert.Equal("no wanted movies to search for", await RunAsync());

        Assert.Null(await CheckAsync("GOT-001"));
        Assert.Empty(prowlarr.ReceivedCalls());
    }

    [Fact]
    public async Task TurnedOffDuringARun_StopsBeforeTheNextSearch()
    {
        Add("AAA-001");
        Add("AAA-002");
        var time = new SkippingTimeProvider(Now, Pause);
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.GetOptionsAsync(Arg.Any<CancellationToken>()).Returns(_ => searched.Count == 0 ? WantedReleaseOptions.From(new ProwlarrSettings()) : null);

        var summary = await new WantedReleaseSearchTask(factory, prowlarr, TestServices.ReleaseSearchService(prowlarr, wanted), wanted, TestServices.WantedReleaseOptionsCache(factory), time)
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal("searched 1, 0 newly available; stopped because the search was turned off", summary);
        Assert.Equal(["AAA-001"], searched);
    }

    [Fact]
    public async Task AMovieGotDuringARun_IsNotSearched()
    {
        Add("AAA-001");
        Add("AAA-002");
        Add("AAA-003");
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code == "AAA-002").ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MovieStatus.Got));
            return new ProwlarrSearchResult(true, [], null);
        });

        Assert.Equal("searched 2, 0 newly available", await RunAsync());

        Assert.Equal(["AAA-003"], searched);
    }

    [Fact]
    public async Task WaitsBeforeEachSearch()
    {
        Add("AAA-001");
        var time = new SkippingTimeProvider(Now, Pause - TimeSpan.FromSeconds(1));

        var run = RunAsync(time: time);
        await Task.Delay(300);
        Assert.False(run.IsCompleted);
        Assert.Empty(searched);

        time.Advance(Pause);
        await run;
        Assert.Equal(["AAA-001"], searched);
    }

    [Fact]
    public void WhileOff_ItIsLookedAtDaily_NotHourly()
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        var task = new WantedReleaseSearchTask(factory, prowlarr, Substitute.For<IReleaseSearchService>(), wanted, TestServices.WantedReleaseOptionsCache(factory), TimeProvider.System);

        Assert.Equal(TimeSpan.FromHours(1), ScheduledTaskSchedule.IntervalAfter(task, new ScheduledTaskRun { Success = true, ResultSummary = "searched 1, 0 newly available" }));
        Assert.Equal(TimeSpan.FromDays(1), ScheduledTaskSchedule.IntervalAfter(task, new ScheduledTaskRun { Success = true, ResultSummary = ((IScheduledTask)task).OffSummary }));
    }

    [Fact]
    public async Task GetInterval_IsTheOneSet()
    {
        var options = TestServices.WantedReleaseOptionsCache(factory, settings: ("SearchIntervalHours", "6"));
        await options.GetAsync();

        Assert.Equal(TimeSpan.FromHours(6), new WantedReleaseSearchTask(
            factory, prowlarr, Substitute.For<IReleaseSearchService>(), Substitute.For<IWantedReleaseService>(), options, TimeProvider.System).GetInterval());
    }

    [Fact]
    public async Task FollowsTheSettings()
    {
        for (var i = 1; i <= 3; i++) Add($"AAA-{i:000}");
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new() { Title = "AAA-001", Seeders = 4, Indexer = "Alpha" }, new() { Title = "AAA-001", Seeders = 9, Indexer = "Beta" }], null));

        var summary = await RunAsync(settings: [("SearchesPerRun", "2"), ("MinimumSeeders", "5"), ("SearchIndexers", "Alpha, Gamma")]);

        Assert.Equal("searched 2, 0 newly available", summary);
        await prowlarr.Received(3).SearchAsync(Arg.Any<string>(), Arg.Is<IReadOnlyCollection<string>>(i => i.SequenceEqual(new[] { "Alpha", "Gamma" })), Arg.Any<CancellationToken>());
        Assert.Equal(0, (await CheckAsync("AAA-001"))!.ReleaseCount);
    }

    [Fact]
    public async Task NoChosenIndexerAvailable_StopsAfterTheNewest()
    {
        Add("AAA-001");
        prowlarr.SearchAsync("", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [], null) { AnyIndexerSearched = false });

        Assert.Contains("no indexer it can search", await RunAsync());

        Assert.Empty(searched);
        Assert.Null(await CheckAsync("AAA-001"));
    }

    [Fact]
    public async Task All_SearchesEveryReleasedMovieWithoutARelease_DueOrNot()
    {
        for (var i = 1; i <= 12; i++) Add($"AAA-{i:000}");
        // Not due for a month, but not searched today either.
        Add("OLD-001", searchedDaysAgo: 2);
        Add("DAY-001", searchedDaysAgo: 0.5);
        Add("FUT-001", released: Now.UtcDateTime.AddDays(3));
        Add("HAS-001", searchedDaysAgo: 30);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.MovieReleaseChecks.Where(c => c.Movie!.Code == "OLD-001").ExecuteUpdateAsync(s => s.SetProperty(c => c.NothingFoundSince, Now.UtcDateTime.AddDays(-200)));
            await db.MovieReleaseChecks.Where(c => c.Movie!.Code == "HAS-001").ExecuteUpdateAsync(s => s.SetProperty(c => c.ReleaseCount, 2));
        }

        Assert.Equal("searched 13, 0 newly available", await RunAsync(all: true));

        Assert.Equal([.. Enumerable.Range(1, 12).Select(i => $"AAA-{i:000}"), "OLD-001"], searched);
    }

    [Fact]
    public async Task All_DoesNotWaitBetweenSearches()
    {
        Add("AAA-001");
        Add("AAA-002");

        // Skips no wait, so one would never end.
        await RunAsync(time: new SkippingTimeProvider(Now, TimeSpan.Zero), all: true).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["AAA-001", "AAA-002"], searched);
    }

    [Fact]
    public async Task All_GoesOnAfterAFailedSearch_ButNotAfterThreeInARow()
    {
        for (var i = 1; i <= 7; i++) Add($"AAA-{i:000}");
        void Fail(string code) => prowlarr.SearchAsync(code, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "timed out"));
        Fail("AAA-001");
        Fail("AAA-002");

        Assert.Equal("searched 5, 2 failed, 0 newly available", await RunAsync(all: true));

        Fail("AAA-003");
        await using (var db = await factory.CreateDbContextAsync()) await db.MovieReleaseChecks.ExecuteDeleteAsync();
        searched.Clear();
        Assert.Contains("timed out", (await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(all: true))).Message);
        Assert.Empty(searched);
    }

    [Fact]
    public async Task All_KeepsReadingTheNewestReleases_AndSkipsWhatTheyHave()
    {
        Add("AAA-001");
        Add("AAA-002");
        var time = new SkippingTimeProvider(Now, Pause);
        var newest = 0;
        prowlarr.SearchAsync("", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(_ =>
            new ProwlarrSearchResult(true, ++newest == 1 ? [] : [new() { Title = "AAA-002", Seeders = 1 }], null));
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            searched.Add("AAA-001");
            time.Advance(TimeSpan.FromHours(1));
            return new ProwlarrSearchResult(true, [], null);
        });

        Assert.Equal("searched 1, 1 newly available", await RunAsync(time: time, all: true));

        Assert.Equal((2, "AAA-001"), (newest, Assert.Single(searched)));
    }

    [Fact]
    public async Task All_GoesOn_WhenProwlarrOnceCannotSayWhichIndexersItSearched()
    {
        Add("AAA-001");
        Add("AAA-002");
        prowlarr.HasSearchableIndexerAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(null, true);

        Assert.Equal("searched 1, 1 failed, 0 newly available", await RunAsync(all: true));

        Assert.Null((await CheckAsync("AAA-001"))!.LastSearchedAt);
        Assert.NotNull((await CheckAsync("AAA-002"))!.LastSearchedAt);
    }

    [Fact]
    public async Task All_FailsWhenItsOnlySearchesFailed_EvenIfTheLastMovieWasSkipped()
    {
        Add("AAA-001");
        Add("AAA-002");
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code == "AAA-002").ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MovieStatus.Got));
            return new ProwlarrSearchResult(false, null, "timed out");
        });

        Assert.Contains("timed out", (await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(all: true))).Message);
    }

    [Fact]
    public async Task All_FollowsSettingsChangedMeanwhile_WhenReadingTheNewestReleases()
    {
        Add("AAA-001");
        Add("AAA-002");
        var time = new SkippingTimeProvider(Now, Pause);
        var newestFrom = new List<string>();
        prowlarr.SearchAsync("", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            newestFrom.Add(call.Arg<IReadOnlyCollection<string>>().Single());
            return new ProwlarrSearchResult(true, [], null);
        });
        var chosen = "Alpha";
        prowlarr.SearchAsync("AAA-001", Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            chosen = "Beta";
            time.Advance(TimeSpan.FromHours(1));
            return new ProwlarrSearchResult(true, [], null);
        });
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.GetOptionsAsync(Arg.Any<CancellationToken>()).Returns(_ => WantedReleaseOptions.From(new ProwlarrSettings { SearchIndexers = [chosen] }));
        wanted.GetAvailableAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((WantedReleaseState?)null);

        await new WantedReleaseSearchTask(factory, prowlarr, TestServices.ReleaseSearchService(prowlarr, wanted), wanted, TestServices.WantedReleaseOptionsCache(factory), time) { All = true }
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        Assert.Equal(["Alpha", "Beta"], newestFrom);
    }
}
