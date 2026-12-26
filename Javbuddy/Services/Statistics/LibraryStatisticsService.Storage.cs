using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <param name="GrabbedPerMonth">The torrents grabbed in each month and their size.</param>
/// <param name="GrabsPerIndexer">Every grab, however old.</param>
public sealed record StorageStatistics(
    IReadOnlyList<StatRow> ByRoot,
    SceneRemovalSavings SceneRemovals,
    DeletionSavings Deletions,
    SpaceHogs SpaceHogs,
    FileAverages FileAverages,
    IReadOnlyList<MonthStat> GrabbedPerMonth,
    IReadOnlyList<StatRow> GrabsPerIndexer)
{
    /// <summary>How much larger the library would be, in percent, with the removed scenes still in it.</summary>
    public double PercentSavedByRemovals => ByRoot.Sum(r => r.Bytes) is > 0 and var total ? SceneRemovals.Bytes * 100.0 / total : 0;
}

/// <summary>The movies that take the most space, all their versions together.</summary>
/// <param name="PerHour">With the bytes per hour of the movie's length. Movies without a usable length aren't in it.</param>
public sealed record SpaceHogs(IReadOnlyList<StatRow> Biggest, IReadOnlyList<StatRow> PerHour)
{
    /// <summary>A movie shorter than this counts as having no usable length: a broken file can claim a few seconds, which
    /// would put it at the top.</summary>
    public const int MinMinutes = 5;
}

/// <summary>What the video files average, each version of a movie on its own, in the Library tab's groups.</summary>
public sealed record FileAverages(IReadOnlyList<FileAverage> ByResolution, IReadOnlyList<FileAverage> ByCodec);

