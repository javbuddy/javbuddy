using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Images;

/// <summary>The "?v=" on a movie's /image-cache poster URL: the same inputs give the
/// same short token, so an unchanged poster keeps one URL the browser paints from cache, while a
/// changed one gets a new URL rather than the browser's cached old image.</summary>
public static class PosterVersion
{
    /// <param name="cachedAt">The latest UpdatedAt of the movie's cached poster rows — rewritten by a crop.</param>
    /// <param name="coverUrl">The movie's remote cover URL — changed by a metadata refresh.</param>
    /// <param name="source">The poster file in the library folder, when the caller has it — changed by a
    /// crop or an outside edit.</param>
    public static string Compute(DateTime? cachedAt, string? coverUrl, FileInfo? source = null)
    {
        var stamp = string.Join('|',
            source is { Exists: true } ? $"{source.LastWriteTimeUtc.Ticks}-{source.Length}" : "",
            cachedAt?.Ticks.ToString(CultureInfo.InvariantCulture) ?? "",
            coverUrl ?? "");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)).AsSpan(0, 4));
    }

    /// <summary>Fills <see cref="Movie.PosterVersion"/> and <see cref="Movie.PosterBlurHash"/> on already-loaded
    /// movies with one query for all their cached posters.</summary>
    public static async Task ApplyAsync(AppDbContext db, IReadOnlyCollection<Movie> movies, CancellationToken ct = default)
    {
        var codes = movies.Select(m => m.Code).ToList();
        // Plain rows (two per movie), grouped here: with the thumbnail's hash as a subquery per code, Postgres goes through
        // the whole list of codes again for every one of them (0.6 s for the 500 movies of an actor).
        var rows = await db.CachedImages
            .Where(c => c.Role == LocalImageCacheService.RolePoster && c.Index == 0 && codes.Contains(c.Code))
            .Select(c => new { c.Code, c.Variant, c.UpdatedAt, c.BlurHash })
            .ToListAsync(ct);
        var posters = rows
            .GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (UpdatedAt: g.Max(r => r.UpdatedAt), g.FirstOrDefault(r => r.Variant == LocalImageCacheService.VariantThumb)?.BlurHash),
                StringComparer.OrdinalIgnoreCase);
        foreach (var movie in movies)
        {
            var cached = posters.TryGetValue(movie.Code, out var poster);
            movie.PosterVersion = Compute(cached ? poster.UpdatedAt : null, movie.MetaCoverUrl);
            movie.PosterBlurHash = poster.BlurHash;
        }
    }
}
