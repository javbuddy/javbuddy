using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>The metadata editor modal's edit model for MovieService.UpdateMetadataAsync — every
/// core movie field it's allowed to edit (README's "Non-goals": no MediaInfo-probed technical
/// fields, no external integration IDs). Saving only ever updates the DB — never the local .nfo
/// directly — so <see cref="Title"/> (Javbuddy-only, no .nfo counterpart at all) isn't
/// functionally different from the rest here (as is <see cref="ContentType"/>, where null leaves it unchanged); what differs is that the other eight feed
/// NfoSyncService's .nfo-drift check (CheckMovieMetadataConflictAsync), surfacing a "Resolve .nfo
/// Conflict" the user reviews as a diff and applies (or not) themselves, the same way the cast
/// editing and the tag editing already work. Movie.Notes isn't edited here, so saving
/// leaves it untouched.</summary>
public sealed record MovieMetadataUpdate(
    string? Title,
    string? MetaTitle,
    string? MetaOriginalTitle,
    DateTime? MetaReleaseDate,
    string? MetaStudio,
    string? MetaLabel,
    string? MetaSeries,
    string? MetaDirector,
    string? MetaDescription,
    MovieContentType? ContentType = null);

/// <summary>Result of FetchJavinizerMetadataAsync — the "Refresh with Javinizer" field picker's
/// fetch step, which makes no DB changes; <see cref="Scraped"/> is held in memory by the
/// caller for review until the user confirms which fields to apply via
/// ApplyJavinizerMetadataAsync. <see cref="Actresses"/> is the scraped cast as applying it would
/// store it (tracked actors' aliases resolved to their main name), so the preview compares like with like.
/// <see cref="NotConfigured"/> marks a failure because javinizer-go has no base URL and token, as opposed to a
/// scrape that failed or found nothing.</summary>
public sealed record MovieMetadataFetchResult(bool Success, string? ErrorMessage = null, MovieViewDto? Scraped = null, string? Actresses = null, bool NotConfigured = false);

/// <summary>The rules a movie's status and favorite flag follow however they're set (a toggle, a setter, a bulk
/// edit). Each returns whether anything changed.</summary>
public static class MovieFlags
{
    public static bool SetStatus(Movie movie, MovieStatus status)
    {
        if (movie.Status == status) return false;
        movie.Status = status;
        return true;
    }

    /// <summary>Stamps <c>FavoritedAt</c> when the movie becomes a favorite and clears it when it stops being one; an
    /// unchanged flag keeps its stamp.</summary>
    public static bool SetFavorite(Movie movie, bool isFavorite, DateTime utcNow)
    {
        if (movie.IsFavorite == isFavorite) return false;
        movie.IsFavorite = isFavorite;
        movie.FavoritedAt = isFavorite ? utcNow : null;
        return true;
    }
}

/// <summary>One file in a movie's folder, as listed by the Delete dialog's "Delete files from disk"
/// preview. <see cref="RelativePath"/> is relative to the movie folder.</summary>
public sealed record MovieFolderFile(string RelativePath, long SizeBytes);

/// <summary>What deleting a movie's files from disk would remove: every file under
/// its local folder, recursively. <see cref="FolderPath"/> is null when no local folder resolves
/// (nothing on disk to delete); <see cref="ErrorMessage"/> is set when the folder couldn't be
/// listed or failed the library-root guard.</summary>
public sealed record MovieFolderDeletePreview(
    string? FolderPath,
    IReadOnlyList<MovieFolderFile> Files,
    long TotalBytes,
    string? ErrorMessage = null);

public interface IMovieService
{
    /// <summary>Flips a movie's status between Missing and Got.</summary>
    Task ToggleStatusAsync(int movieId, CancellationToken ct = default);

    /// <summary>Flips a movie's favorite flag (stamping or clearing FavoritedAt) and returns the
    /// new value; false when the movie doesn't exist.</summary>
    Task<bool> ToggleFavoriteAsync(int movieId, CancellationToken ct = default);

    /// <summary>Sets a movie's status (idempotent: setting the status it already has changes nothing). Notifies
    /// <see cref="MovieChangeNotifier"/> when it changed. False when the movie doesn't exist.</summary>
    Task<bool> SetStatusAsync(int movieId, MovieStatus status, CancellationToken ct = default);

