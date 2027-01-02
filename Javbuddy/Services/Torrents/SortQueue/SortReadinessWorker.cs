using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>Checks the downloads requested from <see cref="SortReadinessTracker"/>, one at a time, and follows a running lookup
/// to its end. Also has those checked again that wait for an answer about who an actor is, when an actor's aliases
/// change.</summary>
public sealed class SortReadinessWorker(
    IServiceScopeFactory scopeFactory,
    SortReadinessTracker tracker,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<SortReadinessWorker> logger,
    TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan LookupPollInterval = TimeSpan.FromSeconds(3);

    /// <summary>An import or an enrichment run changes one actor after the other. The checks wait until no alias has changed for
    /// this long, but not longer than <see cref="LongestNamePause"/>.</summary>
    private static readonly TimeSpan NamePause = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LongestNamePause = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RepeatAsync(CheckNextAsync, stoppingToken), RepeatAsync(RequestNameChecksAsync, stoppingToken));

    private static async Task RepeatAsync(Func<CancellationToken, Task> step, CancellationToken stoppingToken)
    {
        try
        {
            while (true) await step(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Waits for the next change of an actor's aliases, and for those right after it, and has the downloads checked that
    /// they can matter to.</summary>
    public async Task RequestNameChecksAsync(CancellationToken ct)
    {
        await tracker.WaitForAliasChangeAsync(ct);
        var first = timeProvider.GetTimestamp();
        do await Task.Delay(NamePause, timeProvider, ct);
        while (timeProvider.GetElapsedTime(first) < LongestNamePause && tracker.TakeAliasChange());

        try
        {
            using var access = await maintenanceGate.EnterSharedAsync(ct);
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISortReadinessService>().RequestNameChecksAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Finding the downloads to check again after an alias changed failed");
        }
    }

    public async Task CheckNextAsync(CancellationToken ct)
    {
        var (id, forNames) = await tracker.NextAsync(ct);
        try
        {
            using var access = await maintenanceGate.EnterSharedAsync(ct);
            await using var scope = scopeFactory.CreateAsyncScope();
            var readiness = scope.ServiceProvider.GetRequiredService<ISortReadinessService>();
            var result = forNames ? await readiness.CheckNamesAsync(id, ct) : await readiness.CheckAsync(id, ct);
            if (result.State == SortReadinessState.LookingUp) _ = RequestLaterAsync(id, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Checking whether torrent download {TorrentDownloadId} can be sorted failed", id);
        }
    }

    private async Task RequestLaterAsync(int id, CancellationToken ct)
    {
        try
        {
            await Task.Delay(LookupPollInterval, timeProvider, ct);
            tracker.Request(id);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
