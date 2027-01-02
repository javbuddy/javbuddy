using System.Globalization;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.VideoRepair;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>The metadata editor modal's edit model for MovieService.UpdateMetadataAsync — every
/// core movie field it's allowed to edit (README's "Non-goals": no MediaInfo-probed technical
/// fields, no external integration IDs). Saving only ever updates the DB — never the local .nfo
/// directly — so <see cref="Title"/> (Javbuddy-only, no .nfo counterpart at all) isn't
/// functionally different from the rest here (as are <see cref="ContentType"/> and <see cref="Versions"/>, where null leaves them unchanged); what differs is that the other eight feed
/// NfoSyncService's .nfo-drift check (CheckMovieNfoConflictAsync), surfacing a "Resolve .nfo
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
    MovieContentType? ContentType = null,
    IReadOnlyList<MovieVersionPick>? Versions = null)
{
    /// <summary>The newer values this edit may replace: those a refused save showed (<see cref="MovieMetadataConflict"/>)
    /// and the user chose to save over. A field that holds yet another value by now is refused again.</summary>
    public IReadOnlyList<NewerMovieField> Replaces { get; init; } = [];

    /// <summary>Whether Cleanup and Review leave the movie out for good; null leaves it unchanged. Like the content type,
    /// this and <see cref="CleanupSnoozed"/> are Javbuddy's own and have no .nfo counterpart.</summary>
    public bool? CleanupBlacklisted { get; init; }

    /// <summary>True snoozes the movie as Cleanup's button does, unless a snooze is still running; false ends the snooze;
    /// null leaves it unchanged.</summary>
    public bool? CleanupSnoozed { get; init; }
}

/// <summary>A field that was edited, but holds a newer value somebody else saved. <paramref name="Value"/> is that value as
/// text, null when it's empty; <paramref name="FileId"/> is set for a version's field.</summary>
public sealed record NewerMovieField(string Name, string? Value, int? FileId = null);

/// <summary>A metadata edit refused because of <see cref="Fields"/>; nothing was saved.</summary>
public sealed record MovieMetadataConflict : OperationResult
{
    public MovieMetadataConflict(string error, IReadOnlyList<NewerMovieField> fields) : base(false, error)
    {
        Fields = fields;
        IsConflict = true;
    }

    public IReadOnlyList<NewerMovieField> Fields { get; }
}

/// <summary>Fetched metadata was applied: of the selected fields, those this changed and those it left as they were, because the
/// scrape has the same value or none.</summary>
public sealed record MovieMetadataApplied(IReadOnlyList<MovieMetadataField> Applied, IReadOnlyList<MovieMetadataField> Unchanged) : OperationResult(true);

/// <summary>What the metadata editor's pickers say about one version. <paramref name="VrPinned"/> false is "Auto" (the
/// VR format is detected, <paramref name="VrType"/> is null); true with a null <paramref name="VrType"/> is flat
/// video. <paramref name="VersionLabel"/> is the version's name in the form, to say which one is gone.</summary>
public sealed record MovieVersionPick(int FileId, string VersionLabel, MovieContentType ContentType, bool VrPinned, string? VrType);

/// <summary>An edit of one version: each part is applied only when set. <see cref="VrType"/> applies when
/// <see cref="SetVrType"/> (null there means flat video) and is pinned so a library refresh keeps it;
/// <see cref="DetectVr"/> goes back to the detected format.</summary>
public sealed record MovieFileEdit(bool SetPrimary = false, bool SetVrType = false, string? VrType = null, bool DetectVr = false, MovieContentType? ContentType = null);

/// <summary>Result of FetchJavinizerMetadataAsync — the "Refresh with Javinizer" field picker's
/// fetch step, which makes no DB changes; <see cref="Scraped"/> is held in memory by the
/// caller for review until the user confirms which fields to apply via
/// ApplyJavinizerMetadataAsync. <see cref="Actresses"/> is the scraped cast as applying it would
/// store it (tracked actors' aliases resolved to their main name), so the preview compares like with like.
/// <see cref="Failure"/> says why a fetch that isn't a <see cref="Success"/> gave nothing.
/// <see cref="IsShortened"/>: scenes were removed from the movie's video, so the scraped runtime isn't its own.</summary>
public sealed record MovieMetadataFetchResult(bool Success, string? ErrorMessage = null, MovieViewDto? Scraped = null, string? Actresses = null, JavinizerScrapeFailure Failure = JavinizerScrapeFailure.Failed, bool IsShortened = false);