    /// <summary>Sets a movie's favorite flag (idempotent: favoriting a favorite keeps its <c>FavoritedAt</c>).
    /// Notifies <see cref="MovieChangeNotifier"/> when it changed. False when the movie doesn't exist.</summary>
    Task<bool> SetFavoriteAsync(int movieId, bool isFavorite, CancellationToken ct = default);

    /// <summary>Removes the movie's DB record (recording a <see cref="DeletedMovieHistory"/>
    /// tombstone). With <paramref name="deleteFiles"/> its whole local folder is
    /// deleted from disk first — only if that folder sits directly under a configured local library
    /// root — retrying a "Directory not empty" failure for a few seconds (see
    /// <see cref="Infrastructure.RetryingDirectoryDelete"/>); if the folder can't be deleted the DB
    /// record is kept and the error returned. No folder resolving isn't an error.</summary>
    Task<OperationResult> DeleteAsync(int movieId, bool deleteFiles = false, CancellationToken ct = default);

    /// <summary>Lists the files <see cref="DeleteAsync"/> with <c>deleteFiles</c> would remove, with
    /// their total size, for the Delete dialog to show before the user confirms.</summary>
    Task<MovieFolderDeletePreview> GetFolderDeletePreviewAsync(int movieId, CancellationToken ct = default);

    /// <summary>Links a tracked actor to a movie: appends their canonical name to
    /// <c>Movie.MetaActresses</c> (or corrects an existing unmatched entry to it), re-derives
    /// <c>MovieActor</c> links and <c>HasUnmatchedActors</c>/<c>UnmatchedActorNames</c> from that
    /// text, and immediately re-checks .nfo drift.</summary>
    Task<OperationResult> AddActorToMovieAsync(int movieId, int actorId, CancellationToken ct = default);

    /// <summary>Unlinks a tracked actor from a movie: strips their name(s) out of
    /// <c>Movie.MetaActresses</c>, re-derives <c>MovieActor</c> links and
    /// <c>HasUnmatchedActors</c>/<c>UnmatchedActorNames</c> from the remaining text, and
    /// immediately re-checks .nfo drift.</summary>
    Task<OperationResult> RemoveActorFromMovieAsync(int movieId, int actorId, CancellationToken ct = default);

    /// <summary>Removes an unmatched actor name from a movie: strips the name out of
    /// <c>Movie.MetaActresses</c>, re-derives <c>MovieActor</c> links and
    /// <c>HasUnmatchedActors</c>/<c>UnmatchedActorNames</c> from the remaining text, and
    /// immediately re-checks .nfo drift.</summary>
    Task<OperationResult> RemoveActorFromMovieAsync(int movieId, string actorName, CancellationToken ct = default);

    /// <summary>Applies the metadata editor modal's "Save" — writes every field in
    /// <paramref name="update"/> onto the movie, then immediately re-checks .nfo drift (never
    /// writes to the .nfo itself), mirroring AddActorToMovieAsync/RemoveActorFromMovieAsync's
    /// immediate-recheck pattern. For a movie whose folder has no .nfo it also creates one; when that fails
    /// the edits are still saved and the result is a success whose <see cref="OperationResult.ErrorMessage"/> is the
    /// warning to show. With <paramref name="createMissingNfo"/> false it writes no file at all (the MCP server, which
    /// never writes into the library).</summary>
    /// <param name="loaded">The values the edit started from (the modal's when it opened, a PATCH's when it was read).
    /// Only the fields that differ from them are written, and when one of those was changed elsewhere since, nothing is
    /// saved and the result is a conflict (<see cref="OperationResult.IsConflict"/>). Null writes every field.</param>
    Task<OperationResult> UpdateMetadataAsync(int movieId, MovieMetadataUpdate update, bool createMissingNfo = true, MovieMetadataUpdate? loaded = null, CancellationToken ct = default);

