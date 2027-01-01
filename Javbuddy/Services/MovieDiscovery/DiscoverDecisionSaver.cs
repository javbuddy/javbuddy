using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.MovieDiscovery;

/// <summary>Saves what the user decides in Discover's swipe view, one after the other and outside the page: adding a movie
/// looks up its metadata, which the next card doesn't wait for, and goes on when the user leaves. The page holds each
/// decision back for a while, so one made elsewhere meanwhile (another tab, the API) is the later one and stays.</summary>
public sealed class DiscoverDecisionSaver(BackgroundJobRunner jobs)
{
    private readonly Lock gate = new();
    private readonly HashSet<int> saving = [];
    private Task last = Task.CompletedTask;

    /// <summary>The candidates whose decision is being saved. They still read as waiting for one.</summary>
    public IReadOnlySet<int> Saving
    {
        get { lock (gate) return saving.ToHashSet(); }
    }

    /// <summary>Adds the candidate's movie. The task fails as <see cref="IMovieDiscoveryService.AddCandidateAsync"/> does;
    /// null when the candidate was decided on elsewhere.</summary>
    public Task<MovieAddOutcome?> AddAsync(int candidateId) =>
        SaveAsync(candidateId, "Discover add", async (discovery, ct) =>
            await discovery.IsUndecidedAsync(candidateId, ct) ? await discovery.AddCandidateAsync(candidateId, ct) : null);

    /// <summary>Dismisses the candidate, unless it was decided on elsewhere.</summary>
    public Task DismissAsync(int candidateId) => SaveAsync(candidateId, "Discover dismiss", async (discovery, ct) =>
    {
        if (!await discovery.IsUndecidedAsync(candidateId, ct)) return false;
        await discovery.DismissCandidateAsync(candidateId, ct);
        return true;
    });

    private Task<T> SaveAsync<T>(int candidateId, string jobName, Func<IMovieDiscoveryService, CancellationToken, Task<T>> save)
    {
        lock (gate)
        {
            saving.Add(candidateId);
            var mine = SaveAfterAsync(last, candidateId, jobName, save);
            last = mine;
            return mine;
        }
    }

    private async Task<T> SaveAfterAsync<T>(Task previous, int candidateId, string jobName, Func<IMovieDiscoveryService, CancellationToken, Task<T>> save)
    {
        try
        {
            // Queued at once, so a shutdown knows of it; whether the one before went well is its own caller's business.
            return await jobs.RunTracked(jobName, CancellationToken.None, async (services, ct) =>
            {
                await previous.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                ct.ThrowIfCancellationRequested();
                return await save(services.GetRequiredService<IMovieDiscoveryService>(), ct);
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (gate) saving.Remove(candidateId);
        }
    }
}
