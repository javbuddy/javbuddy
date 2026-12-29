using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Movies;

/// <summary>The one predicate behind the header search's movies and the Movies grid's text filter.</summary>
public static class MovieTextSearch
{
    /// <summary>The id of the movie <paramref name="term"/> names when it is a whole code, matched as everywhere else
    /// (<see cref="ILibraryCodeMatcher"/>), so another zero-padding or a distributor's prefix finds it too. 0 for none.</summary>
    public static async Task<int> FindByCodeAsync(ILibraryCodeMatcher matcher, string term, CancellationToken ct) =>
        // The matcher may have to read every code in the library, which a word or half a code shouldn't cost.
        CodeNormalization.LooksLikeCode(term) ? (await matcher.MatchAsync(term, ct)).Tracked?.Id ?? 0 : 0;

    /// <summary>Movies whose code or either title contains <paramref name="term"/>, hyphens and spaces in the code
    /// ignored, and the one <see cref="FindByCodeAsync"/> found.</summary>
    public static Expression<Func<Movie, bool>> Matches(string term, int codeMatchId)
    {
        const string esc = SqlLike.EscapeChar;
        var pattern = SqlLike.Contains(term.Trim());
        var codePattern = SqlLike.Contains(CompactTerm(term));
        return m => DbText.Like(DbText.WithoutSeparators(m.Code), codePattern, esc)
            || (m.MetaTitle != null && DbText.Like(m.MetaTitle, pattern, esc))
            || (m.Title != null && DbText.Like(m.Title, pattern, esc))
            || m.Id == codeMatchId;
    }

    /// <summary>Movies whose code starts with <paramref name="term"/>, hyphens and spaces ignored.</summary>
    public static Expression<Func<Movie, bool>> CodeStartsWith(string term)
    {
        const string esc = SqlLike.EscapeChar;
        var pattern = SqlLike.StartsWith(CompactTerm(term));
        return m => DbText.Like(DbText.WithoutSeparators(m.Code), pattern, esc);
    }

    // The term as DbText.WithoutSeparators leaves a code, so every code containing the term as typed is found too. Its
    // case stays: SQLite's LIKE folds ASCII only. Nothing is left of a lone "-", and looking for "" would find every
    // movie: keep it, so that it finds no code.
    private static string CompactTerm(string term)
    {
        var compact = string.Concat(term.Where(c => c != '-' && !char.IsWhiteSpace(c)));
        return compact.Length > 0 ? compact : term.Trim();
    }
}