    /// <summary>Writes a new .nfo from the movie's stored metadata when its folder has none, then marks the metadata
    /// as coming from a real file (so "Metadata incomplete" no longer lists it). Never touches an existing .nfo.
    /// Fails when the folder can't be found or written, or an .nfo already exists.</summary>
    Task<OperationResult> CreateNfoAsync(int movieId, CancellationToken ct = default);

    /// <summary>Queries javinizer-go for the movie's code and returns the result for review —
    /// makes no DB changes (the "No Auto Overwrite" requirement). Fails if javinizer-go isn't
    /// configured, the movie has no code, or the scrape itself fails/finds nothing.</summary>
    Task<MovieMetadataFetchResult> FetchJavinizerMetadataAsync(int movieId, CancellationToken ct = default);

    /// <summary>Applies only the fields selected in <paramref name="options"/> from a previously
    /// fetched javinizer-go scrape (see <see cref="FetchJavinizerMetadataAsync"/>) onto the movie.
    /// Synchronizes actor associations and tag normalization only if cast or genres were among the
    /// selected fields, then flags .nfo drift
    /// (<see cref="INfoSyncService.CheckMovieMetadataConflictAsync"/>) without modifying the on-disk
    /// .nfo directly, mirroring <see cref="UpdateMetadataAsync"/>.</summary>
    Task<OperationResult> ApplyJavinizerMetadataAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct = default);

    /// <summary>Makes one of the movie's versions its primary, pinned so a library
    /// refresh keeps it, and syncs that version's media details onto the movie the way a refresh does,
    /// queuing its trickplay like a refresh that finds a new main file. Fails when fileId isn't one of
    /// the movie's files.</summary>
    Task<OperationResult> SetPrimaryFileAsync(int movieId, int fileId, CancellationToken ct = default);

    /// <summary>Sets one version's VR / 3D format by hand: <paramref name="vrType"/> is
    /// one of VrFormat.All, or null for flat video, pinned so a library refresh keeps it. With
    /// <paramref name="detect"/> the version goes back to being detected (vrType is ignored). Only
    /// Javbuddy's own data changes; the file isn't renamed. Fails when fileId isn't one of the
    /// movie's files or vrType isn't a known format.</summary>
    Task<OperationResult> SetVrTypeAsync(int movieId, int fileId, string? vrType, bool detect = false, CancellationToken ct = default);

    /// <summary>Sets one version's content type (e.g. a censored and a decensored version of the same movie). The
    /// primary version's value is mirrored onto the movie. Only Javbuddy's own data changes. Fails when fileId isn't
    /// one of the movie's files or contentType isn't a defined value.</summary>
    Task<OperationResult> SetFileContentTypeAsync(int movieId, int fileId, MovieContentType contentType, CancellationToken ct = default);
}