/// <summary>The rules a movie's status, favorite flag and Cleanup snooze follow however they're set (a toggle, a setter,
/// a bulk edit).</summary>
public static class MovieFlags
{
    public const int SnoozeDays = 90;

    /// <summary>Leaves the movie out of Cleanup and Review for <see cref="SnoozeDays"/> from now.</summary>
    public static void Snooze(Movie movie, DateTime utcNow) => movie.CleanupSnoozedUntil = utcNow.AddDays(SnoozeDays);

    /// <summary>Whether the movie's snooze is still running.</summary>
    public static bool IsSnoozed(Movie movie, DateTime utcNow) => movie.CleanupSnoozedUntil > utcNow;

    /// <summary>Returns whether anything changed. A changed status also ends the Jellyfin link sync's back-off, so a movie
    /// that becomes Got is looked up at the next run; an unchanged one keeps it.</summary>
    public static bool SetStatus(Movie movie, MovieStatus status)
    {
        if (movie.Status == status) return false;
        movie.Status = status;
        movie.JellyfinRetryAt = null;
        return true;
    }

    /// <summary>Marks the movie Got when the last sync of its files found a video: the one rule of a movie's rescan and of
    /// adding a movie. Library Rescan decides the same from a folder's video files, before it has synced them.</summary>
    public static void MarkGotWithVideo(Movie movie)
    {
        if (HasVideo(movie))
        {
            movie.Status = MovieStatus.Got;
        }
    }

    private static bool HasVideo(Movie movie) => movie.LocalFileSizeBytes > 0 || movie.MediaVideoFileName is not null;

    public const string GotWithoutFiles = "Javbuddy has no file of this movie, so a library rescan sets it back to wanted, unless it finds the movie's folder or can't read the library.";

    public const string WantedWithFiles = "Javbuddy has a file of this movie, so a library rescan sets it back to got if the file is still there.";

    /// <summary>Why the status the movie was just given won't last, as a rescan goes by the files
    /// (<see cref="MarkGotWithVideo"/>); null when it will.</summary>
    public static string? StatusWarning(Movie movie) => (movie.Status, HasVideo(movie)) switch
    {
        (MovieStatus.Got, false) => GotWithoutFiles,
        (MovieStatus.Missing, true) => WantedWithFiles,
        _ => null,
    };

    /// <summary>Returns whether anything changed. Stamps <c>FavoritedAt</c> when the movie becomes a favorite and clears it
    /// when it stops being one; an unchanged flag keeps its stamp.</summary>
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

/// <summary>The downloads that go with a movie when it is deleted: those grabbed for it, running and finished.
/// <see cref="InClient"/> of them still have their torrent in qBittorrent, as far as Javbuddy knows. <see cref="SortRunning"/>: one of them is being sorted now, which javinizer-go
/// carries on with after the delete.</summary>
public readonly record struct MovieDownloadCount(int Total, int InClient, bool SortRunning = false);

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
    /// tombstone), and with it the downloads grabbed for it (<see cref="CountDownloadsAsync"/>); their torrents stay in
    /// qBittorrent. With <paramref name="deleteFiles"/> its whole local folder is
    /// deleted from disk first — only if that folder sits directly under a configured local library
    /// root — retrying a "Directory not empty" failure for a few seconds (see
    /// <see cref="Infrastructure.RetryingDirectoryDelete"/>); if the folder can't be deleted the DB
    /// record is kept and the error returned. No folder resolving isn't an error.</summary>
    Task<OperationResult> DeleteAsync(int movieId, bool deleteFiles = false, CancellationToken ct = default);

    /// <summary>Lists the files <see cref="DeleteAsync"/> with <c>deleteFiles</c> would remove, with
    /// their total size, for the Delete dialog to show before the user confirms.</summary>
    Task<MovieFolderDeletePreview> GetFolderDeletePreviewAsync(int movieId, CancellationToken ct = default);

