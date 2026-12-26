using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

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
    int Apexes);

public sealed partial class LibraryStatisticsService
{
    private static async Task<OverviewStatistics> ComputeOverviewAsync(AppDbContext db, CancellationToken ct)
    {
        var movies = db.Movies.AsNoTracking();
        var local = movies.Where(m => m.LocalFileSizeBytes != null);

        return new OverviewStatistics(
            Movies: await movies.CountAsync(ct),
            MoviesGot: await movies.CountAsync(m => m.Status == MovieStatus.Got, ct),
            MoviesMissing: await movies.CountAsync(m => m.Status == MovieStatus.Missing, ct),
            MoviesVr: await movies.CountAsync(m => m.VrType != null && m.VrType != "", ct),
            MoviesFavorite: await movies.CountAsync(m => m.IsFavorite, ct),
            TotalBytes: await local.SumAsync(m => m.LocalFileSizeBytes!.Value, ct),
            TotalRuntimeHours: await local.SumAsync(m => m.MediaDurationSeconds ?? 0, ct) / 3600.0,
            Actors: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null, ct),
            ActorsFavorite: await db.Actors.CountAsync(a => a.PlaceholderMovieId == null && a.IsFavorite, ct),
            Tags: await db.Tags.CountAsync(ct),
            TagsNeedingReview: await db.Tags.CountAsync(t => t.NeedsReview, ct),
            Scenes: await db.Scenes.CountAsync(ct),
            Highlights: await db.MovieHighlights.CountAsync(ct),
            Apexes: await db.MovieApexes.CountAsync(ct));
    }
}
