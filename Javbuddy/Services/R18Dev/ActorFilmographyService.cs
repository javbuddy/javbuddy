using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.R18Dev;

public sealed record ActorFilmographyResult(bool DumpAvailable, int LinkedMovieCount, IReadOnlyList<R18DevReleaseRow> Rows)
{
    /// <inheritdoc cref="R18DevFilmographyResult.GuessedFrom"/>
    public IReadOnlyList<string> GuessedFrom { get; init; } = [];
}

public interface IActorFilmographyService
{
    /// <summary>The actor's r18.dev filmography, each release marked Got / Wanted / Untracked
    /// against the local library (exact normalized code first, then canonical key).</summary>
    Task<ActorFilmographyResult> GetFilmographyAsync(int actorId, string displayName, string? r18DevName, CancellationToken ct = default);
}

/// <summary>Backs the actor Missing page: joins the sidecar dump store (which can't see the main
/// database) with the local library.</summary>
public sealed class ActorFilmographyService(IDbContextFactory<AppDbContext> dbFactory, IR18DevDumpStore dumpStore) : IActorFilmographyService
{
    public async Task<ActorFilmographyResult> GetFilmographyAsync(int actorId, string displayName, string? r18DevName, CancellationToken ct = default)
    {
        List<string> linkedCodes;
        R18DevActorNames names;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            linkedCodes = await db.MovieActors
                .Where(link => link.ActorId == actorId)
                .Select(link => link.Movie.Code)
                .ToListAsync(ct);
            var known = await db.Actors
                .Where(actor => actor.Id == actorId)
                .AsSingleQuery()
                .Select(actor => new { actor.JapaneseNameKanji, actor.JapaneseNameKana, Aliases = actor.Aliases.Select(a => a.Name).ToList() })
                .FirstOrDefaultAsync(ct);
            names = new R18DevActorNames(displayName, known?.JapaneseNameKanji, known?.JapaneseNameKana, known?.Aliases ?? []);
        }

        var result = await dumpStore.GetFilmographyForActorAsync(linkedCodes, names, r18DevName, ct);
        if (!result.DumpAvailable)
        {
            return new ActorFilmographyResult(false, linkedCodes.Count, Array.Empty<R18DevReleaseRow>());
        }

        List<Movie> localMovies;
        List<DeletedMovie> deletedMovies;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            localMovies = await db.Movies
                .AsNoTracking()
                .Select(m => new Movie { Code = m.Code, Status = m.Status })
                .ToListAsync(ct);
            deletedMovies = await DeletedMovieHistory.GetMatchesAsync(db, result.Movies.Select(m => m.DvdId), ct);
        }

        return new ActorFilmographyResult(true, linkedCodes.Count, R18DevReleaseMatcher.Classify(result.Movies, localMovies, deletedMovies))
        {
            GuessedFrom = result.GuessedFrom
        };
    }
}
