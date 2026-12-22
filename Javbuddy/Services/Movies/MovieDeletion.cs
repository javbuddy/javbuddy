using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;

namespace Javbuddy.Services.Movies;

/// <summary>Deleting a tracked movie, shared by <see cref="MovieService"/> and <see cref="MovieCleanupService"/>. Each of
/// them loads the movie and answers for one that's already gone in its own way.</summary>
public static class MovieDeletion
{
    public const string LocalLibraryUnavailable = "The local library isn't available.";

    /// <summary>Deletes a movie tracked by <paramref name="db"/>: with <paramref name="deleteFiles"/> its folder first
    /// (<see cref="MovieFolderDeletion"/>), so that when the folder is refused or can't be deleted the record stays; then
    /// the deletion history, its unidentified performers' images and the record itself.</summary>
    public static async Task<OperationResult> DeleteAsync(
        AppDbContext db,
        Movie movie,
        bool deleteFiles,
        ILocalLibraryClient? localLibraryClient,
        IActorImageCacheService? actorImageCache,
        IActorPhotoService? actorPhotos,
        MovieChangeNotifier? movieChangeNotifier,
        CancellationToken ct = default)
    {
        if (deleteFiles)
        {
            if (localLibraryClient is null) return OperationResult.Fail(LocalLibraryUnavailable);
            if (await MovieFolderDeletion.DeleteAsync(localLibraryClient, db, movie.Id, movie.Code, ct) is { } error) return OperationResult.Fail(error);
        }

        await DeletedMovieHistory.RecordAsync(db, movie, ct);
        await PlaceholderActorCleanup.DeleteImagesAsync(db, movie.Id, actorImageCache, actorPhotos, ct);
        db.Movies.Remove(movie);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();
        return OperationResult.Ok();
    }
}