    /// <summary>Counts the downloads <see cref="DeleteAsync"/> would delete with the movie, for the delete dialogs to warn
    /// about. A pack counts only for the movie it was grabbed for: deleting another of its movies keeps it.</summary>
    Task<MovieDownloadCount> CountDownloadsAsync(int movieId, CancellationToken ct = default);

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
    /// warning to show. With <paramref name="createMissingNfo"/> false it writes no file at all (the MCP server, whose
    /// metadata edits create no .nfo). A changed text that <see cref="MovieTexts"/> refuses saves nothing and is a
    /// <see cref="MovieTextsRefused"/>.</summary>
    /// <param name="loaded">The values the edit started from (the modal's when it opened, a PATCH's when it was read).
    /// Only the fields that differ from them are written, and when one of those was changed elsewhere since, nothing is
    /// saved and the result is a <see cref="MovieMetadataConflict"/> with the newer values, unless
    /// <see cref="MovieMetadataUpdate.Replaces"/> has them. The same goes for each version's
    /// content type and VR format, and for a version edited here that is gone. Null writes every field.</param>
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
    /// (<see cref="INfoSyncService.CheckMovieNfoConflictAsync"/>) without modifying the on-disk
    /// .nfo directly, mirroring <see cref="UpdateMetadataAsync"/>. A field the scrape has nothing for keeps its value.
    /// A success is a <see cref="MovieMetadataApplied"/>, which says which of the selected fields changed.</summary>
    Task<OperationResult> ApplyJavinizerMetadataAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct = default);

    /// <summary>Makes one of the movie's versions its primary, pinned so a library
    /// refresh keeps it, and syncs that version's media details onto the movie the way a refresh does,
    /// queuing its trickplay like a refresh that finds a new main file. Fails when fileId isn't one of
    /// the movie's files.</summary>
    Task<OperationResult> SetPrimaryFileAsync(int movieId, int fileId, CancellationToken ct = default);

    /// <summary>Applies every part of <paramref name="edit"/> to one of the movie's versions in a single save, so a
    /// refusal leaves nothing applied. A new primary is pinned and synced as <see cref="SetPrimaryFileAsync"/> says; the
    /// primary version's content type and VR format are mirrored onto the movie. Only Javbuddy's own data changes; the
    /// file isn't renamed. Fails when fileId isn't one of the movie's files, or a value isn't a known one.</summary>
    Task<OperationResult> UpdateFileAsync(int movieId, int fileId, MovieFileEdit edit, CancellationToken ct = default);
}

