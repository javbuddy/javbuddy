using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Services.Tasks;

public sealed class MovieDiscoveryScanTask(IMovieDiscoveryService discoveryService, IDiscoverySettingsService settings) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromDays(7);

    public string Name => "Movie Discovery Scan";

    public string Slug => "movie-discovery-scan";

    public string Description =>
        "Scans the studio sites enabled in Settings > Metadata for new and upcoming releases not yet tracked, " +
        "surfacing them on Movies > Discover. Does nothing until one is enabled.";

    public string? OffSummary => "discovery is off (enable a source in Settings > Metadata)";

    public TimeSpan GetInterval() => DefaultInterval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (!await settings.IsAnyEnabledAsync(ct)) return OffSummary;

        var result = await discoveryService.RunScanAsync(progress, ct);
        return $"found {result.TotalFound}, {result.NewCount} new, {result.AlreadyTrackedCount} already tracked";
    }
}
