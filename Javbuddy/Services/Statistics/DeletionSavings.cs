using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Statistics;

/// <summary>The space freed by deleting movies that are still gone.</summary>
public sealed record DeletionSavings(long Bytes, int Movies, IReadOnlyList<StatRow> TopMovies, IReadOnlyList<MonthStat> PerMonth)
{
    /// <param name="moviesWithFile">One of these with a deletion's code means that movie was downloaded again.</param>
    /// <param name="since">The first month in <see cref="PerMonth"/> (<see cref="MonthStat.Since"/>).</param>
    public static DeletionSavings Compute(
        IEnumerable<MovieFileDeletion> deletions, IEnumerable<TrackedMovieRef> moviesWithFile, DateTime since, int topCount)
    {
        var library = new LibraryCodeIndex(moviesWithFile);
        var counted = LatestPerMovie(deletions).Where(d => library.Match(d.Code).Tracked is null).ToList();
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

    /// <summary>A movie deleted again was downloaded in between, which took back what its earlier deletion freed. Codes are
    /// the same movie's by the rule of <see cref="LibraryCodeIndex"/>.</summary>
    private static IEnumerable<MovieFileDeletion> LatestPerMovie(IEnumerable<MovieFileDeletion> deletions)
    {
        var codes = new HashSet<string>();
        var canonicalKeys = new HashSet<string>();
        foreach (var deletion in deletions.OrderByDescending(d => d.DeletedAt).ThenByDescending(d => d.Id))
        {
            var newCode = codes.Add(CodeNormalization.Normalize(deletion.Code));
            var newKey = canonicalKeys.Add(CodeNormalization.GetCanonicalKey(deletion.Code));
            if (newCode && newKey) yield return deletion;
        }
    }
}
