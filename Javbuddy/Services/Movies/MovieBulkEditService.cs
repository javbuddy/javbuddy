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
public sealed record MovieBulkEditResult(int MovieId, bool Success, string? ErrorMessage = null)
{
    /// <summary>Whether this edit changed the movie at all, also when another part of it failed.</summary>
    public bool Changed { get; init; }

    /// <inheritdoc cref="MovieTagsEditResult.AddedTagIds"/>
    public IReadOnlyList<int> AddedTagIds { get; init; } = [];

    /// <inheritdoc cref="MovieTagsEditResult.RemovedTagIds"/>
    public IReadOnlyList<int> RemovedTagIds { get; init; } = [];

    /// <summary><see cref="MovieFlags.StatusWarning"/>, when the edit sets a status, also one the movie already had. Null for a
    /// failed movie.</summary>
    public string? Warning { get; init; }
}

/// <summary><see cref="ErrorMessage"/> is set when the edit itself was refused (an unknown tag, say), in which case
/// nothing was applied and <see cref="Results"/> is empty; otherwise there's one result per distinct movie id, in
/// request order.</summary>
public sealed record MovieBulkEditOutcome(string? ErrorMessage, IReadOnlyList<MovieBulkEditResult> Results);

public interface IMovieBulkEditService
{
    /// <summary>Applies <paramref name="edit"/> to each movie. Idempotent per movie: a status or favorite flag it
    /// already has, a tag it already has as its own, or a tag it doesn't have as its own counts as done. Tags change
    /// through <see cref="ITagService"/>, as on Movie Detail, except that the .nfo checks run in the background.
    /// <see cref="MovieChangeNotifier"/> is told once, at the
    /// end, when anything changed.</summary>
    Task<MovieBulkEditOutcome> ApplyAsync(IReadOnlyList<int> movieIds, MovieBulkEdit edit, CancellationToken ct = default);
}

public sealed class MovieBulkEditService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITagService tags,
    MovieChangeNotifier movieChangeNotifier,
    TimeProvider time) : IMovieBulkEditService
{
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
        using var saved = new MovieSaveLog(db);
        // Both are set to a value, not flipped, so losing to another save just means setting them again.
        var movies = await MovieConcurrency.RetryAsync(async () =>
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
            return loaded;
        });

        var tagEdits = tagIds.Count == 0
            ? new Dictionary<int, MovieTagsEditResult>()
            : await tags.EditMovieTagsAsync([.. movies.Keys], addTagIds, removeTagIds, ct);

        var results = ids.Select(id =>
        {
            var tagEdit = tagEdits.GetValueOrDefault(id);
            var error = movies.ContainsKey(id) ? tagEdit?.ErrorMessage : "Movie not found.";
            return new MovieBulkEditResult(id, error is null, error)
            {
                Changed = saved.Changed(id, nameof(Movie.Status), nameof(Movie.IsFavorite)) || tagEdit is { Changed: true },
                AddedTagIds = tagEdit?.AddedTagIds ?? [],
                RemovedTagIds = tagEdit?.RemovedTagIds ?? [],
                Warning = edit.Status is not null && error is null ? MovieFlags.StatusWarning(movies[id]) : null,
            };
        }).ToList();

        if (results.Any(r => r.Changed))
        {
            movieChangeNotifier.NotifyChanged();
        }
        return new MovieBulkEditOutcome(null, results);
    }

    private static MovieBulkEditOutcome Refused(string error) => new(error, []);
}
