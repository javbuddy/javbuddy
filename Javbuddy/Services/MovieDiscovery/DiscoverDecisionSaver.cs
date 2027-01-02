using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.MovieDiscovery;

/// <summary>Saves what the user decides in Discover's swipe view, one after the other and outside the page: adding a movie
/// looks up its metadata, which the next card doesn't wait for, and goes on when the user leaves. The page holds each
/// decision back for a while, so one made elsewhere meanwhile (another tab, the API) is the later one and stays.
/// Hosted so a shutdown, which cancels the jobs and doesn't close the pages, still saves the dismissals that are held back
/// or wait for their turn: the user saw those releases go. An add isn't made up for, since its lookup can take longer than
/// a shutdown may; its release is offered again.</summary>
public sealed class DiscoverDecisionSaver(
    BackgroundJobRunner jobs, IServiceScopeFactory scopeFactory, DatabaseMaintenanceGate maintenanceGate,
    ILogger<DiscoverDecisionSaver> logger) : IHostedService
{
    private readonly Lock gate = new();
    private readonly HashSet<int> saving = [];
    private readonly HashSet<int> unsavedDismissals = [];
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

    /// <summary>Notes a dismissal the page holds back, for a shutdown to save. It ends with <see cref="DismissAsync"/> or
    /// <see cref="ForgetHeldDismissal"/>.</summary>
    public void HoldDismissal(int candidateId)
    {
        lock (gate) unsavedDismissals.Add(candidateId);
    }

    /// <summary>The user took the held dismissal back.</summary>
    public void ForgetHeldDismissal(int candidateId)
    {
        lock (gate) unsavedDismissals.Remove(candidateId);
    }

    /// <summary>Dismisses the candidate, unless it was decided on elsewhere.</summary>
    public async Task DismissAsync(int candidateId)
    {
        HoldDismissal(candidateId);
        try
        {
            await SaveAsync(candidateId, "Discover dismiss", (discovery, ct) => DismissUndecidedAsync(discovery, candidateId, ct));
        }
        catch (OperationCanceledException)
        {
            // Only a shutdown cancels it: StopAsync saves it.
            throw;
        }
        catch
        {
            ForgetHeldDismissal(candidateId);
            throw;
        }
        ForgetHeldDismissal(candidateId);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // SQLite's calls block, and the host calls the next service's StopAsync only once this one returns: a job that holds
        // the write lock has to be told to stop meanwhile.
        await Task.Yield();

        int[] unsaved;
        lock (gate) unsaved = [.. unsavedDismissals];

        foreach (var candidateId in unsaved)
        {
            try
            {
                using var access = await maintenanceGate.EnterSharedAsync(cancellationToken);
                await using var scope = scopeFactory.CreateAsyncScope();
                await DismissUndecidedAsync(scope.ServiceProvider.GetRequiredService<IMovieDiscoveryService>(), candidateId, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Discover candidate {CandidateId} could not be dismissed before the application stopped.", candidateId);
            }
        }
    }

    private static async Task<bool> DismissUndecidedAsync(IMovieDiscoveryService discovery, int candidateId, CancellationToken ct)
    {
        if (!await discovery.IsUndecidedAsync(candidateId, ct)) return false;
        await discovery.DismissCandidateAsync(candidateId, ct);
        return true;
    }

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
