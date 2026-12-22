using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>One edit applied to many movies: each part left null (or empty) isn't changed.</summary>
public sealed record MovieBulkEdit(
    MovieStatus? Status = null,
    bool? IsFavorite = null,
    IReadOnlyList<int>? AddTagIds = null,
    IReadOnlyList<int>? RemoveTagIds = null);

/// <summary>Whether every part of the edit holds for the movie now. A failed movie may still have had some parts
/// applied (its status and favorite flag are saved before its tags change); <see cref="ErrorMessage"/> says what
/// didn't apply.</summary>
public sealed record MovieBulkEditResult(int MovieId, bool Success, string? ErrorMessage = null);

/// <summary><see cref="ErrorMessage"/> is set when the edit itself was refused (an unknown tag, say), in which case
/// nothing was applied and <see cref="Results"/> is empty; otherwise there's one result per distinct movie id, in
/// request order.</summary>
public sealed record MovieBulkEditOutcome(string? ErrorMessage, IReadOnlyList<MovieBulkEditResult> Results);

public interface IMovieBulkEditService
{
    /// <summary>Applies <paramref name="edit"/> to each movie. Idempotent per movie: a status or favorite flag it
    /// already has, a tag it already has as its own, or a tag it doesn't have as its own counts as done. Tags change
    /// through <see cref="ITagService"/>, as on Movie Detail. <see cref="MovieChangeNotifier"/> is told once, at the
    /// end, when anything changed.</summary>
    Task<MovieBulkEditOutcome> ApplyAsync(IReadOnlyList<int> movieIds, MovieBulkEdit edit, CancellationToken ct = default);
}

public sealed class MovieBulkEditService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITagService tags,
    MovieChangeNotifier? movieChangeNotifier = null,
    TimeProvider? timeProvider = null) : IMovieBulkEditService
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    public async Task<MovieBulkEditOutcome> ApplyAsync(IReadOnlyList<int> movieIds, MovieBulkEdit edit, CancellationToken ct = default)
    {
        var ids = movieIds.Distinct().ToList();
        var addTagIds = (edit.AddTagIds ?? []).Distinct().ToList();
        var removeTagIds = (edit.RemoveTagIds ?? []).Distinct().ToList();
        if (addTagIds.Intersect(removeTagIds).Any())
        {
            return Refused("A tag can't be both added and removed.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tagIds = addTagIds.Concat(removeTagIds).ToList();
        var knownTags = await db.Tags.AsNoTracking()
            .Where(t => tagIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, ct);
        var unknownTags = tagIds.Where(id => !knownTags.ContainsKey(id)).ToList();
        if (unknownTags.Count > 0)
        {
            return Refused($"No tag has the id {string.Join(", ", unknownTags)}.");
        }
        if (addTagIds.Select(id => knownTags[id]).FirstOrDefault(t => t.IsActorTag) is { } actorTag)
        {
            return Refused($"\"{actorTag.Name}\" is an actor tag: add it to an actor in the movie, not to the movie.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        // Both are set to a value, not flipped, so losing to another save just means setting them again.
        var (movies, changed) = await MovieConcurrency.RetryAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var loaded = await db.Movies.Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
            var anySet = false;
            foreach (var movie in loaded.Values)
            {
                if (edit.Status is { } status) anySet |= MovieFlags.SetStatus(movie, status);
                if (edit.IsFavorite is { } isFavorite) anySet |= MovieFlags.SetFavorite(movie, isFavorite, now);
            }
            if (anySet)
            {
                await db.SaveChangesAsync(ct);
            }
            return (loaded, anySet);
        });

        // The movies' own (explicit) links to the tags being added or removed; a clip-only link counts as absent.
        var ownTags = tagIds.Count == 0
            ? []
            : (await db.MovieTags.AsNoTracking()
                .Where(mt => mt.IsExplicit && movies.Keys.Contains(mt.MovieId) && tagIds.Contains(mt.TagId))
                .Select(mt => new { mt.MovieId, mt.TagId })
                .ToListAsync(ct))
                .Select(mt => (mt.MovieId, mt.TagId))
                .ToHashSet();

        var results = new List<MovieBulkEditResult>(ids.Count);
        foreach (var id in ids)
        {
            if (!movies.ContainsKey(id))
            {
                results.Add(new MovieBulkEditResult(id, false, "Movie not found."));
                continue;
            }

            var errors = new List<string>();
            foreach (var tagId in addTagIds.Where(t => !ownTags.Contains((id, t))))
            {
                var added = await tags.AddTagToMovieAsync(id, tagId, ct);
                if (added.Success) changed = true;
                else errors.Add(added.ErrorMessage ?? $"Couldn't add \"{knownTags[tagId].Name}\".");
            }
            foreach (var tagId in removeTagIds.Where(t => ownTags.Contains((id, t))))
            {
                var removed = await tags.RemoveTagFromMovieAsync(id, tagId, ct);
                if (removed.Success) changed = true;
                else errors.Add(removed.ErrorMessage ?? $"Couldn't remove \"{knownTags[tagId].Name}\".");
            }
            results.Add(errors.Count == 0 ? new MovieBulkEditResult(id, true) : new MovieBulkEditResult(id, false, string.Join(" ", errors)));
        }

        if (changed)
        {
            movieChangeNotifier?.NotifyChanged();
        }
        return new MovieBulkEditOutcome(null, results);
    }

    private static MovieBulkEditOutcome Refused(string error) => new(error, []);
}
