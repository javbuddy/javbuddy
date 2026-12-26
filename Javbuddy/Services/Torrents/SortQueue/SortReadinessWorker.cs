using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>Checks the downloads requested from <see cref="SortReadinessTracker"/>, one at a time, and follows a running lookup
/// to its end.</summary>
public sealed class SortReadinessWorker(
    IServiceScopeFactory scopeFactory,
    SortReadinessTracker tracker,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<SortReadinessWorker> logger,
    TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan LookupPollInterval = TimeSpan.FromSeconds(3);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true) await CheckNextAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public async Task CheckNextAsync(CancellationToken ct)
    {
        var id = await tracker.NextAsync(ct);
        try
        {
            using var access = await maintenanceGate.EnterSharedAsync(ct);
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ISortReadinessService>().CheckAsync(id, ct);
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
