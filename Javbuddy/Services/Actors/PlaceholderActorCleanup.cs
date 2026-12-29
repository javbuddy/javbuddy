using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <summary>Removes the portraits and gallery photos of a movie's unidentified performers with the movie. Their
/// rows go with the movie (cascade), but portraits aren't tied to an actor by a foreign key, and no file goes by itself, so
/// they would otherwise stay on disk until the scheduled cache cleanup found them.</summary>
public static class PlaceholderActorCleanup
{
    /// <summary>Call this in the transaction that deletes the movie, once it holds the lock on the movie's row, so that no
    /// merge can hand the images to another actor any more. It marks the portraits' rows as deleted on
    /// <paramref name="db"/>. The returned function deletes the files; call it once the delete is committed.</summary>
    public static async Task<Func<Task>> RemoveImagesAsync(
        AppDbContext db, int movieId, IActorImageCacheService images, IActorPhotoService photos, CancellationToken ct = default)
    {
        var placeholderIds = await db.Actors
            .Where(actor => actor.PlaceholderMovieId == movieId)
            .Select(actor => actor.Id)
            .ToListAsync(ct);
        var files = new List<(IReadOnlyList<ActorPhoto> Photos, DiscardedActorImages Portraits)>();
        foreach (var actorId in placeholderIds)
        {
            files.Add((await photos.ListForDeletionAsync(db, actorId, ct), await images.RemoveAllForActorAsync(db, actorId, ct)));
        }

        return async () =>
        {
            foreach (var actor in files)
            {
                await photos.DeleteFilesAsync(actor.Photos);
                await images.DeleteFilesAsync(actor.Portraits);
            }
        };
    }
}
