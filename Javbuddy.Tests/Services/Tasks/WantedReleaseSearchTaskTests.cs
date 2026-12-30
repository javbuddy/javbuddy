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

    private readonly TestDbContextFactory factory = new();
    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();
    private readonly List<string> searched = [];

    public WantedReleaseSearchTaskTests()
    {
        prowlarr.HasSearchableIndexerAsync(Arg.Any<CancellationToken>()).Returns(true);
        prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if (call.Arg<string>().Length > 0) searched.Add(call.Arg<string>());
            return new ProwlarrSearchResult(true, [], null);
        });
    }

    public void Dispose() => factory.Dispose();

    private Task<string?> RunAsync(bool enabled = true, TimeProvider? time = null)
    {
        time ??= new SkippingTimeProvider(Now, WantedReleaseSearchTask.Pause);
        var wanted = TestServices.WantedReleaseService(factory, time, enabled);
        return new WantedReleaseSearchTask(factory, prowlarr, TestServices.ReleaseSearchService(prowlarr, wanted), wanted, time)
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
        Assert.Equal(WantedReleaseSearchTask.SearchesPerRun, searched.Count);

        await RunAsync();
        Assert.Equal(13, searched.Distinct().Count());
        Assert.Equal(13, searched.Count);
    }

    [Fact]
    public async Task CountsWhatTheNewestListAndTheSearchesFound()
    {
        Add("AAA-001", searchedDaysAgo: 0.1);
        Add("AAA-002");
        prowlarr.SearchAsync("", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [new() { Title = "AAA-001", Seeders = 1 }], null));
        prowlarr.SearchAsync("AAA-002", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [new() { Title = "AAA-002", Seeders = 9 }], null));

        Assert.Equal("searched 1, 2 newly available", await RunAsync());

        Assert.Equal((1, true), ((await CheckAsync("AAA-001"))!.ReleaseCount, (await CheckAsync("AAA-001"))!.IsNew));
        Assert.Equal(9, (await CheckAsync("AAA-002"))!.BestSeeders);
    }

    [Fact]
    public async Task ProwlarrUnreachable_FailsBeforeAnySearch()
    {
        Add("AAA-001");
        prowlarr.SearchAsync("", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "Could not reach Prowlarr"));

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
        prowlarr.SearchAsync("AAA-001", Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, "timed out"));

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
        prowlarr.HasSearchableIndexerAsync(Arg.Any<CancellationToken>()).Returns(false);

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
        var time = new SkippingTimeProvider(Now, WantedReleaseSearchTask.Pause);
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(_ => searched.Count == 0);

        var summary = await new WantedReleaseSearchTask(factory, prowlarr, TestServices.ReleaseSearchService(prowlarr, wanted), wanted, time)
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
        prowlarr.SearchAsync("AAA-001", Arg.Any<CancellationToken>()).Returns(async _ =>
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
        var time = new SkippingTimeProvider(Now, WantedReleaseSearchTask.Pause - TimeSpan.FromSeconds(1));

        var run = RunAsync(time: time);
        await Task.Delay(300);
        Assert.False(run.IsCompleted);
        Assert.Empty(searched);

        time.Advance(WantedReleaseSearchTask.Pause);
        await run;
        Assert.Equal(["AAA-001"], searched);
    }

    [Fact]
    public void WhileOff_ItIsLookedAtDaily_NotHourly()
    {
        var wanted = Substitute.For<IWantedReleaseService>();
        var task = new WantedReleaseSearchTask(factory, prowlarr, Substitute.For<IReleaseSearchService>(), wanted, TimeProvider.System);

        Assert.Equal(TimeSpan.FromHours(1), ScheduledTaskSchedule.IntervalAfter(task, new ScheduledTaskRun { Success = true, ResultSummary = "searched 1, 0 newly available" }));
        Assert.Equal(TimeSpan.FromDays(1), ScheduledTaskSchedule.IntervalAfter(task, new ScheduledTaskRun { Success = true, ResultSummary = ((IScheduledTask)task).OffSummary }));
    }
}
