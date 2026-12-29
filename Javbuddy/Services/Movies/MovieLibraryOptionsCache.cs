using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Movies;

/// <summary>Keeps the last <see cref="MovieLibraryOptions"/> (the Movies grid's library-wide facets: about ten aggregate
/// queries, 165 ms at 10,000 movies) so each page visit, API call and import notification doesn't recompute them.
/// It's dropped at once by a library change reported through <see cref="MovieChangeNotifier"/> and by
/// <see cref="LibraryFacetsInvalidationInterceptor"/> (any saved change, ExecuteUpdate or ExecuteDelete on a movie, actor,
/// tag or clip row a facet reads, and again when its transaction commits); the short lifetime covers what neither sees
/// (the actor ages, which move with the date, and raw SQL). Concurrent callers on a cold or expired cache share one load: the first caller's loader runs.
/// Singleton, same shape as R18DevLibrarySnapshotCache.</summary>
public sealed class MovieLibraryOptionsCache : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly MovieChangeNotifier changeNotifier;
    private readonly SharedLoadCache<MovieLibraryOptions> cache;

    public MovieLibraryOptionsCache(TimeProvider timeProvider, MovieChangeNotifier changeNotifier)
    {
        this.changeNotifier = changeNotifier;
        cache = new SharedLoadCache<MovieLibraryOptions>(timeProvider, Lifetime);
        changeNotifier.Changed += Invalidate;
    }

    /// <summary>Drops the cached options: the next <see cref="GetAsync"/> loads again. A load already running keeps
    /// serving the callers that joined it but is no longer what later callers get.</summary>
    public void Invalidate() => cache.Invalidate();

    public Task<MovieLibraryOptions> GetAsync(Func<Task<MovieLibraryOptions>> load, CancellationToken ct = default) => cache.GetAsync(load, ct);

    public void Dispose()
    {
        changeNotifier.Changed -= Invalidate;
    }
}
