using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;

namespace Javbuddy.Services.Movies;

/// <summary>Deleting a tracked movie, shared by <see cref="MovieService"/> and <see cref="MovieCleanupService"/>. Each of
/// them loads the movie and answers for one that's already gone in its own way.</summary>
public static class MovieDeletion
{
    /// <summary>Deletes a movie tracked by <paramref name="db"/>: with <paramref name="deleteFiles"/> its folder first
    /// (<see cref="MovieFolderDeletion"/>), so that when the folder is refused or can't be deleted the record stays; then
    /// the deletion history, its unidentified performers' images, the record itself and its stored cover crop.
    /// Takes the clock, not a time: the deletion is stamped after the folder is gone, which can take a while.</summary>
    public static async Task<OperationResult> DeleteAsync(
        AppDbContext db,
        Movie movie,
        bool deleteFiles,
        ILibraryFolderResolver folderResolver,
        IActorImageCacheService actorImageCache,
        IActorPhotoService actorPhotos,
        IMovieCoverCropCache coverCrops,
        MovieChangeNotifier movieChangeNotifier,
        DatabaseMaintenanceGate maintenanceGate,
        TimeProvider timeProvider,
        CancellationToken ct = default)
    {
        // Refused before the folder goes when its record couldn't be deleted after it.
        using var access = deleteFiles ? maintenanceGate.EnterSharedOrThrow() : null;
        if (deleteFiles && await MovieFolderDeletion.DeleteAsync(folderResolver, db, movie.Id, movie.Code, ct) is { } error)
        {
            return OperationResult.Fail(error);
        }

        await DeletedMovieHistory.RecordAsync(db, movie, timeProvider.GetUtcNow().UtcDateTime, ct);
        await PlaceholderActorCleanup.DeleteImagesAsync(db, movie.Id, actorImageCache, actorPhotos, ct);
        db.Movies.Remove(movie);
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrWhiteSpace(movie.Code)) await coverCrops.DeleteAsync(movie.Code);
        movieChangeNotifier.NotifyChanged();
        return OperationResult.Ok();
    }
}
