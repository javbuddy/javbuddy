using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.VideoRepair;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Deleting a tracked movie, shared by <see cref="MovieService"/> and <see cref="MovieCleanupService"/>.</summary>
public static class MovieDeletion
{
    /// <summary>Deletes a movie: with <paramref name="deleteFiles"/> its folder first
    /// (<see cref="MovieFolderDeletion"/>), so that when the folder is refused, can't be deleted or has a video being rewritten
    /// in it (<see cref="VideoFileJobs.BlocksDelete"/>) the record stays; then
    /// the deletion history, what its watch history keeps of it (<see cref="PlaybackDetails"/>), the space it freed (<see cref="MovieFileDeletion"/>), the record itself
    /// and, once that is saved, its unidentified performers' images and its stored cover crop. The database deletes the downloads grabbed for the movie with its record, running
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
        IVideoRepairJobTracker videoJobs,
        TimeProvider timeProvider,
        CancellationToken ct = default)
    {
        // Kept across the attempts: when the save loses to another one, the next attempt must not look for the folder again.
        // It is gone, and the search could settle on another folder with a similar name.
        long? freedBytes = null;
        // Also kept: once the folder is gone, the caller can't cancel any more, because the record has to go too. Nor from the
        // save on: one cancelled during the commit may have gone through, and the images would then stay behind.
        var stepCt = ct;
        return MovieConcurrency.RunAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(stepCt);
            var movie = await db.Movies.FindAsync([movieId], stepCt);
            if (movie is null) return whenGone;

            // Refused before the folder goes when its record couldn't be deleted after it.
            using var access = deleteFiles ? maintenanceGate.EnterSharedOrThrow() : null;
            if (deleteFiles && freedBytes is null)
            {
                if (VideoFileJobs.BlocksDelete(videoJobs, movie.Id) is { } running) return OperationResult.Fail(running);
                var (freed, error) = await MovieFolderDeletion.DeleteAsync(folderResolver, db, movie.Id, movie.Code, ct);
                if (error is not null) return OperationResult.Fail(error);
                freedBytes = freed;
                stepCt = CancellationToken.None;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            await DeletedMovieHistory.RecordAsync(db, movie, now, stepCt);
            if (freedBytes is > 0 and var bytes) db.MovieFileDeletions.Add(new MovieFileDeletion { Code = movie.Code, FreedBytes = bytes, DeletedAt = now });
            stepCt = CancellationToken.None;
            Func<Task> deletePerformerImages;
            await using (var transaction = await db.Database.BeginTransactionAsync(stepCt))
            {
                // Locks the movie's row before its playbacks', as deleting one of its clips does: the other way round, each
                // could hold what the other needs on Postgres.
                await ClipActorStale.MarkAsync(db, movie.Id, stepCt);
                // Only under that lock: merging a performer into an actor changes the movie too, so one that got in before is seen
                // here, its images now the actor's, and a later one finds the movie gone.
                deletePerformerImages = await PlaceholderActorCleanup.RemoveImagesAsync(db, movie.Id, actorImageCache, actorPhotos, stepCt);
                await PlaybackDetails.KeepMovieAsync(db, movie, stepCt);
                db.Movies.Remove(movie);
                await db.SaveChangesAsync(stepCt);
                await transaction.CommitAsync(stepCt);
            }
            // Only now: a delete that fails, or starts over, must not have lost them.
            await deletePerformerImages();
            if (!string.IsNullOrWhiteSpace(movie.Code)) await coverCrops.DeleteAsync(movie.Code);
            movieChangeNotifier.NotifyChanged();
            return OperationResult.Ok();
        });
    }
}