/// <param name="Mbps">The bitrate, as the Movies page's filter sees it, or null when no file in the group has a known one.</param>
public sealed record FileAverage(string Label, long Bytes, double? Mbps);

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
        var since = MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime);
        var sceneRemovals = SceneRemovalSavings.Compute(
            removals.GroupBy(r => r.Removal.MovieId).Select(g => new TrimmedMovie(g.First().Code, g.First().MediaDurationSeconds, [.. g.Select(r => r.Removal)])),
            since,
            TopCount);

        return new StorageStatistics(
            [.. rootCounts.OrderByDescending(kv => kv.Value.Bytes).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new StatRow(kv.Key, kv.Value.Count, kv.Value.Bytes))],
            sceneRemovals,
            await ComputeDeletionsAsync(db, since, ct),
            await ComputeSpaceHogsAsync(db, ct),
            await ComputeFileAveragesAsync(db, ct),
            await ComputeGrabbedPerMonthAsync(db, ct),
            await ComputeGrabsPerIndexerAsync(db, ct));
    }

    private static async Task<DeletionSavings> ComputeDeletionsAsync(AppDbContext db, DateTime since, CancellationToken ct)
    {
        var deletions = await db.MovieFileDeletions.AsNoTracking().ToListAsync(ct);
        var moviesWithFile = deletions.Count == 0 ? [] : await db.Movies.AsNoTracking()
            .Where(m => m.LocalFileSizeBytes != null)
            .Select(m => new TrackedMovieRef(m.Id, m.Code, m.Status))
            .ToListAsync(ct);
        return DeletionSavings.Compute(deletions, moviesWithFile, since, TopCount);
    }

    private static async Task<SpaceHogs> ComputeSpaceHogsAsync(AppDbContext db, CancellationToken ct)
    {
        var movies = db.Movies.AsNoTracking()
            .Where(m => m.LocalFileSizeBytes != null)
            .Select(m => new { m.Id, m.Code, Bytes = m.LocalFileSizeBytes!.Value, m.MediaDurationSeconds });

        var biggest = await movies
            .OrderByDescending(m => m.Bytes).ThenBy(m => m.Id)
            .Take(TopCount)
            .ToListAsync(ct);
        var perHour = await movies
            .Where(m => m.MediaDurationSeconds >= SpaceHogs.MinMinutes * 60)
            .Select(m => new { m.Id, m.Code, BytesPerHour = m.Bytes * 3600.0 / m.MediaDurationSeconds!.Value })
            .OrderByDescending(m => m.BytesPerHour).ThenBy(m => m.Id)
            .Take(TopCount)
            .ToListAsync(ct);

        return new SpaceHogs(
            [.. biggest.Select(m => new StatRow(m.Code, 1, m.Bytes))],
            [.. perHour.Select(m => new StatRow(m.Code, 1, (long)m.BytesPerHour))]);
    }

    private sealed record FileSums(int? Height, string Codec, int Files, long Bytes, int FilesWithBitrate, long Kbps);

    private static async Task<FileAverages> ComputeFileAveragesAsync(AppDbContext db, CancellationToken ct)
    {
        var sums = await db.MovieFiles.AsNoTracking()
            .Where(f => f.Movie.LocalFileSizeBytes != null)
            .Select(f => new { f.Height, Codec = f.VideoCodec ?? "", f.FileSizeBytes, Kbps = f.VideoBitRateKbps ?? f.OverallBitRateKbps })
            .GroupBy(f => new { f.Height, f.Codec })
            .Select(g => new FileSums(g.Key.Height, g.Key.Codec, g.Count(), g.Sum(f => f.FileSizeBytes), g.Count(f => f.Kbps > 0), g.Sum(f => (long?)f.Kbps) ?? 0))
            .ToListAsync(ct);

        return new FileAverages(
            [.. sums.GroupBy(s => ResolutionBucket(s.Height)).OrderByDescending(g => ResolutionOrder(g.Key)).Select(ToAverage)],
            [.. sums.GroupBy(s => CodecLabel(s.Codec)).OrderByDescending(g => g.Sum(s => s.Files)).ThenBy(g => g.Key, StringComparer.Ordinal).Select(ToAverage)]);
    }

    private static FileAverage ToAverage(IGrouping<string, FileSums> files) => new(
        files.Key,
        files.Sum(s => s.Bytes) / files.Sum(s => s.Files),
        files.Sum(s => s.FilesWithBitrate) is > 0 and var known ? files.Sum(s => s.Kbps) / 1000.0 / known : null);

    // Without the torrents that were only taken over, and the grabs that left the queue before their torrent showed
    // up in qBittorrent (the sync gave up on them, or the user removed them): nothing was downloaded, and trying again
    // makes a new entry.
    private static IQueryable<TorrentDownload> Grabs(AppDbContext db) =>
        db.TorrentDownloads.AsNoTracking().Where(d => !d.AddedOutsideJavbuddy && !(d.Hash == null && d.RemovedFromClientAt != null));

    private async Task<IReadOnlyList<MonthStat>> ComputeGrabbedPerMonthAsync(AppDbContext db, CancellationToken ct)
    {
        var since = MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime);
        var months = await Grabs(db)
            .Where(d => d.GrabbedAt >= since)
            .GroupBy(d => new { d.GrabbedAt.Year, d.GrabbedAt.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count(), Bytes = g.Sum(d => d.Size) ?? 0 })
            .ToListAsync(ct);
        return MonthStat.FillGaps(since, months.Select(r => new MonthStat(new DateTime(r.Year, r.Month, 1), r.Count, r.Bytes)));
    }

    // Spelled exactly, on both providers. Prowlarr's answer can lack the indexer.
    private static async Task<IReadOnlyList<StatRow>> ComputeGrabsPerIndexerAsync(AppDbContext db, CancellationToken ct) =>
        [.. (await Grabs(db)
                .GroupBy(d => d.Indexer ?? "")
                .Select(g => new { Indexer = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Indexer) ? "Unknown" : r.Indexer)
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Label, StringComparer.Ordinal)];
}