/// <summary>Mutations for MovieDetail.razor's toolbar actions — extracted so the page doesn't
/// open a DbContext directly for anything beyond its own read-only display query.</summary>
public sealed class MovieService(
    IDbContextFactory<AppDbContext> dbFactory,
    MovieChangeNotifier movieChangeNotifier,
    INfoSyncService nfoSyncService,
    IJavinizerClient javinizerClient,
    IMainVideoChangeHandler mainVideoChanged,
    ILibraryFolderResolver folderResolver,
    ILocalNfoStore nfoStore,
    IActorImageCacheService actorImageCache,
    IActorPhotoService actorPhotos,
    IMovieCoverCropCache coverCrops,
    DatabaseMaintenanceGate maintenanceGate,
    IVideoRepairJobTracker videoJobs,
    TimeProvider timeProvider) : IMovieService
{
    /// <summary>Why an unidentified performer can't be unlinked. The MCP tools name their own tool instead
    /// (McpErrorWording).</summary>
    public const string DeleteUnidentifiedPerformer = "An unidentified performer is removed by deleting them, from Movie Detail's Cast section.";

    public Task<OperationResult> SetPrimaryFileAsync(int movieId, int fileId, CancellationToken ct = default) =>
        UpdateFileAsync(movieId, fileId, new MovieFileEdit(SetPrimary: true), ct);

    public async Task<OperationResult> UpdateFileAsync(int movieId, int fileId, MovieFileEdit edit, CancellationToken ct = default)
    {
        if (InvalidVersionValue(edit.ContentType, edit.SetVrType ? edit.VrType : null) is { } invalid)
        {
            return OperationResult.Fail(invalid);
        }

        ClipMediaSource? previousMain = null;
        var saved = await MovieConcurrency.RunAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
            var file = movie?.MovieFiles.FirstOrDefault(f => f.Id == fileId);
            if (movie is null || file is null)
            {
                return OperationResult.Fail("That version no longer exists.");
            }

            var previous = ClipMediaSource.From(movie.MovieFiles);
            previousMain = null;
            if (edit.ContentType is { } contentType) SetContentType(movie, file, contentType);
            if (edit.SetVrType || edit.DetectVr) SetVrFormat(movie, file, pinned: !edit.DetectVr, edit.VrType);
            // Last: it copies the version's content type and VR format onto the movie.
            if (edit.SetPrimary)
            {
                foreach (var other in movie.MovieFiles)
                {
                    other.IsPrimary = other == file;
                    other.IsPrimaryPinned = other == file;
                }
                LocalLibraryMetadataMapper.SyncPrimaryFileToMovie(movie, file, movie.MovieFiles.Count, movie.MovieFiles.Sum(f => f.FileSizeBytes), timeProvider.GetUtcNow().UtcDateTime);
            }
            // Another VR format can show another part of the frame, which makes the pictures as outdated as another file does.
            var next = ClipMediaSource.From(movie.MovieFiles);
            if (edit.SetPrimary || previous.IsReplacedBy(next))
            {
                previousMain = previous;
                await mainVideoChanged.RecordPreviousFileAsync(movieId, previous, next, ct);
            }
            await db.SaveChangesAsync(ct);
            return OperationResult.Ok();
        });
        if (!saved.Success) return saved;

        movieChangeNotifier.NotifyChanged();
        if (previousMain is { } replaced) await mainVideoChanged.OnMovieFilesChangedAsync(movieId, replaced, pickedByUser: edit.SetPrimary && replaced.FileId != fileId, ct);
        return saved;
    }

    /// <summary>Why a version can't get these values, or null when it can.</summary>
    private static string? InvalidVersionValue(MovieContentType? contentType, string? vrType) =>
        contentType is { } type && !Enum.IsDefined(type) ? $"Unknown content type \"{type}\"."
        : vrType is not null && !VrFormat.All.Contains(vrType) ? $"Unknown VR format \"{vrType}\"."
        : null;

    /// <summary>The primary version's content type is the movie's.</summary>
    private static void SetContentType(Movie movie, MovieFile file, MovieContentType contentType)
    {
        file.ContentType = contentType;
        if (file.IsPrimary) movie.ContentType = contentType;
    }

    /// <summary>An unpinned format is detected again, and the primary version's is the movie's.</summary>
    private static void SetVrFormat(Movie movie, MovieFile file, bool pinned, string? vrType)
    {
        file.VrTypePinned = pinned;
        if (pinned) file.VrType = vrType;
        LocalLibraryMetadataMapper.ApplyVrFormats(movie);
    }

    public Task ToggleStatusAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => ToggleStatusCoreAsync(movieId, ct));

    private async Task ToggleStatusCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is not null)
        {
            MovieFlags.SetStatus(tracked, tracked.Status == MovieStatus.Missing ? MovieStatus.Got : MovieStatus.Missing);
            await db.SaveChangesAsync(ct);
            movieChangeNotifier.NotifyChanged();
        }
    }

    public Task<bool> ToggleFavoriteAsync(int movieId, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => ToggleFavoriteCoreAsync(movieId, ct));

    private async Task<bool> ToggleFavoriteCoreAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Movies.FindAsync([movieId], ct);
        if (tracked is null) return false;

        MovieFlags.SetFavorite(tracked, !tracked.IsFavorite, timeProvider.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier.NotifyChanged();
        return tracked.IsFavorite;
    }

    public Task<bool> SetStatusAsync(int movieId, MovieStatus status, CancellationToken ct = default) =>
        SetAsync(movieId, movie => MovieFlags.SetStatus(movie, status), ct);

    public Task<bool> SetFavoriteAsync(int movieId, bool isFavorite, CancellationToken ct = default) =>
        SetAsync(movieId, movie => MovieFlags.SetFavorite(movie, isFavorite, timeProvider.GetUtcNow().UtcDateTime), ct);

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
            movieChangeNotifier.NotifyChanged();
        }
        return true;
    }

    public Task<OperationResult> DeleteAsync(int movieId, bool deleteFiles = false, CancellationToken ct = default) =>
        MovieDeletion.DeleteAsync(dbFactory, movieId, deleteFiles, whenGone: OperationResult.Ok(), folderResolver, actorImageCache, actorPhotos, coverCrops, movieChangeNotifier, maintenanceGate, videoJobs, timeProvider, ct);

    public async Task<MovieFolderDeletePreview> GetFolderDeletePreviewAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var code = await db.Movies.Where(m => m.Id == movieId).Select(m => m.Code).FirstOrDefaultAsync(ct);
        var (folder, error) = await MovieFolderDeletion.ResolveAsync(folderResolver, db, movieId, code, ct);
        if (error is not null || folder is null) return new MovieFolderDeletePreview(null, [], 0, error);

        try
        {
            var files = MovieFolderDeletion.EnumerateFiles(folder)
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

    public async Task<MovieDownloadCount> CountDownloadsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var inClient = await db.TorrentDownloads.Where(d => d.MovieId == movieId).Select(d => d.RemovedFromClientAt == null).ToListAsync(ct);
        var sortRunning = inClient.Count > 0
            && await db.QueuedSorts.AnyAsync(s => s.TorrentDownload!.MovieId == movieId && SortQueueService.RunningStages.Contains(s.Stage), ct);
        return new MovieDownloadCount(inClient.Count, inClient.Count(c => c), sortRunning);
    }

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

        return await SaveCastAsync(db, movie, ct);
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
            return OperationResult.Fail(DeleteUnidentifiedPerformer);
        }

        var matcher = NfoActorMatching.CreateNameMatcher(actor, null);
        var remainingNames = ActorMatching.SplitNames(movie.MetaActresses)
            .Where(name => !NfoActorMatching.Matches(name, matcher))
            .ToList();
        movie.MetaActresses = remainingNames.Count > 0 ? string.Join(", ", remainingNames) : null;

        return await SaveCastAsync(db, movie, ct);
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

        return await SaveCastAsync(db, movie, ct);
    }

    /// <summary>The end of every cast edit, once the movie's MetaActresses is changed: links the actors it names now and
    /// saves both.</summary>
    private async Task<OperationResult> SaveCastAsync(AppDbContext db, Movie movie, CancellationToken ct)
    {
        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        await db.SaveChangesAsync(ct);
        movieChangeNotifier.NotifyChanged();

        // Re-checks .nfo drift immediately rather than waiting for the next scheduled Library
        // Rescan, mirroring TagService.AddTagToMovieAsync's matching comment.
        await nfoSyncService.CheckMovieNfoConflictAsync(movie.Id, ct);

        return OperationResult.Ok();
    }

    public async Task<OperationResult> UpdateMetadataAsync(int movieId, MovieMetadataUpdate update, bool createMissingNfo = true, MovieMetadataUpdate? loaded = null, CancellationToken ct = default)
    {
        // Only the versions whose pickers were changed, so nothing about the others can refuse the save.
        var versions = (update.Versions ?? []).Except(loaded?.Versions ?? []).ToList();
        if (versions.Select(v => InvalidVersionValue(v.ContentType, v.VrType)).FirstOrDefault(e => e is not null) is { } invalid)
        {
            return OperationResult.Fail(invalid);
        }

        string? code = null;
        ClipMediaSource? previousMain = null;
        var saved = await MovieConcurrency.RunAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
            if (movie is null)
            {
                return OperationResult.Fail("Movie not found.");
            }

            var previous = ClipMediaSource.From(movie.MovieFiles);
            previousMain = null;
            if (versions.FirstOrDefault(v => movie.MovieFiles.All(f => f.Id != v.FileId)) is { } gone)
            {
                return OperationResult.ChangedElsewhere($"The version \"{gone.VersionLabel}\" you changed no longer exists, so nothing was saved. Set its content type and VR format back to what they were to save the rest.");
            }

            var (changedElsewhere, refused) = ApplyMetadata(movie, update, loaded, versions, timeProvider.GetUtcNow().UtcDateTime);
            if (refused.Count > 0) return new MovieTextsRefused(refused);
            if (changedElsewhere.Count > 0)
            {
                return new MovieMetadataConflict(
                    $"The {string.Join(", ", changedElsewhere.Select(f => f.Name))} of this movie {(changedElsewhere.Count == 1 ? "was" : "were")} changed elsewhere since you opened it, so nothing was saved. Reload the movie and try again.",
                    changedElsewhere);
            }

            // As in UpdateFileAsync.
            var next = ClipMediaSource.From(movie.MovieFiles);
            if (previous.IsReplacedBy(next))
            {
                previousMain = previous;
                await mainVideoChanged.RecordPreviousFileAsync(movieId, previous, next, ct);
            }
            await db.SaveChangesAsync(ct);
            code = movie.Code;
            return OperationResult.Ok();
        });
        if (!saved.Success) return saved;
        movieChangeNotifier.NotifyChanged();
        if (previousMain is { } replaced) await mainVideoChanged.OnMovieFilesChangedAsync(movieId, replaced, pickedByUser: false, ct);

        // Never overwrites an existing .nfo — CheckMovieNfoConflictAsync's
        // drift check is what turns any resulting drift into a "Resolve .nfo Conflict" the
        // user reviews as a diff and applies (or not) themselves, mirroring how cast/tag editing
        // already only ever touch the DB. The one exception is a folder with no .nfo at all: there is
        // nothing to conflict with, so the first save creates it.
        string? nfoWarning = null;
        if (createMissingNfo && code is not null
            && await nfoStore.ResolveNfoFilePathAsync(code, ct) is null
            && await folderResolver.ResolveMovieFolderPathAsync(code, ct) is not null)
        {
            var created = await CreateNfoAsync(movieId, ct);
            if (!created.Success)
            {
                nfoWarning = created.ErrorMessage;
            }
        }

        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);

        // The edits are saved either way, so this is a success carrying a warning, not a failure.
        return new OperationResult(true, nfoWarning);
    }

    /// <summary>Sets the fields the edit changed from <paramref name="loaded"/> (every field without it), and returns the
    /// ones among them that hold neither the loaded value, the new one nor one the edit may replace: somebody else changed those.
    /// Also those whose new text can't be saved (<see cref="MovieTexts"/>). With either, the movie must not be saved.
    /// <paramref name="versions"/> are the version pickers to apply, all of versions the movie has.</summary>
    private static (List<NewerMovieField> ChangedElsewhere, List<RefusedMovieText> Refused) ApplyMetadata(Movie movie, MovieMetadataUpdate update, MovieMetadataUpdate? loaded, IReadOnlyList<MovieVersionPick> versions, DateTime utcNow)
    {
        var changedElsewhere = new List<NewerMovieField>();
        var refused = new List<RefusedMovieText>();
        void Apply<T>(string name, Func<MovieMetadataUpdate, T> read, T stored, Action<T> set, Func<T, string?> text, int? fileId = null)
        {
            var value = read(update);
            if (loaded is not null)
            {
                var before = read(loaded);
                if (EqualityComparer<T>.Default.Equals(value, before)) return;
                var newer = new NewerMovieField(name, text(stored), fileId);
                if (!EqualityComparer<T>.Default.Equals(stored, before) && !EqualityComparer<T>.Default.Equals(stored, value) && !update.Replaces.Contains(newer))
                {
                    changedElsewhere.Add(newer);
                }
            }
            set(value);
        }
        void ApplyText(MovieTextRule rule, Func<MovieMetadataUpdate, string?> read, string? stored, Action<string?> set, string? shown = null) =>
            Apply(rule.Name, u => read(u).TrimToNull(), stored.TrimToNull(), v =>
            {
                if (rule.Refuse(v, shown ?? stored) is { } problem) refused.Add(new RefusedMovieText(rule.Name, problem));
                set(v);
            }, v => v);

        // Before the edit changes either.
        var shownTitle = MovieTexts.ShownTitle(movie.MetaTitle, movie.Title);
        ApplyText(MovieTexts.ManualTitle, u => u.Title, movie.Title, v => movie.Title = v);
        ApplyText(MovieTexts.Title, u => u.MetaTitle, movie.MetaTitle, v => movie.MetaTitle = v, shownTitle);
        ApplyText(MovieTexts.OriginalTitle, u => u.MetaOriginalTitle, movie.MetaOriginalTitle, v => movie.MetaOriginalTitle = v);
        Apply("release date", u => u.MetaReleaseDate, movie.MetaReleaseDate, v => movie.MetaReleaseDate = v, v => v?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        ApplyText(MovieTexts.Studio, u => u.MetaStudio, movie.MetaStudio, v => movie.MetaStudio = v);
        ApplyText(MovieTexts.Label, u => u.MetaLabel, movie.MetaLabel, v => movie.MetaLabel = v);
        ApplyText(MovieTexts.Series, u => u.MetaSeries, movie.MetaSeries, v => movie.MetaSeries = v);
        ApplyText(MovieTexts.Director, u => u.MetaDirector, movie.MetaDirector, v => movie.MetaDirector = v);
        ApplyText(MovieTexts.Description, u => u.MetaDescription, movie.MetaDescription, v => movie.MetaDescription = v);
        // Null leaves the content type alone.
        if (update.ContentType is not null)
        {
            Apply("content type", u => u.ContentType, movie.ContentType, v =>
            {
                movie.ContentType = v!.Value;
                // With local versions the primary one is the source of truth (it is mirrored onto the movie on refresh).
                var primary = movie.MovieFiles.FirstOrDefault(f => f.IsPrimary);
                if (primary is not null) primary.ContentType = v.Value;
            }, v => v?.ToString());
        }
        if (update.CleanupBlacklisted is not null)
        {
            Apply("Cleanup blacklist", u => u.CleanupBlacklisted, movie.CleanupBlacklisted, v => movie.CleanupBlacklisted = v!.Value, v => v?.ToString());
        }
        if (update.CleanupSnoozed is not null)
        {
            var snoozed = MovieFlags.IsSnoozed(movie, utcNow);
            Apply("Cleanup snooze", u => u.CleanupSnoozed, snoozed, v =>
            {
                if (v == snoozed) return;
                if (v!.Value) MovieFlags.Snooze(movie, utcNow);
                else movie.CleanupSnoozedUntil = null;
            }, v => v?.ToString());
        }
        foreach (var fileId in versions.Select(v => v.FileId))
        {
            var file = movie.MovieFiles.First(f => f.Id == fileId);
            var ofVersion = movie.MovieFiles.Count > 1 ? $" of version \"{file.VersionTag}\"" : "";
            MovieVersionPick Pick(MovieMetadataUpdate form) => form.Versions!.First(v => v.FileId == fileId);

            Apply("content type" + ofVersion, u => Pick(u).ContentType, file.ContentType, v => SetContentType(movie, file, v), v => v.ToString(), fileId);
            // A detected format may change by itself: that's still "Auto".
            Apply<(bool Pinned, string? VrType)>("VR format" + ofVersion, u => (Pick(u).VrPinned, Pick(u).VrType), (file.VrTypePinned, file.VrTypePinned ? file.VrType : null), v => SetVrFormat(movie, file, v.Pinned, v.VrType),
                v => v.Pinned ? v.VrType ?? "None (flat)" : "Auto", fileId);
        }
        return (changedElsewhere, refused);
    }

    public async Task<OperationResult> CreateNfoAsync(int movieId, CancellationToken ct = default)
    {
        // Refused before the file is created: a second try would find it and never mark the metadata as coming from it.
        using var access = maintenanceGate.EnterSharedOrThrow();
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

        if (!await nfoStore.CreateNfoAsync(movie.Code, MovieNfoBuilder.Build(movie), ct))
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
            created.MetaFetchedAt = timeProvider.GetUtcNow().UtcDateTime;
            await stampDb.SaveChangesAsync(ct);
        });
        movieChangeNotifier.NotifyChanged();
        return OperationResult.Ok();
    }

    public async Task<MovieMetadataFetchResult> FetchJavinizerMetadataAsync(int movieId, CancellationToken ct = default)
    {
        if (await javinizerClient.GetBaseUrlAsync(ct) is null)
        {
            return new MovieMetadataFetchResult(false, "javinizer-go is not configured. Set a base URL and API token in Settings.", Failure: JavinizerScrapeFailure.NotConfigured);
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
            return new MovieMetadataFetchResult(false, scrapeResult.ErrorMessage ?? $"javinizer-go found no metadata for {movie.Code}.", Failure: scrapeResult.Failure);
        }

        var actresses = await MovieActorAssociation.NormalizeCastAsync(
            db, MovieMetadataMapper.FormatActresses(scrapeResult.Movie.Actresses), ct);
        var removals = await db.CompletedSceneRemovals.AsNoTracking().Where(r => r.MovieId == movieId).ToListAsync(ct);
        return new MovieMetadataFetchResult(true, null, scrapeResult.Movie, actresses, IsShortened: SceneRemovalSavings.IsShortened(movie, removals));
    }

    public Task<OperationResult> ApplyJavinizerMetadataAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct = default) =>
        MovieConcurrency.RunAsync(() => ApplyJavinizerMetadataCoreAsync(movieId, scraped, options, ct), maxAttempts: 1);

    private async Task<OperationResult> ApplyJavinizerMetadataCoreAsync(int movieId, MovieViewDto scraped, MovieMetadataImportOptions options, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        using var saved = new MovieSaveLog(db);
        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null)
        {
            return OperationResult.Fail("Movie not found.");
        }

        // Compared as the field picker's diff does, so a value it shows as the same isn't saved as a change.
        if (options.ImportTitle) movie.MetaTitle = Newer(movie.MetaTitle, MovieMetadataMapper.ResolveTitle(scraped, movie.Code));
        if (options.ImportOriginalTitle) movie.MetaOriginalTitle = Newer(movie.MetaOriginalTitle, scraped.OriginalTitle);
        if (options.ImportReleaseDate && MovieMetadataFetchDiff.DiffersDate(movie.MetaReleaseDate, scraped.ReleaseDate)) movie.MetaReleaseDate = scraped.ReleaseDate;
        if (options.ImportStudio) movie.MetaStudio = Newer(movie.MetaStudio, scraped.Maker);
        if (options.ImportLabel) movie.MetaLabel = Newer(movie.MetaLabel, scraped.Label);
        if (options.ImportSeries) movie.MetaSeries = Newer(movie.MetaSeries, scraped.Series);
        if (options.ImportDirector) movie.MetaDirector = Newer(movie.MetaDirector, scraped.Director);
        if (options.ImportRuntime && MovieMetadataMapper.ResolveRuntime(scraped) is { } runtime) movie.MetaRuntimeMinutes = runtime;
        if (options.ImportDescription) movie.MetaDescription = Newer(movie.MetaDescription, scraped.Description);

        var castOrGenresChanged = false;

        // A scrape can list entries without a name, which say nothing and must not clear the field.
        if (options.ImportActresses && MovieMetadataMapper.FormatActresses(scraped.Actresses) is { } cast)
        {
            movie.MetaActresses = cast;
            castOrGenresChanged = true;
        }

        var genres = options.ImportGenres ? scraped.Genres?.Select(g => g.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToList() ?? [] : [];
        if (genres.Count > 0)
        {
            castOrGenresChanged = true;
        }

        if (options.ImportCover)
        {
            var coverUrl = MovieMetadataMapper.ResolveCoverUrl(scraped);
            if (!string.IsNullOrWhiteSpace(coverUrl))
            {
                movie.MetaCoverUrl = Newer(movie.MetaCoverUrl, coverUrl);
                movie.MetaBackdropUrl = Newer(movie.MetaBackdropUrl, coverUrl);
            }
        }

        if (castOrGenresChanged)
        {
            await MovieActorAssociation.SynchronizeAsync(db, movie, ct);

            // Genres actually imported this call → resolve Tags straight from the raw scraped
            // list, not movie.MetaGenres's already comma-joined value. Otherwise (only
            // actresses changed) there's no fresher genre data than what's already there, so just
            // reprocess it.
            if (genres.Count > 0)
            {
                await TagNormalization.ApplyToMovieAsync(db, movie, genres, ct);
            }
            else
            {
                await TagNormalization.ApplyToMovieAsync(db, movie, ct);
            }
        }

        await db.SaveChangesAsync(ct);
        movieChangeNotifier.NotifyChanged();

        // Never writes to the .nfo directly — CheckMovieNfoConflictAsync's
        // drift check flags any resulting drift as a "Resolve .nfo Conflict" the
        // user reviews as a diff and applies (or not) themselves, mirroring UpdateMetadataAsync,
        // cast editing, and tag editing.
        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);

        var selected = MovieMetadataFetchDiff.FieldsOf(options).ToLookup(field => saved.Changed(movieId, SavedProperties(field)));
        return new MovieMetadataApplied([.. selected[true]], [.. selected[false]]);

        static string? Newer(string? current, string? incoming) => MovieMetadataFetchDiff.Differs(current, incoming) ? incoming : current;
    }

    /// <summary>What applying the field saves (see <see cref="MovieSaveLog.Changed"/>). Not the genre text, which is worked out
    /// from the movie's tags.</summary>
    private static string[] SavedProperties(MovieMetadataField field) => field switch
    {
        MovieMetadataField.Title => [nameof(Movie.MetaTitle)],
        MovieMetadataField.OriginalTitle => [nameof(Movie.MetaOriginalTitle)],
        MovieMetadataField.ReleaseDate => [nameof(Movie.MetaReleaseDate)],
        MovieMetadataField.Studio => [nameof(Movie.MetaStudio)],
        MovieMetadataField.Label => [nameof(Movie.MetaLabel)],
        MovieMetadataField.Series => [nameof(Movie.MetaSeries)],
        MovieMetadataField.Director => [nameof(Movie.MetaDirector)],
        MovieMetadataField.Runtime => [nameof(Movie.MetaRuntimeMinutes)],
        MovieMetadataField.Description => [nameof(Movie.MetaDescription)],
        MovieMetadataField.Cast => [nameof(Movie.MetaActresses), nameof(Movie.MovieActors)],
        MovieMetadataField.Genres => [nameof(Movie.MovieTags)],
        MovieMetadataField.Cover => [nameof(Movie.MetaCoverUrl), nameof(Movie.MetaBackdropUrl)],
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };
}
