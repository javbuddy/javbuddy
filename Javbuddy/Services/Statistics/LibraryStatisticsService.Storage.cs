using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

public sealed record StorageStatistics(IReadOnlyList<StatRow> ByRoot, SceneRemovalSavings SceneRemovals)
{
    /// <summary>How much larger the library would be, in percent, with the removed scenes still in it.</summary>
    public double PercentSavedByRemovals => ByRoot.Sum(r => r.Bytes) is > 0 and var total ? SceneRemovals.Bytes * 100.0 / total : 0;
}

public sealed partial class LibraryStatisticsService
{
    private const string UnknownRoot = "(unknown)";

    private async Task<StorageStatistics> ComputeStorageAsync(AppDbContext db, CancellationToken ct)
    {
        // The root comes from the indexed Movie.LocalRootPath (filled in by a scan), not a filesystem lookup per
        // movie. A local movie that was never scanned since that column was added has none yet: "(unknown)".
        var rootGroups = await db.Movies.AsNoTracking()
            .Where(m => m.LocalFileSizeBytes != null)
            .GroupBy(m => m.LocalRootPath ?? "")
            .Select(g => new { Root = g.Key, Count = g.Count(), Bytes = g.Sum(m => m.LocalFileSizeBytes!.Value) })
            .ToListAsync(ct);
        var rootCounts = new Dictionary<string, (int Count, long Bytes)>();
        foreach (var g in rootGroups)
        {
            var root = string.IsNullOrWhiteSpace(g.Root) ? UnknownRoot : g.Root;
            var (c, b) = rootCounts.GetValueOrDefault(root);
            rootCounts[root] = (c + g.Count, b + g.Bytes);
        }
        foreach (var r in await folderResolver.GetRootPathsAsync(ct))
            rootCounts.TryAdd(r, (0, 0));

        // A movie without a file saves nothing, like a deleted one (whose rows went with it).
        var removals = await db.CompletedSceneRemovals.AsNoTracking()
            .Where(r => r.Movie.LocalFileSizeBytes != null)
            .Select(r => new { r.Movie.Code, r.Movie.MediaDurationSeconds, Removal = r })
            .ToListAsync(ct);
        var sceneRemovals = SceneRemovalSavings.Compute(
            removals.GroupBy(r => r.Removal.MovieId).Select(g => new TrimmedMovie(g.First().Code, g.First().MediaDurationSeconds, [.. g.Select(r => r.Removal)])),
            MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime),
            TopCount);

        return new StorageStatistics(
            [.. rootCounts.OrderByDescending(kv => kv.Value.Bytes).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new StatRow(kv.Key, kv.Value.Count, kv.Value.Bytes))],
            sceneRemovals);
    }
}
