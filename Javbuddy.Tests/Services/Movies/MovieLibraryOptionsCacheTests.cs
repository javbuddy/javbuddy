using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The Movies grid's library facets are kept between calls (<see cref="MovieLibraryOptionsCache"/>) and dropped by
/// <see cref="MovieChangeNotifier"/> or by <see cref="LibraryFacetsInvalidationInterceptor"/> after a save, so every reader of
/// <see cref="IMovieGridQueryService.GetLibraryOptionsAsync"/> sees an edit.</summary>
public sealed class MovieLibraryOptionsCacheTests : IDisposable
{
    private readonly MovieChangeNotifier notifier = new();
    private readonly FakeTimeProvider time = new();
    private readonly MovieLibraryOptionsCache cache;
    private readonly TestDbContextFactory factory;

    public MovieLibraryOptionsCacheTests()
    {
        cache = new MovieLibraryOptionsCache(time, notifier);
        factory = new TestDbContextFactory(new LibraryFacetsInvalidationInterceptor(cache));
    }

    public void Dispose()
    {
        cache.Dispose();
        factory.Dispose();
    }

    private MovieGridQueryService Grid => new(factory, cache);

    private static MovieLibraryOptions Options(string studio) =>
        new(0, 0, [], [], [studio], [], ActorAttributeOptions.None);

    [Fact]
    public async Task ConcurrentColdCallers_ShareOneCompute()
    {
        var computes = 0;
        var release = new TaskCompletionSource();
        async Task<MovieLibraryOptions> Load()
        {
            Interlocked.Increment(ref computes);
            await release.Task;
            return Options("S");
        }

        var callers = Enumerable.Range(0, 24).Select(_ => Task.Run(() => cache.GetAsync(Load))).ToList();
        await Task.Delay(100);
        release.SetResult();
        var results = await Task.WhenAll(callers);

        Assert.Equal(1, computes);
        Assert.All(results, r => Assert.Same(results[0], r));
    }

    [Fact]
    public async Task OneCallersCancellation_DoesNotCancelTheSharedLoad()
    {
        var release = new TaskCompletionSource();
        Task<MovieLibraryOptions> Load() => release.Task.ContinueWith(_ => Options("S"));
        using var cts = new CancellationTokenSource();

        var cancelled = cache.GetAsync(Load, cts.Token);
        var patient = cache.GetAsync(Load);
        await cts.CancelAsync();
        release.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(["S"], (await patient).Studios);
    }

    [Fact]
    public async Task AFailedLoad_IsNotKept()
    {
        var calls = 0;
        Task<MovieLibraryOptions> Load() => ++calls == 1 ? throw new InvalidOperationException("boom") : Task.FromResult(Options("S"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetAsync(Load));
        var options = await cache.GetAsync(Load);

        Assert.Equal(["S"], options.Studios);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GetAsync_ReusesTheOptionsWithinTheLifetime_AndLoadsAgainAfterIt()
    {
        var calls = 0;
        Task<MovieLibraryOptions> Load() => Task.FromResult(Options($"S{++calls}"));

        var first = await cache.GetAsync(Load);
        var second = await cache.GetAsync(Load);
        time.Advance(MovieLibraryOptionsCache.Lifetime);
        var third = await cache.GetAsync(Load);

        Assert.Same(first, second);
        Assert.NotSame(first, third);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task MovieChangeNotifier_DropsTheOptions()
    {
        var calls = 0;
        Task<MovieLibraryOptions> Load() => Task.FromResult(Options($"S{++calls}"));
        await cache.GetAsync(Load);

        notifier.NotifyChanged();
        var options = await cache.GetAsync(Load);

        Assert.Equal(["S2"], options.Studios);
    }

    [Fact]
    public async Task AfterDispose_TheCacheNoLongerReactsToTheNotifier()
    {
        var calls = 0;
        Task<MovieLibraryOptions> Load() => Task.FromResult(Options($"S{++calls}"));
        var first = await cache.GetAsync(Load);

        cache.Dispose();
        notifier.NotifyChanged();

        Assert.Same(first, await cache.GetAsync(Load));
    }

    [Fact]
    public async Task GetLibraryOptions_IsServedFromTheCache_UntilAMovieEditReportsIt()
    {
        int movieId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "AAA-001", Status = MovieStatus.Got, MetaStudio = "Studio One" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            movieId = movie.Id;
        }
        var movies = new MovieService(factory, notifier);

        var first = await Grid.GetLibraryOptionsAsync();
        // An edit that bypasses every hook (a raw write the cache can't see) isn't visible yet: it is served from the cache.
        await using (var db = await factory.CreateDbContextAsync())
        {
            await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
                db.Movies, s => s.SetProperty(m => m.MetaStudio, "Studio Two"));
        }
        Assert.Same(first, await Grid.GetLibraryOptionsAsync());

        // An edit through the service reports itself, and the options follow.
        await movies.DeleteAsync(movieId);
        var after = await Grid.GetLibraryOptionsAsync();

        Assert.Equal(["Studio One"], first.Studios);
        Assert.Empty(after.Studios);
    }

    [Fact]
    public async Task AnActorEdit_ThroughTheService_ShowsInTheActorOptions_WithoutAMovieNotification()
    {
        int actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie { Code = "AAA-001", Status = MovieStatus.Got };
            db.AddRange(actor, movie);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
            actorId = actor.Id;
        }
        var actors = new ActorService(factory);

        var before = await Grid.GetLibraryOptionsAsync();
        var result = await actors.UpdateAsync(new ActorUpdateModel { Id = actorId, FirstName = "Aika", LastName = "Mikami" });
        var after = await Grid.GetLibraryOptionsAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(["Mikami Yua"], before.Actors.Select(a => a.Name));
        Assert.Equal(["Mikami Aika"], after.Actors.Select(a => a.Name));
    }

    [Fact]
    public async Task TheSingleListReaders_ReadTheSameCachedOptions()
    {
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = "AAA-001", MetaStudio = "Studio One" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(["Studio One"], await Grid.GetStudioOptionsAsync());
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = "AAA-002", MetaStudio = "Studio Two" });
            await db.SaveChangesAsync();
        }

        // The save went through the interceptor, so the next read already has it.
        Assert.Equal(["Studio One", "Studio Two"], await Grid.GetStudioOptionsAsync());
    }

    [Fact]
    public async Task ASaveThatTouchesNoFacetRow_KeepsTheOptions()
    {
        var calls = 0;
        Task<MovieLibraryOptions> Load() => Task.FromResult(Options($"S{++calls}"));
        var first = await cache.GetAsync(Load);

        await using (var db = await factory.CreateDbContextAsync())
        {
            db.DeletedMovies.Add(new DeletedMovie { Code = "ZZZ-001", NormalizedCode = "ZZZ001", CanonicalKey = "ZZZ001" });
            await db.SaveChangesAsync();
        }

        Assert.Same(first, await cache.GetAsync(Load));
    }
}
