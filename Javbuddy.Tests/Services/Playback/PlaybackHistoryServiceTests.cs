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
    private readonly WatchHistorySettingsService settings;
    private readonly PlaybackHistoryService service;

    public PlaybackHistoryServiceTests()
    {
        cache = new LibraryStatisticsCache(time);
        settings = new WatchHistorySettingsService(factory, TestConfig.Empty, new WatchHistoryEnabledCache());
        service = new PlaybackHistoryService(factory, settings, cache, time);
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
        return await db.MoviePlaybacks.AsNoTracking().Include(p => p.Apexes).OrderBy(p => p.Id).ToListAsync();
    }

    [Fact]
    public async Task ASession_AddsUpEachMovie_AlsoWhenItComesBack()
    {
        var (first, second) = (await AddMovieAsync("AAA-001"), await AddMovieAsync("AAA-002"));
        var session = new PlaybackSession(service);

        await session.AddAsync(new(first), 15);
        await session.AddAsync(new(second), 4);
        await session.AddAsync(new(first), 2.5);
        await new PlaybackSession(service).AddAsync(new(first), 1);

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
        await session.AddAsync(new(movie), 400);
        Task<WatchedStatistics> Cached(double seconds) =>
            cache.Watched.GetOrComputeAsync(() => Task.FromResult(new WatchedStatistics(seconds, 0, 0, 0, 0, 0, new([], []), new([], [], []), [], null)), CancellationToken.None);
        await Cached(400);

        await service.ClearAsync();

        Assert.Empty(await StoredAsync());
        Assert.Equal(0, (await Cached(0)).Seconds);
        await session.AddAsync(new(movie), 15);
        Assert.Equal(15, Assert.Single(await StoredAsync()).SecondsPlayed);
    }

    [Fact]
    public async Task ADeletedMovie_TakesItsHistoryWithIt_AndRecordsNothingMore()
    {
        var movie = await AddMovieAsync("AAA-001");
        var session = new PlaybackSession(service);
        await session.AddAsync(new(movie), 15);
        await using (var db = await factory.CreateDbContextAsync()) await db.Movies.Where(m => m.Id == movie).ExecuteDeleteAsync();

        await session.AddAsync(new(movie), 15);

        Assert.Empty(await StoredAsync());
    }

    [Fact]
    public async Task Clips_AreRecordedApartFromTheMovie_AndKeepTheirTimeWhenDeleted()
    {
        var movie = new Movie { Code = "AAA-001" };
        var scene = new Scene { StartSeconds = 0, EndSeconds = 60 };
        var highlight = new MovieHighlight { StartSeconds = 0, EndSeconds = 20 };
        var leader = new MovieApex { Seconds = 100 };
        var follower = new MovieApex { Seconds = 105 };
        movie.Scenes.Add(scene);
        movie.Highlights.Add(highlight);
        foreach (var apex in new[] { leader, follower, new MovieApex { Seconds = 500 } }) movie.Apexes.Add(apex);
        await factory.AddAsync(movie);
        await using var db = await factory.CreateDbContextAsync();
        await db.MovieApexes.Where(a => a.Id == follower.Id).ExecuteUpdateAsync(u => u.SetProperty(a => a.GroupLeaderId, leader.Id));
        var session = new PlaybackSession(service);
        PlaybackTarget sceneClip = new(movie.Id, PlaybackKind.Scene, scene.Id, 60);

        await session.AddAsync(new(movie.Id), 1);
        await session.AddAsync(sceneClip, 2);
        await session.AddAsync(new(movie.Id, PlaybackKind.Highlight, highlight.Id, 20), 3);
        await session.AddAsync(new(movie.Id, PlaybackKind.Apex, leader.Id, 15), 4);
        await session.AddAsync(sceneClip, 5);

        var stored = await StoredAsync();
        Assert.Equal(
            [(PlaybackKind.Movie, null, null, null, 1), (PlaybackKind.Scene, scene.Id, null, 60, 7), (PlaybackKind.Highlight, null, highlight.Id, 20, 3), (PlaybackKind.Apex, null, null, 15, 4)],
            stored.Select(p => (p.Kind, p.SceneId, p.HighlightId, p.ClipSeconds, p.SecondsPlayed)));
        Assert.Equal([leader.Id, follower.Id], stored[3].Apexes.Select(a => a.ApexId).Order());

        await db.Scenes.ExecuteDeleteAsync();
        await db.MovieHighlights.ExecuteDeleteAsync();
        await db.MovieApexes.ExecuteDeleteAsync();
        await new PlaybackSession(service).AddAsync(sceneClip, 6);

        stored = await StoredAsync();
        Assert.Equal([1, 7, 3, 4, 6], stored.Select(p => p.SecondsPlayed));
        Assert.All(stored, p => Assert.Equal((null, null, 0), (p.SceneId, p.HighlightId, p.Apexes.Count)));
        Assert.Equal(PlaybackKind.Scene, stored[4].Kind);
    }

    [Fact]
    public async Task WhileOff_RecordsNothing_AndKeepsWhatThereIs()
    {
        var movie = await AddMovieAsync("AAA-001");
        var session = new PlaybackSession(service);
        await session.AddAsync(new(movie), 15);

        await settings.SaveAsync(false);
        await session.AddAsync(new(movie), 100);
        await new PlaybackSession(service).AddAsync(new(movie), 100);
        Assert.Equal(15, Assert.Single(await StoredAsync()).SecondsPlayed);

        await settings.SaveAsync(true);
        await session.AddAsync(new(movie), 5);
        Assert.Equal(20, Assert.Single(await StoredAsync()).SecondsPlayed);
    }
}
