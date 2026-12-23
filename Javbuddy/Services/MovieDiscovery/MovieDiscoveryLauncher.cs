using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Services.MovieDiscovery;

/// <summary>Runs Discover's "Scan Now", so leaving the page doesn't stop it, and keeps the last scan's counts. The
/// releases it finds are in the database; the page reads them again when <see cref="CompletedScans"/> moves on.</summary>
public sealed class MovieDiscoveryLauncher(
    BackgroundJobRunner jobs, TaskActivityTracker activities, TimeProvider timeProvider, ILogger<MovieDiscoveryLauncher> logger)
    : UserJobLauncher(jobs, activities, timeProvider, logger)
{
    /// <summary>The last scan's counts; null when it didn't complete, while another runs, and once dismissed.</summary>
    public MovieDiscoveryScanResult? LastResult { get; private set; }

    /// <summary>How many scans completed since the app started.</summary>
    public int CompletedScans { get; private set; }

    protected override void OnOutcomeDismissed() => LastResult = null;

    /// <summary>Starts a scan; false when one is already running.</summary>
    public bool TryScan() => TryStart(
        "Discover scan", "Scan", "Failed to scan for new releases",
        new TaskProgress(0, null, "Scanning"),
        (services, progress, ct) => services.GetRequiredService<IMovieDiscoveryService>().RunScanAsync(progress, ct),
        () => LastResult = null,
        result =>
        {
            LastResult = result;
            CompletedScans++;
            return $"Found {result.NewCount} new release{(result.NewCount == 1 ? "" : "s")}.";
        });
}
