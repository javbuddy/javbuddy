using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Images;

/// <summary>Brings the image cache back under <c>ImageCache:MaxSizeMb</c> in the background, whenever
/// <see cref="IImageCacheMaintenanceService.ReportWritten"/> finds it over: walking a large cache and deleting its rows takes
/// seconds, which no image request should wait for. The cache can be over the limit until a pass is done.</summary>
public sealed class ImageCacheEvictionWorker(
    ImageCacheSizeTracker sizeTracker,
    IServiceScopeFactory scopeFactory,
    ILogger<ImageCacheEvictionWorker> logger,
    DatabaseMaintenanceGate? maintenanceGate = null) : BackgroundService
{
    private static readonly TimeSpan FailureDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await sizeTracker.WaitForEvictionRequestAsync(stoppingToken);
                using var access = maintenanceGate is null ? null : await maintenanceGate.EnterSharedAsync(stoppingToken);
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IImageCacheMaintenanceService>().EvictIfOverLimitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // E.g. the database busy or the cache volume unavailable. The next write asks again; don't retry on each one.
                logger.LogWarning(ex, "Evicting from the image cache failed");
                try { await Task.Delay(FailureDelay, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }
}
