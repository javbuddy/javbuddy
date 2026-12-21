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

    private readonly TimeProvider timeProvider;
    private readonly MovieChangeNotifier? changeNotifier;
    private readonly Lock gate = new();
    private Task<MovieLibraryOptions>? current;
    private DateTimeOffset loadedAt;

    public MovieLibraryOptionsCache(TimeProvider timeProvider, MovieChangeNotifier? changeNotifier = null)
    {
        this.timeProvider = timeProvider;
        this.changeNotifier = changeNotifier;
        if (changeNotifier is not null) changeNotifier.Changed += Invalidate;
    }

    /// <summary>Drops the cached options: the next <see cref="GetAsync"/> loads again. A load already running keeps
    /// serving the callers that joined it but is no longer what later callers get.</summary>
    public void Invalidate()
    {
        lock (gate) current = null;
    }

    public async Task<MovieLibraryOptions> GetAsync(Func<Task<MovieLibraryOptions>> load, CancellationToken ct = default)
    {
        Task<MovieLibraryOptions> task;
        lock (gate)
        {
            if (current is null || timeProvider.GetUtcNow() - loadedAt >= Lifetime || current.IsFaulted || current.IsCanceled)
            {
                // Task.Run: the loader's synchronous part must not run under the lock.
                current = Task.Run(load);
                loadedAt = timeProvider.GetUtcNow();
            }

            task = current;
        }

        // The load is shared, so one caller's cancellation must not cancel it for the others.
        return await task.WaitAsync(ct);
    }

    public void Dispose()
    {
        if (changeNotifier is not null) changeNotifier.Changed -= Invalidate;
    }
}
