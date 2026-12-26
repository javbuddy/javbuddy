using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>One labelled count (and optionally a byte total) in a breakdown.</summary>
public sealed record StatRow(string Label, int Count, long Bytes = 0);

public sealed record LibraryStatistics(
    int Movies,
    int MoviesGot,
    int MoviesMissing,
    int MoviesVr,
    int MoviesFavorite,
    long TotalBytes,
    double TotalRuntimeHours,
    int Actors,
    int ActorsFavorite,
    int Tags,
    int TagsNeedingReview,
    int Scenes,
    int Highlights,
    int Apexes,
    IReadOnlyList<StatRow> ByRoot,
    IReadOnlyList<StatRow> ByResolution,
    IReadOnlyList<StatRow> ByCodec,
    IReadOnlyList<StatRow> TopTags,
    IReadOnlyList<StatRow> TopActors,
    IReadOnlyList<StatRow> AddedPerMonth,
    SceneRemovalSavings SceneRemovals);

public interface ILibraryStatisticsService
{
    Task<LibraryStatistics> GetAsync(CancellationToken ct = default);
}

/// <summary>Holds the last computed statistics for a few minutes. Singleton, because the service itself is scoped.</summary>
public sealed class LibraryStatisticsCache(TimeProvider timeProvider)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim gate = new(1, 1);
    private LibraryStatistics? value;
    private long computedAt;

    public async Task<LibraryStatistics> GetOrComputeAsync(Func<Task<LibraryStatistics>> compute, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (value is null || timeProvider.GetElapsedTime(computedAt) > Ttl)
            {
                value = await compute();
                computedAt = timeProvider.GetTimestamp();
            }
            return value;
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>Aggregates counts across movies, scenes, highlights, apexes, actors and tags for the Statistics page,
/// in SQL. The per-root breakdown reads Movie.LocalRootPath (no filesystem access), and the result is cached briefly.</summary>
public sealed class LibraryStatisticsService(IDbContextFactory<AppDbContext> dbFactory, ILibraryFolderResolver folderResolver, LibraryStatisticsCache cache, TimeProvider timeProvider) : ILibraryStatisticsService
{
    public Task<LibraryStatistics> GetAsync(CancellationToken ct = default) =>
        cache.GetOrComputeAsync(() => ComputeAsync(ct), ct);

    private async Task<LibraryStatistics> ComputeAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var movies = db.Movies.AsNoTracking();
        var local = movies.Where(m => m.LocalFileSizeBytes != null);

        // The root comes from the indexed Movie.LocalRootPath (filled in by a scan), not a filesystem lookup per
        // movie. A local movie that was never scanned since that column was added has none yet: "(unknown)".
        var rootGroups = await local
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

        var byResolution = (await local
                .GroupBy(m => m.MediaHeight)
                .Select(g => new { Height = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => ResolutionBucket(r.Height))
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => ResolutionOrder(r.Label))
            .ToList();

        var byCodec = (await local
                .GroupBy(m => m.MediaVideoCodec ?? "")
                .Select(g => new { Codec = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Codec) ? "Unknown" : r.Codec)
            .Select(g => new StatRow(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Label, StringComparer.Ordinal)
            .ToList();

        // Counted by id over the link table alone, which is much cheaper on Postgres than grouping by the joined names;
        // only the rows that make the list look up their names. Equal counts go by id, so the list is stable.
        var topTags = await db.MovieTags.AsNoTracking()
            .GroupBy(mt => mt.TagId)
            .Select(g => new { TagId = g.Key, Count = g.Count() })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .Take(TopCount)
            .Join(db.Tags, r => r.TagId, t => t.Id, (r, t) => new { r.TagId, r.Count, t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null })
            .OrderByDescending(r => r.Count).ThenBy(r => r.TagId)
            .ToListAsync(ct);

        // A placeholder isn't a known actor, so it is dropped before the cut and never takes a place in the list.
        var topActors = await db.MovieActors.AsNoTracking()
            .GroupBy(ma => ma.ActorId)
            .Select(g => new { ActorId = g.Key, Count = g.Count() })
            .Join(db.Actors.Where(a => a.PlaceholderMovieId == null), r => r.ActorId, a => a.Id, (r, a) => new { r.ActorId, r.Count, a.FirstName, a.LastName })
            .OrderByDescending(r => r.Count).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var since = new DateTime(now.Year, now.Month, 1).AddMonths(-11);
        var until = since.AddMonths(12); // a file with a future creation time must not add a 13th month
        var addedPerMonth = (await db.MovieFiles.AsNoTracking()
                .Where(f => f.FileAddedAt != null && f.FileAddedAt >= since && f.FileAddedAt < until)
                .GroupBy(f => new { f.FileAddedAt!.Value.Year, f.FileAddedAt!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .ToListAsync(ct))
            .OrderBy(r => r.Year).ThenBy(r => r.Month)
            .Select(r => new StatRow(new DateTime(r.Year, r.Month, 1).ToString("yyyy-MM"), r.Count))
            .ToList();

        // A movie without a file saves nothing, like a deleted one (whose rows went with it).
        var removals = await db.CompletedSceneRemovals.AsNoTracking()
            .Where(r => r.Movie.LocalFileSizeBytes != null)
            .Select(r => new { r.Movie.Code, r.Movie.MediaDurationSeconds, Removal = r })
            .ToListAsync(ct);
        var sceneRemovals = SceneRemovalSavings.Compute(
            removals.GroupBy(r => r.Removal.MovieId).Select(g => new TrimmedMovie(g.First().Code, g.First().MediaDurationSeconds, [.. g.Select(r => r.Removal)])),
            since,
            TopCount);

        return new LibraryStatistics(
            Movies: await movies.CountAsync(ct),
            MoviesGot: await movies.CountAsync(m => m.Status == MovieStatus.Got, ct),
            MoviesMissing: await movies.CountAsync(m => m.Status == MovieStatus.Missing, ct),
            MoviesVr: await movies.CountAsync(m => m.VrType != null && m.VrType != "", ct),
            MoviesFavorite: await movies.CountAsync(m => m.IsFavorite, ct),
            TotalBytes: rootCounts.Values.Sum(v => v.Bytes),
            TotalRuntimeHours: await local.SumAsync(m => m.MediaDurationSeconds ?? 0, ct) / 3600.0,
            Actors: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null, ct),
            ActorsFavorite: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null && a.IsFavorite, ct),
            Tags: await db.Tags.CountAsync(ct),
            TagsNeedingReview: await db.Tags.CountAsync(t => t.NeedsReview, ct),
            Scenes: await db.Scenes.CountAsync(ct),
            Highlights: await db.MovieHighlights.CountAsync(ct),
            Apexes: await db.MovieApexes.CountAsync(ct),
            ByRoot: rootCounts.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new StatRow(kv.Key, kv.Value.Count, kv.Value.Bytes)).ToList(),
            ByResolution: byResolution,
            ByCodec: byCodec,
            TopTags: topTags.Select(t => new StatRow(TagLabel.Format(t.ParentName, t.Name), t.Count)).ToList(),
            TopActors: topActors
                .Select(a => new StatRow(Actors.ActorDisplayName.Format(a.FirstName, a.LastName), a.Count))
                .ToList(),
            AddedPerMonth: addedPerMonth,
            SceneRemovals: sceneRemovals);
    }

    private const int TopCount = 10;
    private const string UnknownRoot = "(unknown)";

    public static string ResolutionBucket(int? height) => height switch
    {
        null => "Unknown",
        >= 4000 => "8K+",
        >= 2000 => "4K",
        >= 1000 => "1080p",
        >= 700 => "720p",
        _ => "SD",
    };

    private static int ResolutionOrder(string label) => label switch
    {
        "8K+" => 5,
        "4K" => 4,
        "1080p" => 3,
        "720p" => 2,
        "SD" => 1,
        _ => 0,
    };
}
