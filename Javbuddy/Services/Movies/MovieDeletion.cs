using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Deleting a tracked movie, shared by <see cref="MovieService"/> and <see cref="MovieCleanupService"/>.</summary>
public static class MovieDeletion
{
    /// <summary>Deletes a movie: with <paramref name="deleteFiles"/> its folder first
    /// (<see cref="MovieFolderDeletion"/>), so that when the folder is refused or can't be deleted the record stays; then
    /// the deletion history, what its watch history keeps of it (<see cref="PlaybackDetails"/>), the space it freed (<see cref="MovieFileDeletion"/>), its unidentified performers' images, the
    /// record itself and its stored cover crop. The database deletes the downloads grabbed for the movie with its record, running
    /// ones too, with their place in the sort queue and their pack's other movies; the torrents stay in qBittorrent, untracked.
    /// Takes the clock, not a time: the deletion is stamped after the folder is gone, which can take a while.</summary>
    /// <param name="whenGone">The answer for a movie that doesn't exist any more.</param>
    public static Task<OperationResult> DeleteAsync(
        IDbContextFactory<AppDbContext> dbFactory,
        int movieId,
        bool deleteFiles,
        OperationResult whenGone,
        ILibraryFolderResolver folderResolver,
        IActorImageCacheService actorImageCache,
        IActorPhotoService actorPhotos,
        IMovieCoverCropCache coverCrops,
        MovieChangeNotifier movieChangeNotifier,
        DatabaseMaintenanceGate maintenanceGate,
        TimeProvider timeProvider,
        CancellationToken ct = default)
    {
        // Kept across the attempts: when the save loses to another one, the next attempt must not look for the folder again.
        // It is gone, and the search could settle on another folder with a similar name.
        long? freedBytes = null;
        return MovieConcurrency.RunAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var movie = await db.Movies.FindAsync([movieId], ct);
            if (movie is null) return whenGone;

            // Refused before the folder goes when its record couldn't be deleted after it.
            using var access = deleteFiles ? maintenanceGate.EnterSharedOrThrow() : null;
            if (deleteFiles && freedBytes is null)
            {
                var (freed, error) = await MovieFolderDeletion.DeleteAsync(folderResolver, db, movie.Id, movie.Code, ct);
                if (error is not null) return OperationResult.Fail(error);
                freedBytes = freed;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            await DeletedMovieHistory.RecordAsync(db, movie, now, ct);
            if (freedBytes is > 0 and var bytes) db.MovieFileDeletions.Add(new MovieFileDeletion { Code = movie.Code, FreedBytes = bytes, DeletedAt = now });
            // Before the transaction: it saves through contexts of its own, which on SQLite would wait for this one.
            await PlaceholderActorCleanup.DeleteImagesAsync(db, movie.Id, actorImageCache, actorPhotos, ct);
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                // Locks the movie's row before its playbacks', as deleting one of its clips does: the other way round, each
                // could hold what the other needs on Postgres.
                await ClipActorStale.MarkAsync(db, movie.Id, ct);
                await PlaybackDetails.KeepMovieAsync(db, movie, ct);
                db.Movies.Remove(movie);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            if (!string.IsNullOrWhiteSpace(movie.Code)) await coverCrops.DeleteAsync(movie.Code);
            movieChangeNotifier.NotifyChanged();
            return OperationResult.Ok();
        });
    }
}
