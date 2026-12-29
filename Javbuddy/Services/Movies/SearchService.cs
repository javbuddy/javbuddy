using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

public sealed record ActorSearchResult(int Id, string FirstName, string? LastName, bool HasImage)
{
    public string DisplayName => ActorDisplayName.Format(FirstName, LastName);
}

public sealed record SearchResults(List<Movie> Movies, List<ActorSearchResult> Actors);

public interface ISearchService
{
    /// <summary>Movies by code or title (<see cref="MovieTextSearch"/>) and actors by any of their names
    /// (<see cref="ActorSearch"/>). The movie whose code was typed comes first, then codes and names starting with the
    /// term. Backs the header search box's live dropdown.</summary>
    Task<SearchResults> SearchAsync(string term, int limit = 6, CancellationToken ct = default);
}

public sealed class SearchService(IDbContextFactory<AppDbContext> dbFactory, ILibraryCodeMatcher codeMatcher) : ISearchService
{
    public async Task<SearchResults> SearchAsync(string term, int limit = 6, CancellationToken ct = default)
    {
        term = term.Trim();
        var codeMatchId = await MovieTextSearch.FindByCodeAsync(codeMatcher, term, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // % and _ in what was typed are literal characters, not wildcards.
        var startsWith = SqlLike.StartsWith(term);
        const string esc = SqlLike.EscapeChar;

        var matches = await db.Movies
            .AsNoTracking()
            .Where(MovieTextSearch.Matches(term, codeMatchId))
            .OrderByDescending(m => m.Id == codeMatchId)
            .ThenByDescending(MovieTextSearch.CodeStartsWith(term))
            .ThenBy(m => m.Code)
            .Take(limit)
            .ToListAsync(ct);
        // Same poster versions as the Movies grid, so a cropped cover isn't the browser's cached old one.
        await PosterVersion.ApplyAsync(db, matches, ct);

        // An unidentified placeholder is shown on its own movie only, not found by search.
        var actorMatches = await db.Actors
            .Where(a => a.PlaceholderMovieId == null)
            .Where(ActorSearch.Matches(term))
            .OrderByDescending(a => DbText.Like(a.FirstName, startsWith, esc)
                                  || (a.LastName != null
                                      && (DbText.Like(a.LastName + " " + a.FirstName, startsWith, esc)
                                          || DbText.Like(a.FirstName + " " + a.LastName, startsWith, esc))))
            .ThenBy(a => a.LastName)
            .ThenBy(a => a.FirstName)
            .Select(a => new ActorSearchResult(
                a.Id,
                a.FirstName,
                a.LastName,
                db.ActorImages.Any(ai => ai.ActorId == a.Id && ai.Variant == "thumb")))
            .Take(limit)
            .ToListAsync(ct);

        return new SearchResults(matches, actorMatches);
    }
}