/// <summary>Mutations for MovieDetail.razor's toolbar actions — extracted so the page doesn't
/// open a DbContext directly for anything beyond its own read-only display query.</summary>
public class MovieService(
    IDbContextFactory<AppDbContext> dbFactory,
    MovieChangeNotifier? movieChangeNotifier = null,
    INfoSyncService? nfoSyncService = null,
    IJavinizerClient? javinizerClient = null,
    IMainVideoChangeHandler? mainVideoChanged = null,
    ILocalLibraryClient? localLibraryClient = null,
    IActorImageCacheService? actorImageCache = null,
    IActorPhotoService? actorPhotos = null) : IMovieService
{

    public Task<OperationResult> SetVrTypeAsync(int movieId, int fileId, string? vrType, bool detect = false, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => SetVrTypeCoreAsync(movieId, fileId, vrType, detect, ct));

    private async Task<OperationResult> SetVrTypeCoreAsync(int movieId, int fileId, string? vrType, bool detect, CancellationToken ct)
    {
        if (!detect && vrType is not null && !VrFormat.All.Contains(vrType))
        {
            return new OperationResult(false, $"Unknown VR format \"{vrType}\".");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
        var file = movie?.MovieFiles.FirstOrDefault(f => f.Id == fileId);
        if (movie is null || file is null)
        {
            return new OperationResult(false, "That version no longer exists.");
        }

        file.VrTypePinned = !detect;
        if (!detect) file.VrType = vrType;
        LocalLibraryMetadataMapper.ApplyVrFormats(movie);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();
        return new OperationResult(true);
    }

    public Task<OperationResult> SetFileContentTypeAsync(int movieId, int fileId, MovieContentType contentType, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => SetFileContentTypeCoreAsync(movieId, fileId, contentType, ct));

    private async Task<OperationResult> SetFileContentTypeCoreAsync(int movieId, int fileId, MovieContentType contentType, CancellationToken ct)
    {
        if (!Enum.IsDefined(contentType))
        {
            return new OperationResult(false, $"Unknown content type \"{contentType}\".");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
        var file = movie?.MovieFiles.FirstOrDefault(f => f.Id == fileId);
        if (movie is null || file is null)
        {
            return new OperationResult(false, "That version no longer exists.");
        }

        file.ContentType = contentType;
        if (file.IsPrimary) movie.ContentType = contentType;
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();
        return new OperationResult(true);
    }

    public Task<OperationResult> SetPrimaryFileAsync(int movieId, int fileId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => SetPrimaryFileCoreAsync(movieId, fileId, ct));

    private async Task<OperationResult> SetPrimaryFileCoreAsync(int movieId, int fileId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
        var primary = movie?.MovieFiles.FirstOrDefault(f => f.Id == fileId);
        if (movie is null || primary is null)
        {
            return new OperationResult(false, "That version no longer exists.");
        }

        var previousMain = ClipMediaSource.From(movie.MovieFiles);
        foreach (var file in movie.MovieFiles)
        {
            file.IsPrimary = file == primary;
            file.IsPrimaryPinned = file == primary;
        }
        LocalLibraryMetadataMapper.SyncPrimaryFileToMovie(movie, primary, movie.MovieFiles.Count, movie.MovieFiles.Sum(f => f.FileSizeBytes));
        if (mainVideoChanged is not null)
        {
            await mainVideoChanged.RecordPreviousFileAsync(movieId, previousMain, ClipMediaSource.From(movie.MovieFiles), ct);
        }
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();

        if (mainVideoChanged is not null)
        {
            await mainVideoChanged.OnMovieFilesChangedAsync(movieId, previousMain, pickedByUser: true, ct);
        }
        return new OperationResult(true);
    }

    public Task ToggleStatusAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => ToggleStatusCoreAsync(movieId, ct));

    private async Task ToggleStatusCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is not null)
        {
            tracked.Status = tracked.Status == MovieStatus.Missing ? MovieStatus.Got : MovieStatus.Missing;
            tracked.JellyfinRetryAt = null;
            await db.SaveChangesAsync(ct);
            movieChangeNotifier?.NotifyChanged();
        }
    }

    public Task<bool> ToggleFavoriteAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => ToggleFavoriteCoreAsync(movieId, ct));

    private async Task<bool> ToggleFavoriteCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is null) return false;

        MovieFlags.SetFavorite(tracked, !tracked.IsFavorite, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();
        return tracked.IsFavorite;
    }

    public Task<bool> SetStatusAsync(int movieId, MovieStatus status, CancellationToken ct = default) =>
        SetAsync(movieId, movie => MovieFlags.SetStatus(movie, status), ct);

    public Task<bool> SetFavoriteAsync(int movieId, bool isFavorite, CancellationToken ct = default) =>
        SetAsync(movieId, movie => MovieFlags.SetFavorite(movie, isFavorite, DateTime.UtcNow), ct);

    private Task<bool> SetAsync(int movieId, Func<Movie, bool> apply, CancellationToken ct) =>
        MovieConcurrency.RetryAsync(() => SetCoreAsync(movieId, apply, ct));

    private async Task<bool> SetCoreAsync(int movieId, Func<Movie, bool> apply, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is null) return false;

        if (apply(tracked))
        {
            await db.SaveChangesAsync(ct);
            movieChangeNotifier?.NotifyChanged();
        }
        return true;
    }

    public Task<OperationResult> DeleteAsync(int movieId, bool deleteFiles = false, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => DeleteCoreAsync(movieId, deleteFiles, ct));

    private async Task<OperationResult> DeleteCoreAsync(int movieId, bool deleteFiles, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is null) return OperationResult.Ok();

        if (deleteFiles)
        {
            if (localLibraryClient is null) return OperationResult.Fail(LocalLibraryUnavailable);
            if (await MovieFolderDeletion.DeleteAsync(localLibraryClient, db, movieId, tracked.Code, ct) is { } error) return OperationResult.Fail(error);
        }

        await DeletedMovieHistory.RecordAsync(db, tracked, ct);
        await PlaceholderActorCleanup.DeleteImagesAsync(db, movieId, actorImageCache, actorPhotos, ct);
        db.Movies.Remove(tracked);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();
        return OperationResult.Ok();
    }

    public async Task<MovieFolderDeletePreview> GetFolderDeletePreviewAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var code = await db.Movies.Where(m => m.Id == movieId).Select(m => m.Code).FirstOrDefaultAsync(ct);
        if (localLibraryClient is null) return new MovieFolderDeletePreview(null, [], 0, LocalLibraryUnavailable);
        var (folder, error) = await MovieFolderDeletion.ResolveAsync(localLibraryClient, db, movieId, code, ct);
        if (error is not null || folder is null) return new MovieFolderDeletePreview(null, [], 0, error);

        try
        {
            // Hidden dotfiles (.actors/, a lingering .nfsXXXX) go too, so list them. A symlinked
            // subfolder is skipped: the recursive delete removes only the link, never what it points
            // at, so listing its target's files would claim they're deleted when they aren't.
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var files = new DirectoryInfo(folder).EnumerateFiles("*", options)
                .Select(f => new MovieFolderFile(Path.GetRelativePath(folder, f.FullName), f.Length))
                .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new MovieFolderDeletePreview(folder, files, files.Sum(f => f.SizeBytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MovieFolderDeletePreview(folder, [], 0, $"Could not list the movie's folder: {ex.Message}");
        }
    }

    private const string LocalLibraryUnavailable = "The local library isn't available.";

    public Task<OperationResult> AddActorToMovieAsync(int movieId, int actorId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => AddActorToMovieCoreAsync(movieId, actorId, ct));

    private async Task<OperationResult> AddActorToMovieCoreAsync(int movieId, int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null)
        {
            return OperationResult.Fail("Movie not found.");
        }

        var actor = await db.Actors.Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null || string.IsNullOrWhiteSpace(actor.FirstName))
        {
            return OperationResult.Fail("Actor not found.");
        }

        // An unidentified performer exists for one movie only.
        if (actor.IsPlaceholder)
        {
            return OperationResult.Fail($"\"{actor.DisplayName}\" is an unidentified performer and can't be added to another movie.");
        }

        var alreadyLinked = await db.MovieActors.AnyAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId, ct);
        if (alreadyLinked)
        {
            return OperationResult.Fail($"\"{actor.DisplayName}\" is already on this movie.");
        }

        var matcher = NfoActorMatching.CreateNameMatcher(actor, null);
        NfoActorMatching.UpdateMovieMetaActresses(movie, matcher, actor.DisplayName);

        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();

        // Re-checks .nfo drift immediately rather than waiting for the next scheduled Library
        // Rescan, mirroring TagService.AddTagToMovieAsync's matching comment.
        if (nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);
        }

        return OperationResult.Ok();
    }

    public Task<OperationResult> RemoveActorFromMovieAsync(int movieId, int actorId, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RemoveActorFromMovieCoreAsync(movieId, actorId, ct));

    private async Task<OperationResult> RemoveActorFromMovieCoreAsync(int movieId, int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null)
        {
            return OperationResult.Fail("Movie not found.");
        }

        var link = await db.MovieActors.FirstOrDefaultAsync(ma => ma.MovieId == movieId && ma.ActorId == actorId, ct);
        if (link is null)
        {
            return OperationResult.Fail("Actor is not on this movie.");
        }

        var actor = await db.Actors.Include(a => a.Aliases).FirstAsync(a => a.Id == actorId, ct);
        if (actor.IsPlaceholder)
        {
            return OperationResult.Fail("An unidentified performer is removed by deleting them, from Movie Detail's Cast section.");
        }

        var matcher = NfoActorMatching.CreateNameMatcher(actor, null);
        var remainingNames = ActorMatching.SplitNames(movie.MetaActresses)
            .Where(name => !NfoActorMatching.Matches(name, matcher))
            .ToList();
        movie.MetaActresses = remainingNames.Count > 0 ? string.Join(", ", remainingNames) : null;

        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();

        // See AddActorToMovieAsync's matching comment: re-check .nfo drift immediately instead of
        // only on the next scheduled Library Rescan.
        if (nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);
        }

        return OperationResult.Ok();
    }

    public Task<OperationResult> RemoveActorFromMovieAsync(int movieId, string actorName, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => RemoveActorFromMovieCoreAsync(movieId, actorName, ct));

    private async Task<OperationResult> RemoveActorFromMovieCoreAsync(int movieId, string actorName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actorName))
        {
            return OperationResult.Fail("Actor name is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null)
        {
            return OperationResult.Fail("Movie not found.");
        }

        var trimmed = actorName.Trim();
        var nameMatcher = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { trimmed };
        var compact = trimmed.CompactName();
        if (compact.Length > 0)
        {
            nameMatcher.Add(compact);
        }

        var names = ActorMatching.SplitNames(movie.MetaActresses).ToList();
        var remainingNames = names
            .Where(name => !NfoActorMatching.Matches(name, nameMatcher))
            .ToList();

        if (remainingNames.Count == names.Count)
        {
            return OperationResult.Fail("Actor is not on this movie.");
        }

        movie.MetaActresses = remainingNames.Count > 0 ? string.Join(", ", remainingNames) : null;

        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();

        // See AddActorToMovieAsync's matching comment: re-check .nfo drift immediately instead of
        // only on the next scheduled Library Rescan.
        if (nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);
        }

        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateMetadataAsync(int movieId, MovieMetadataUpdate update, bool createMissingNfo = true, MovieMetadataUpdate? loaded = null, CancellationToken ct = default)
    {
        string? code = null;
        var saved = await MovieConcurrency.RunAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
            if (movie is null)
            {
                return OperationResult.Fail("Movie not found.");
            }

            var changedElsewhere = ApplyMetadata(movie, update, loaded);
            if (changedElsewhere.Count > 0)
            {
                return OperationResult.ChangedElsewhere(
                    $"The {string.Join(", ", changedElsewhere)} of this movie {(changedElsewhere.Count == 1 ? "was" : "were")} changed elsewhere since you opened it, so nothing was saved. Reload the movie and try again.");
            }

            await db.SaveChangesAsync(ct);
            code = movie.Code;
            return OperationResult.Ok();
        });
        if (!saved.Success) return saved;
        movieChangeNotifier?.NotifyChanged();

        // Never overwrites an existing .nfo — CheckMovieMetadataConflictAsync's
        // drift check is what turns any resulting drift into a "Resolve .nfo Conflict" the
        // user reviews as a diff and applies (or not) themselves, mirroring how cast/tag editing
        // already only ever touch the DB. The one exception is a folder with no .nfo at all: there is
        // nothing to conflict with, so the first save creates it.
        string? nfoWarning = null;
        if (createMissingNfo && localLibraryClient is not null && code is not null
            && await localLibraryClient.ResolveNfoFilePathAsync(code, ct) is null
            && await localLibraryClient.ResolveMovieFolderPathAsync(code, ct) is not null)
        {
            var created = await CreateNfoAsync(movieId, ct);
            if (!created.Success)
            {
                nfoWarning = created.ErrorMessage;
            }
        }

        if (nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieMetadataConflictAsync(movieId, ct);
        }

        // The edits are saved either way, so this is a success carrying a warning, not a failure.
        return new OperationResult(true, nfoWarning);
    }

    /// <summary>Sets the fields the edit changed from <paramref name="loaded"/> (every field without it), and names the
    /// ones among them that hold neither the loaded value nor the new one: somebody else changed those.</summary>
    private static List<string> ApplyMetadata(Movie movie, MovieMetadataUpdate update, MovieMetadataUpdate? loaded)
    {
        var changedElsewhere = new List<string>();
        void Apply<T>(string name, Func<MovieMetadataUpdate, T> read, T stored, Action<T> set)
        {
            var value = read(update);
            if (loaded is not null)
            {
                var before = read(loaded);
                if (EqualityComparer<T>.Default.Equals(value, before)) return;
                if (!EqualityComparer<T>.Default.Equals(stored, before) && !EqualityComparer<T>.Default.Equals(stored, value))
                {
                    changedElsewhere.Add(name);
                }
            }
            set(value);
        }
        void ApplyText(string name, Func<MovieMetadataUpdate, string?> read, string? stored, Action<string?> set) =>
            Apply(name, u => read(u).TrimToNull(), stored.TrimToNull(), set);

        ApplyText("title override", u => u.Title, movie.Title, v => movie.Title = v);
        ApplyText("title", u => u.MetaTitle, movie.MetaTitle, v => movie.MetaTitle = v);
        ApplyText("original title", u => u.MetaOriginalTitle, movie.MetaOriginalTitle, v => movie.MetaOriginalTitle = v);
        Apply("release date", u => u.MetaReleaseDate, movie.MetaReleaseDate, v => movie.MetaReleaseDate = v);
        ApplyText("studio", u => u.MetaStudio, movie.MetaStudio, v => movie.MetaStudio = v);
        ApplyText("label", u => u.MetaLabel, movie.MetaLabel, v => movie.MetaLabel = v);
        ApplyText("series", u => u.MetaSeries, movie.MetaSeries, v => movie.MetaSeries = v);
        ApplyText("director", u => u.MetaDirector, movie.MetaDirector, v => movie.MetaDirector = v);
        ApplyText("description", u => u.MetaDescription, movie.MetaDescription, v => movie.MetaDescription = v);
        // Null leaves the content type alone.
        if (update.ContentType is not null)
        {
            Apply("content type", u => u.ContentType, movie.ContentType, v =>
            {
                movie.ContentType = v!.Value;
                // With local versions the primary one is the source of truth (it is mirrored onto the movie on refresh).
                var primary = movie.MovieFiles.FirstOrDefault(f => f.IsPrimary);
                if (primary is not null) primary.ContentType = v.Value;
            });
        }
        return changedElsewhere;
    }

    public async Task<OperationResult> CreateNfoAsync(int movieId, CancellationToken ct = default)
    {
        if (localLibraryClient is null)
        {
            return OperationResult.Fail("The local library isn't configured.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies
            .AsNoTrackingWithIdentityResolution()
            .Include(m => m.MovieActors).ThenInclude(ma => ma.Actor)
            .Include(m => m.MovieTags).ThenInclude(mt => mt.Tag).ThenInclude(t => t.ParentTag)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return OperationResult.Fail("Movie not found.");
        }

        if (!await localLibraryClient.CreateNfoAsync(movie.Code, MovieNfoBuilder.Build(movie), ct))
        {
            return OperationResult.Fail("Couldn't create the .nfo: the movie's folder wasn't found, isn't writable, or already has one.");
        }

        // On a context of its own: writing the file took a while, and the file is there now, so this part is what's redone
        // when the movie was changed meanwhile.
        await MovieConcurrency.RetryAsync(async () =>
        {
            await using var stampDb = await dbFactory.CreateDbContextAsync(ct);
            if (await stampDb.Movies.FindAsync([movieId], ct) is not { } created) return;
            created.MetaSourceName = LocalLibraryMetadataMapper.LocalSourceName;
            created.MetaFetchedAt = DateTime.UtcNow;
            await stampDb.SaveChangesAsync(ct);
        });
        movieChangeNotifier?.NotifyChanged();
        return OperationResult.Ok();
    }

    public async Task<MovieMetadataFetchResult> FetchJavinizerMetadataAsync(int movieId, CancellationToken ct = default)
    {
        if (javinizerClient is null || await javinizerClient.GetBaseUrlAsync(ct) is null)
        {
            return new MovieMetadataFetchResult(false, "javinizer-go is not configured. Set a base URL and API token in Settings.", NotConfigured: true);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == movieId, ct);
        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return new MovieMetadataFetchResult(false, "Movie not found.");
        }

        var scrapeResult = await javinizerClient.ScrapeAsync(movie.Code, ct);
        if (!scrapeResult.Success || scrapeResult.Movie is null)
        {
            return new MovieMetadataFetchResult(false, scrapeResult.ErrorMessage ?? $"javinizer-go found no metadata for {movie.Code}.");
        }

        var actresses = await MovieActorAssociation.NormalizeCastAsync(
            db, MovieMetadataMapper.FormatActresses(scrapeResult.Movie.Actresses), ct);
        return new MovieMetadataFetchResult(true, null, scrapeResult.Movie, actresses);
    }

    public Task<OperationResult> ApplyJavinizerMetadataAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => ApplyJavinizerMetadataCoreAsync(movieId, scraped, options, ct), maxAttempts: 1);

    private async Task<OperationResult> ApplyJavinizerMetadataCoreAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null)
        {
            return OperationResult.Fail("Movie not found.");
        }

        if (options.ImportTitle)
        {
            var title = MovieMetadataMapper.ResolveTitle(scraped, movie.Code);
            if (!string.IsNullOrWhiteSpace(title)) movie.MetaTitle = title;
        }
        if (options.ImportOriginalTitle && !string.IsNullOrWhiteSpace(scraped.OriginalTitle)) movie.MetaOriginalTitle = scraped.OriginalTitle;
        if (options.ImportReleaseDate && scraped.ReleaseDate.HasValue) movie.MetaReleaseDate = scraped.ReleaseDate;
        if (options.ImportStudio && !string.IsNullOrWhiteSpace(scraped.Maker)) movie.MetaStudio = scraped.Maker;
        if (options.ImportLabel && !string.IsNullOrWhiteSpace(scraped.Label)) movie.MetaLabel = scraped.Label;
        if (options.ImportSeries && !string.IsNullOrWhiteSpace(scraped.Series)) movie.MetaSeries = scraped.Series;
        if (options.ImportDirector && !string.IsNullOrWhiteSpace(scraped.Director)) movie.MetaDirector = scraped.Director;
        if (options.ImportRuntime && scraped.Runtime.HasValue) movie.MetaRuntimeMinutes = scraped.Runtime;
        if (options.ImportDescription && !string.IsNullOrWhiteSpace(scraped.Description)) movie.MetaDescription = scraped.Description;

        var castOrGenresChanged = false;

        if (options.ImportActresses && scraped.Actresses is { Count: > 0 })
        {
            movie.MetaActresses = MovieMetadataMapper.FormatActresses(scraped.Actresses);
            castOrGenresChanged = true;
        }

        if (options.ImportGenres && scraped.Genres is { Count: > 0 })
        {
            movie.MetaGenres = MovieMetadataMapper.FormatGenres(scraped.Genres);
            castOrGenresChanged = true;
        }

        if (options.ImportCover)
        {
            var coverUrl = MovieMetadataMapper.ResolveCoverUrl(scraped);
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                movie.MetaCoverUrl = coverUrl;
                movie.MetaBackdropUrl = coverUrl;
            }
        }

        if (castOrGenresChanged)
        {
            await MovieActorAssociation.SynchronizeAsync(db, movie, ct);

            // Genres actually imported this call → resolve Tags straight from the raw scraped
            // list, not movie.MetaGenres's already comma-joined value. Otherwise (only
            // actresses changed) there's no fresher genre data than what's already there, so just
            // reprocess it.
            if (options.ImportGenres && scraped.Genres is { Count: > 0 })
            {
                await TagNormalization.ApplyToMovieAsync(db, movie, scraped.Genres.Select(g => g.Name), ct);
            }
            else
            {
                await TagNormalization.ApplyToMovieAsync(db, movie, ct);
            }
        }

        await db.SaveChangesAsync(ct);
        movieChangeNotifier?.NotifyChanged();

        // Never writes to the .nfo directly — CheckMovieMetadataConflictAsync's
        // drift check flags any resulting drift as a "Resolve .nfo Conflict" the
        // user reviews as a diff and applies (or not) themselves, mirroring UpdateMetadataAsync,
        // cast editing, and tag editing.
        if (nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieMetadataConflictAsync(movieId, ct);
        }

        return OperationResult.Ok();
    }

}
