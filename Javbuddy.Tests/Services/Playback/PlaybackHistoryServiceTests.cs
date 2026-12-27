using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Playback;

public sealed class PlaybackHistoryServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly LibraryStatisticsCache cache;
    private readonly PlaybackHistoryService service;

    public PlaybackHistoryServiceTests()
    {
        cache = new LibraryStatisticsCache(time);
        service = new PlaybackHistoryService(factory, cache, time);
    }

    public void Dispose() => factory.Dispose();

    private async Task<int> AddMovieAsync(string code)
    {
        var movie = new Movie { Code = code };
        await factory.AddAsync(movie);
        return movie.Id;
    }

    private async Task<List<MoviePlayback>> StoredAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.MoviePlaybacks.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
    }

    [Fact]
    public async Task ASession_AddsUpEachMovie_AlsoWhenItComesBack()
    {
        var (first, second) = (await AddMovieAsync("AAA-001"), await AddMovieAsync("AAA-002"));
        var session = new PlaybackSession(service);

        await session.AddAsync(first, 15);
        await session.AddAsync(second, 4);
        await session.AddAsync(first, 2.5);
        await new PlaybackSession(service).AddAsync(first, 1);

        var stored = await StoredAsync();
        Assert.Equal([(first, 17.5), (second, 4), (first, 1)], stored.Select(p => (p.MovieId, p.SecondsPlayed)));
        Assert.Equal(time.GetUtcNow().UtcDateTime.AddSeconds(-15), stored[0].StartedAt);
        Assert.Equal(PlaybackSource.Browser, stored[0].Source);
    }

    [Fact]
    public async Task Clear_ForgetsEverything_AndAnOpenPlayerStartsAgain()
    {
        var movie = await AddMovieAsync("AAA-001");
        var session = new PlaybackSession(service);
        await session.AddAsync(movie, 400);
        Task<WatchedStatistics> Cached(double seconds) =>
            cache.Watched.GetOrComputeAsync(() => Task.FromResult(new WatchedStatistics(seconds, 0, 0, 0, new([], []), [], null)), CancellationToken.None);
        await Cached(400);

        await service.ClearAsync();

        Assert.Empty(await StoredAsync());
        Assert.Equal(0, (await Cached(0)).Seconds);
        await session.AddAsync(movie, 15);
        Assert.Equal(15, Assert.Single(await StoredAsync()).SecondsPlayed);
    }

    [Fact]
    public async Task ADeletedMovie_TakesItsHistoryWithIt_AndRecordsNothingMore()
    {
        var movie = await AddMovieAsync("AAA-001");
        var session = new PlaybackSession(service);
        await session.AddAsync(movie, 15);
        await using (var db = await factory.CreateDbContextAsync()) await db.Movies.Where(m => m.Id == movie).ExecuteDeleteAsync();

        await session.AddAsync(movie, 15);

        Assert.Empty(await StoredAsync());
    }
}
