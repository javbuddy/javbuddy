using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

public static class DeletedMovieHistory
{
    public static async Task RecordAsync(AppDbContext db, Movie movie, DateTime now, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(movie.Code)) return;

        var normalized = CodeNormalization.Normalize(movie.Code);
        var deleted = await db.DeletedMovies.SingleOrDefaultAsync(m => m.NormalizedCode == normalized, ct);
        if (deleted is null)
        {
            deleted = new DeletedMovie { NormalizedCode = normalized };
            db.DeletedMovies.Add(deleted);
        }

        deleted.Code = movie.Code;
        deleted.CanonicalKey = CodeNormalization.GetCanonicalKey(movie.Code);
        deleted.Title = movie.Title;
        deleted.MetaTitle = movie.MetaTitle;
        deleted.DeletedAt = now;
        deleted.PreviousStatus = movie.Status;
    }

    public static async Task ClearAsync(AppDbContext db, string code, CancellationToken ct = default)
    {
        var normalized = CodeNormalization.Normalize(code);
        var canonical = CodeNormalization.GetCanonicalKey(code);
        var deleted = await db.DeletedMovies
            .Where(m => m.NormalizedCode == normalized || m.CanonicalKey == canonical)
            .ToListAsync(ct);
        db.DeletedMovies.RemoveRange(deleted);
    }

    public static async Task<List<DeletedMovie>> GetMatchesAsync(AppDbContext db, IEnumerable<string> codes, CancellationToken ct = default)
    {
        var candidates = codes.Where(code => !string.IsNullOrWhiteSpace(code)).ToArray();
        if (candidates.Length == 0) return [];

        var normalized = candidates.Select(CodeNormalization.Normalize).Distinct().ToArray();
        var canonical = candidates.Select(CodeNormalization.GetCanonicalKey).Distinct().ToArray();
        return await db.DeletedMovies.AsNoTracking()
            .Where(m => normalized.Contains(m.NormalizedCode) || canonical.Contains(m.CanonicalKey))
            .ToListAsync(ct);
    }

    /// <summary>Works the stored keys out again and saves those an older version computed differently, so a change of
    /// <see cref="CodeNormalization.GetCanonicalKey"/> needs no migration. Changes nothing but the key.</summary>
    /// <returns>How many records were changed.</returns>
    public static async Task<int> UpdateCanonicalKeysAsync(AppDbContext db, CancellationToken ct = default)
    {
        var stored = await db.DeletedMovies.AsNoTracking().Select(m => new { m.Id, m.Code, m.CanonicalKey }).ToListAsync(ct);
        var outdated = stored
            .Where(m => !string.IsNullOrWhiteSpace(m.Code))
            .Select(m => (m.Id, m.CanonicalKey, Key: CodeNormalization.GetCanonicalKey(m.Code)))
            .Where(m => m.CanonicalKey != m.Key)
            .ToList();
        foreach (var (id, oldKey, key) in outdated)
        {
            // Only the key is written: the rest of the record wasn't read.
            var record = new DeletedMovie { Id = id, CanonicalKey = oldKey };
            db.DeletedMovies.Attach(record);
            record.CanonicalKey = key;
        }
        await db.SaveChangesAsync(ct);
        return outdated.Count;
    }
}
