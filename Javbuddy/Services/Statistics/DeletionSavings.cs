using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Statistics;

/// <summary>The space freed by deleting movies that are still gone.</summary>
public sealed record DeletionSavings(long Bytes, int Movies, IReadOnlyList<StatRow> TopMovies, IReadOnlyList<MonthStat> PerMonth)
{
    /// <param name="codesWithFile">The codes of the movies that have a file. A deleted movie among them was downloaded again.</param>
    /// <param name="since">The first month in <see cref="PerMonth"/> (<see cref="MonthStat.Since"/>).</param>
    public static DeletionSavings Compute(
        IEnumerable<MovieFileDeletion> deletions, IEnumerable<string> codesWithFile, DateTime since, int topCount)
    {
        var library = codesWithFile.Select(MovieKey).ToHashSet();
        // Only a movie's latest deletion: it was downloaded in between, which took back what the earlier one freed.
        var counted = deletions
            .GroupBy(d => MovieKey(d.Code))
            .Where(g => !library.Contains(g.Key))
            .Select(g => g.OrderByDescending(d => d.DeletedAt).ThenByDescending(d => d.Id).First())
            .ToList();
        return new DeletionSavings(
            counted.Sum(d => d.FreedBytes),
            counted.Count,
            [.. counted
                .Select(d => new StatRow(d.Code, 1, d.FreedBytes))
                .OrderByDescending(r => r.Bytes).ThenBy(r => r.Label, StringComparer.Ordinal)
                .Take(topCount)],
            MonthStat.FillGaps(since, counted
                .Where(d => d.DeletedAt >= since)
                .GroupBy(d => new DateTime(d.DeletedAt.Year, d.DeletedAt.Month, 1))
                .Select(g => new MonthStat(g.Key, g.Count(), g.Sum(d => d.FreedBytes)))));
    }

    // Only the spelling may differ. LibraryCodeIndex would also match distributor variants, but it takes codes with two
    // numbers, like "HEYDOUGA-4017-123" and "HEYDOUGA-4017-456", for the same movie.
    private static string MovieKey(string code) => CodeNormalization.GetZeroPaddingToleranceKey(code) ?? CodeNormalization.Normalize(code);
}
