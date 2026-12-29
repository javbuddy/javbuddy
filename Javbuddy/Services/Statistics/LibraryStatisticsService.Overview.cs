using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <param name="LocalMovies">The movies with a file.</param>
/// <param name="Growth">The library's size and its movies with a file at the end of each month, up to now.</param>
/// <param name="SceneCoverage">How many of the <paramref name="LocalMovies"/> have scenes, highlights, apexes or none of them.</param>
public sealed record OverviewStatistics(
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
    int LocalMovies,
    IReadOnlyList<MonthStat> Growth,
    IReadOnlyList<StatRow> SceneCoverage);

public sealed partial class LibraryStatisticsService
{
    /// <summary>How far back <see cref="OverviewStatistics.Growth"/> goes; what was added before is in its first month.</summary>
    private const int GrowthMonths = 120;

    private async Task<OverviewStatistics> ComputeOverviewAsync(AppDbContext db, CancellationToken ct)
    {
        var movies = db.Movies.AsNoTracking();
        var local = movies.Where(m => m.LocalFileSizeBytes != null);
        var totalBytes = await local.SumAsync(m => m.LocalFileSizeBytes!.Value, ct);
        var localMovies = await local.CountAsync(ct);

        return new OverviewStatistics(
            Movies: await movies.CountAsync(ct),
            MoviesGot: await movies.CountAsync(m => m.Status == MovieStatus.Got, ct),
            MoviesMissing: await movies.CountAsync(m => m.Status == MovieStatus.Missing, ct),
            MoviesVr: await movies.CountAsync(m => m.VrType != null && m.VrType != "", ct),
            MoviesFavorite: await movies.CountAsync(m => m.IsFavorite, ct),
            TotalBytes: totalBytes,
            TotalRuntimeHours: await local.SumAsync(m => m.MediaDurationSeconds ?? 0, ct) / 3600.0,
            Actors: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null, ct),
            ActorsFavorite: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null && a.IsFavorite, ct),
            Tags: await db.Tags.CountAsync(ct),
            TagsNeedingReview: await db.Tags.CountAsync(t => t.NeedsReview, ct),
            Scenes: await db.Scenes.CountAsync(ct),
            Highlights: await db.MovieHighlights.CountAsync(ct),
            Apexes: await db.MovieApexes.CountAsync(ct),
            LocalMovies: localMovies,
            Growth: await ComputeGrowthAsync(db, local, localMovies, totalBytes, ct),
            SceneCoverage:
            [
                new("Scenes", await local.CountAsync(m => m.Scenes.Any(), ct)),
                new("Highlights", await local.CountAsync(m => m.Highlights.Any(), ct)),
                new("Apexes", await local.CountAsync(m => m.Apexes.Any(), ct)),
                new("None of them", await local.CountAsync(m => !m.Scenes.Any() && !m.Highlights.Any() && !m.Apexes.Any(), ct)),
            ]);
    }

    private async Task<IReadOnlyList<MonthStat>> ComputeGrowthAsync(AppDbContext db, IQueryable<Movie> local, int localMovies, long totalBytes, CancellationToken ct)
    {
        if (localMovies == 0) return [];

        var files = await db.MovieFiles.AsNoTracking()
            .Where(f => f.Movie.LocalFileSizeBytes != null && f.FileAddedAt != null)
            .Select(f => new { AddedAt = f.FileAddedAt!.Value, f.FileSizeBytes })
            .ToListAsync(ct);
        // The movie's own date, which replacing its file doesn't change.
        var movies = await local.Where(m => m.FileAddedAt != null).Select(m => m.FileAddedAt!.Value).ToListAsync(ct);
        var zone = timeProvider.LocalTimeZone;
        List<MonthStat> added =
        [
            .. MonthStat.PerMonth(files, f => f.AddedAt, f => f.FileSizeBytes, zone).Select(m => m with { Count = 0 }),
            .. MonthStat.PerMonth(movies, at => at, _ => 0, zone),
        ];

        var last = MonthStat.MonthOf(LocalNow);
        var first = added.Select(m => m.Month).Append(last).Min();
        if (first < last.AddMonths(1 - GrowthMonths)) first = last.AddMonths(1 - GrowthMonths);

        // Whatever has no date is there from the start, so the line ends at the library as it is now. A file with a future
        // creation time counts as added this month.
        var count = localMovies - added.Sum(m => m.Count);
        var size = totalBytes - added.Sum(m => m.Bytes);
        var byMonth = added.ToLookup(m => m.Month < first ? first : m.Month > last ? last : m.Month);
        var growth = new List<MonthStat>();
        for (var month = first; month <= last; month = month.AddMonths(1))
        {
            count += byMonth[month].Sum(m => m.Count);
            size += byMonth[month].Sum(m => m.Bytes);
            growth.Add(new MonthStat(month, count, size));
        }
        return growth;
    }
}
