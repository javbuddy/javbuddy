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

/// <summary>A search's first matches and how many movies and actors match in all.</summary>
public sealed record CountedSearchResults(SearchResults Found, int MovieTotal, int ActorTotal);

public interface ISearchService
{
    /// <summary>Movies by code or title (<see cref="MovieTextSearch"/>) and actors by any of their names
    /// (<see cref="ActorSearch"/>). The movie whose code was typed comes first, then codes and names starting with the
    /// term. Backs the header search box's live dropdown.</summary>
    Task<SearchResults> SearchAsync(string term, int limit = 6, CancellationToken ct = default);

    /// <summary><see cref="SearchAsync"/>, and how many movies and actors match without the limit. Apart from it, so that
    /// the dropdown doesn't count at every keystroke.</summary>
    Task<CountedSearchResults> SearchAndCountAsync(string term, int limit, CancellationToken ct = default);
}

public sealed class SearchService(IDbContextFactory<AppDbContext> dbFactory, ILibraryCodeMatcher codeMatcher) : ISearchService
{
    public async Task<SearchResults> SearchAsync(string term, int limit = 6, CancellationToken ct = default) =>
        (await FindAsync(term, limit, count: false, ct)).Found;

    public Task<CountedSearchResults> SearchAndCountAsync(string term, int limit, CancellationToken ct = default) =>
        FindAsync(term, limit, count: true, ct);

    // Without count, a total is only the number of matches found.
    private async Task<CountedSearchResults> FindAsync(string term, int limit, bool count, CancellationToken ct)
    {
        term = term.Trim();
        var codeMatchId = await MovieTextSearch.FindByCodeAsync(codeMatcher, term, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // % and _ in what was typed are literal characters, not wildcards.
        var startsWith = SqlLike.StartsWith(term);
        const string esc = SqlLike.EscapeChar;

        // A movie without a code has no page to link to.
        var movies = db.Movies
            .AsNoTracking()
            .Where(m => !string.IsNullOrWhiteSpace(m.Code))
            .Where(MovieTextSearch.Matches(term, codeMatchId));
        var matches = await movies
            .OrderByDescending(m => m.Id == codeMatchId)
            .ThenByDescending(MovieTextSearch.CodeStartsWith(term))
            .ThenBy(m => m.Code)
            .Take(limit)
            .ToListAsync(ct);
        // Same poster versions as the Movies grid, so a cropped cover isn't the browser's cached old one.
        await PosterVersion.ApplyAsync(db, matches, ct);

        // An unidentified placeholder is shown on its own movie only, not found by search.
        var actors = db.Actors
            .Where(a => a.PlaceholderMovieId == null)
            .Where(ActorSearch.Matches(term));
        var actorMatches = await actors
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

        // Fewer than the limit are all there are.
        var movieTotal = count && matches.Count >= limit ? await movies.CountAsync(ct) : matches.Count;
        var actorTotal = count && actorMatches.Count >= limit ? await actors.CountAsync(ct) : actorMatches.Count;
        return new CountedSearchResults(new SearchResults(matches, actorMatches), movieTotal, actorTotal);
    }
}
