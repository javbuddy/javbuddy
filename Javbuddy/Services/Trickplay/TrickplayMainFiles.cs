using Javbuddy.Data;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Trickplay;

/// <summary>A movie's main video file as trickplay sees it: the MovieFile row MovieVideoFiles would
/// stream (the primary version, else the first by case-insensitive name) and its probe data.</summary>
public sealed record TrickplayMainFile(int MovieId, string Code, string? FileName, double? DurationSeconds, int? Width, int? Height, string? VrType, bool VrTypePinned)
{
    /// <summary>The eye its thumbnails show.</summary>
    public EyeCrop Crop => EyeCrops.For(VrType, VrTypePinned, Width, Height);

    /// <summary>Null until the file has been probed (see TrickplayIdentity.For).</summary>
    public string? Identity => FileName is null ? null : TrickplayIdentity.For(FileName, DurationSeconds, Width, Height, Crop);
}

public static class TrickplayMainFiles
{
    public static async Task<TrickplayMainFile?> LoadAsync(AppDbContext db, int movieId, CancellationToken ct = default) =>
        (await LoadAsync(db, db.Movies.Where(m => m.Id == movieId), ct)).FirstOrDefault();

    /// <summary>The main files of several movies at once (a movie without a code is left out).</summary>
    public static Task<List<TrickplayMainFile>> LoadAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct = default) =>
        LoadAsync(db, db.Movies.Where(m => movieIds.Contains(m.Id)), ct);

    /// <summary>One version of a movie in the same shape, for a player showing that version; null when
    /// the file isn't the movie's.</summary>
    public static Task<TrickplayMainFile?> LoadVersionAsync(AppDbContext db, int movieId, int fileId, CancellationToken ct = default) =>
        db.MovieFiles.AsNoTracking()
            .Where(f => f.Id == fileId && f.MovieId == movieId && f.Movie.Code != "")
            .Select(f => new TrickplayMainFile(f.MovieId, f.Movie.Code, f.FileName, f.DurationSeconds, f.Width, f.Height, f.VrType, f.VrTypePinned))
            .FirstOrDefaultAsync(ct);

    /// <summary>Every movie with a local video file, for the backfill.</summary>
    public static Task<List<TrickplayMainFile>> LoadAllWithLocalVideoAsync(AppDbContext db, CancellationToken ct = default) =>
        LoadAsync(db, db.Movies.Where(m => m.LocalFileSizeBytes != null), ct);

    private static async Task<List<TrickplayMainFile>> LoadAsync(AppDbContext db, IQueryable<Models.Movie> movies, CancellationToken ct)
    {
        var rows = await movies.AsNoTracking()
            .Where(m => m.Code != "")
            .AsSingleQuery()
            .Select(m => new
            {
                m.Id,
                m.Code,
                Files = m.MovieFiles.Select(f => new { f.FileName, f.IsPrimary, f.DurationSeconds, f.Width, f.Height, f.VrType, f.VrTypePinned }).ToList(),
            })
            .ToListAsync(ct);

        return rows.Select(m =>
        {
            var main = m.Files.MainFirst(f => f.IsPrimary, f => f.FileName).FirstOrDefault();
            return new TrickplayMainFile(m.Id, m.Code, main?.FileName, main?.DurationSeconds, main?.Width, main?.Height, main?.VrType, main?.VrTypePinned ?? false);
        }).ToList();
    }
}
