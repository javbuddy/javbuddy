using System.Collections.Concurrent;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Periodic full sync between the configured local library folders and the tracked Movies
/// table — the automatic counterpart to LibraryImport.razor's manual "Discover from Local Library"
/// button, plus the MediaInfo technical rescan that used to be its own task. One run does these
/// things against the same folder-name listing:
///
/// 1. Finds Missing movies whose files have arrived: a Missing movie whose folder (matched the way
///    the rest of the app finds a movie's folder: exact, case-insensitive, zero-padding tolerant)
///    holds a video file becomes Got, and its local .nfo is imported over the metadata stored while it
///    was Missing — the same promotion the per-movie Rescan does (MovieRescanService). A folder with
///    only an .nfo or artwork leaves the movie Missing. An .nfo that can't be read (in any step) changes no stored
///    metadata; the summary names its movie.
/// 2. Discovers new movies: any movie folder with no matching tracked Movie (zero-padding tolerant,
///    so "SAVR-01195" belongs to a tracked "SAVR-1195") is imported as one Got movie (create the row, then
///    apply local .nfo/image metadata onto it). A folder whose name holds more than the code ("ABCD-123-F") is
///    imported as "ABCD-123", unless either of the two is tracked already: then it's that movie's. A folder that can't be
///    read isn't imported: it would be a Got movie without files.
/// 3. Reverts deleted movies: any Got movie whose folder no longer exists goes back to Missing, with
///    its local-file-derived fields cleared via LocalLibraryMetadataMapper.ClearLocalFileData —
///    its version rows (MovieFiles) removed, and likewise any such rows an older revert left on a Missing
///    movie with no recorded root. Descriptive Meta* fields are left alone since they're not tied to the file's presence. Logs a
///    debug message per reverted movie.
/// 4. Probes MediaInfo, including detecting a video file upgrade/replacement: every Got movie gets a
///    cheap file-size/last-write-time check first (RefreshMediaInfoOnlyAsync), and only pays for the
///    expensive native probe when that changed since the last successful probe, or there wasn't one
///    yet. Logs a debug message when the resulting resolution actually differs from what was
///    previously known.
/// 5. Checks each Got movie's folder in one pass, resolving it once (RefreshFolderStateAsync): the
///    sidecar-subtitle and trailer flags (every run — a file can be dropped into an already-probed
///    movie's folder at any time, so this can't share MediaInfo probing's retry gate), descriptive
///    metadata when the .nfo was edited (populated if the movie has none yet; otherwise preserved,
///    since Javbuddy has absolute authority, and the observation time recorded), and a
///    poster/fanart/extrafanart signature — detection only; an actual change is left for
///    ImageCacheTask's own daily recache to pick up.
/// 6. Detects metadata conflicts between local .nfo files and Javbuddy (DetectConflictsAsync).
///
/// A movie step 2 imports is marked Movie.NewArtworkPending; once the probe has recorded its duration the
/// NewMovieArtworkWorker (a background queue, so this run never waits on ffmpeg) generates its missing
/// extrafanart, poster and fanart, per the "New movie artwork" settings.
///
/// A folder that can't be read (wrong permissions, mostly) says nothing about what is in it. It is left for the next run in every
/// step, logged, and counted in the summary (UnreadableFolderLog), and step 3 reverts nothing meanwhile.
///
/// Steps 4 and 5 use a null-stored-value-means-"never observed, establish the baseline, don't log or
/// re-apply" rule (see each MovieLocalRefreshService method) specifically so rolling this feature out to
/// an already-fully-scanned library doesn't fire a false "changed" event. Info in Javbuddy is authoritative.
///
/// Steps 1 to 3 all hinge on knowing which folders currently exist — if every configured root is
/// unreachable (e.g. a network share briefly unmounted, with or without its empty mount folder left behind), that would read as "the whole library was
/// deleted" and revert every Got movie at once. AnyRootReachableAsync guards against that: when no
/// root can be reached the whole run is skipped, leaving the tracked library untouched until the
/// share comes back (every per-movie folder lookup would only fail anyway). When only one root, or a drive mounted in a
/// folder inside a root, can't be reached, step 3 leaves its movies alone (UnreachableFolders).</summary>
public sealed class LibraryRescanTask(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    ILocalLibraryClient localLibraryClient,
    IMovieLocalRefreshService localRefresh,
    ILogger<LibraryRescanTask> logger,
    INfoSyncService nfoSyncService,
    MovieChangeNotifier movieChangeNotifier,
    NewMovieArtworkSignal newMovieArtworkSignal,
    TimeProvider timeProvider,
    TimeSpan? movieChangeNotifyInterval = null) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(24);
    private const int MaxConcurrency = 4;

    private readonly TimeSpan notifyThrottle = movieChangeNotifyInterval ?? TimeSpan.FromSeconds(2);

    public string Name => "Library Rescan";

    public string Slug => "library-rescan";

    public string Description =>
        "Syncs the tracked Movies against your local library folders: marks Wanted movies whose files " +
        "have arrived as Got, discovers new movies, reverts deleted ones to Wanted, and detects video/subtitle/trailer/.nfo/image changes on existing ones.";

    public TimeSpan GetInterval() => DefaultInterval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (!await folderResolver.AnyRootReachableAsync(ct))
        {
            // No folder can be resolved, so every per-movie pass would only fail its lookup (one filesystem
            // round trip per movie per pass); there is nothing to detect or probe.
            movieChangeNotifier.NotifyChanged();
            var unreadableRoots = await LogUnreadableFoldersAsync(ct);
            var offline = DescribeUnreachable(await folderResolver.GetUnreachableFoldersAsync(ct), unreadableRoots);
            return $"no configured local library root is currently reachable{(offline is null ? "" : $" ({offline})")} — skipped new/removed movie detection and the per-movie folder checks"
                + unreadableRoots.Describe();
        }

        // Each stage below reports its own Current/Total range starting back at 0 — a bare
        // Current/Total without a Stage label would otherwise look like progress went backwards
        // partway through a run. Reported unconditionally before each stage (not just from inside
        // its per-item loop) so the label still updates even for a stage with zero items to
        // process (e.g. "Importing new movies" when nothing new was found) instead of leaving the
        // previous stage's label stuck on screen.
        // Taken before the scan: a folder that was offline while scanning but remounted afterwards would
        // otherwise read as reachable, and its never-scanned movies would be reverted.
        var unreachablePaths = await folderResolver.GetUnreachableFoldersAsync(ct);
        var unreachableFolders = new UnreachableFolders(unreachablePaths);

        progress.Report(new TaskProgress(0, null, "Scanning local library folders"));
        var movieFolders = await folderResolver.ListMovieFoldersAsync(ct);
        var folders = new FolderCodeMatcher(movieFolders.SelectMany(f => f.LookupCodes));
        var unreadable = await LogUnreadableFoldersAsync(ct);
        var unreachable = DescribeUnreachable(unreachablePaths, unreadable);

        // Before import, so a folder that belongs to a Missing movie is never imported as a second one,
        // and before the per-movie passes below, so they already cover a promoted movie this run.
        progress.Report(new TaskProgress(0, null, "Finding Wanted movies whose files arrived"));
        var promoted = await PromoteFoundMissingMoviesAsync(folders, unreadable, progress, ct);

        progress.Report(new TaskProgress(0, null, "Importing new movies"));
        var imported = await ImportNewMoviesAsync(movieFolders, unreadable, progress, ct);

        progress.Report(new TaskProgress(0, null, "Reverting deleted movies"));
        var (reverted, notFoundButKept) = await RevertDeletedMoviesAsync(folders, unreachableFolders, unreadable, ct);

        var probed = await ProbeMediaInfoAsync(unreadable, progress, ct);
        await FillPromotedRuntimesAsync(promoted, ct);
        // MediaInfo has now recorded the durations the artwork frames are taken by (NewMovieArtworkWorker).
        newMovieArtworkSignal.Signal();
        var folderStateSynced = await SyncFolderStateAsync(unreadable, progress, ct);
        var (conflictsDetected, unreadableNfos) = await DetectConflictsAsync(progress, ct);
        // A promoted movie kept its metadata even when the file has become readable since.
        unreadableNfos = [.. promoted.Where(p => p.NfoReadError is not null).Select(p => p.Code).Union(unreadableNfos).Order(StringComparer.OrdinalIgnoreCase)];

        movieChangeNotifier.NotifyChanged();

        return $"{movieFolders.Count} folders scanned, {promoted.Count} Wanted movie(s) found and marked Got, {imported} new movie(s) imported, "
            + $"{reverted} movie(s) reverted to Wanted (file no longer found), {probed}, {folderStateSynced}"
            + (notFoundButKept > 0 ? $", {notFoundButKept} movie(s) not found but left as they are, since a folder that couldn't be read may hold them" : "")
            + $", {conflictsDetected}"
            + DescribeUnreadableNfos(unreadableNfos)
            + unreadable.Describe()
            + (unreachable is not null ? $", movies in an unreachable library folder left as they are ({unreachable})" : "");
    }

    private const int MaxUnreadableNfosNamed = 20;

    private static string DescribeUnreadableNfos(IReadOnlyList<string> codes)
    {
        if (codes.Count == 0) return "";

        var more = codes.Count > MaxUnreadableNfosNamed ? $" and {codes.Count - MaxUnreadableNfosNamed} more" : "";
        return $", {codes.Count} .nfo file(s) couldn't be read, so the stored metadata was kept ({string.Join(", ", codes.Take(MaxUnreadableNfosNamed))}{more})";
    }

    /// <summary>The folders one run couldn't read: each is logged once, however many steps come across it, and the summary has
    /// their number.</summary>
    private sealed class UnreadableFolderLog(ILogger logger)
    {
        private readonly ConcurrentDictionary<string, byte> folders = new(StringComparer.Ordinal);

        public void Add(string folder, Exception? reason = null)
        {
            if (!folders.TryAdd(folder, 0)) return;
            logger.LogWarning("Library folder {Folder} couldn't be read{Reason}, so it was skipped. Check that the user Javbuddy runs as may read it",
                folder, reason is null ? "" : $" ({reason.Message.TrimEnd('.')})");
        }

        public bool Contains(string folder) => folders.Keys.Any(unreadable => UnreachableFolders.IsSameFolder(unreadable, folder));

        public string Describe() => folders.Count switch
        {
            0 => "",
            1 => ", 1 folder couldn't be read (the log names it)",
            var count => $", {count} folders couldn't be read (the log names them)",
        };
    }

    private async Task<UnreadableFolderLog> LogUnreadableFoldersAsync(CancellationToken ct)
    {
        var unreadable = new UnreadableFolderLog(logger);
        foreach (var folder in await folderResolver.ListUnreadableFoldersAsync(ct)) unreadable.Add(folder);
        return unreadable;
    }

    /// <summary>Notes the movie's folder as unreadable if that is why an operation on it failed with
    /// <paramref name="reason"/>, or without an exception. Never throws for the folder itself.</summary>
    private async Task NoteIfUnreadableAsync(UnreadableFolderLog unreadable, string code, Exception? reason, CancellationToken ct)
    {
        // Something was deleted under the run, which says nothing about the folder.
        if (reason is FileNotFoundException or DirectoryNotFoundException) reason = null;
        string? folder = null;
        try
        {
            folder = await folderResolver.ResolveMovieFolderPathAsync(code, ct);
            if (reason is null && folder is not null) MovieFolderFiles.EnsureReadable(folder);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Gone meanwhile, which the next run judges.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = ex;
        }
        if (reason is not null) unreadable.Add(folder ?? code, reason);
    }

    /// <summary>Names the unreachable folders and why, in the log too, or null when there are none. One that can't be read is
    /// left out: it is reported as that, and isn't missing or empty.</summary>
    private string? DescribeUnreachable(List<string> unreachable, UnreadableFolderLog unreadable)
    {
        var folders = unreachable.Where(folder => !unreadable.Contains(folder)).ToList();
        if (folders.Count == 0) return null;

        foreach (var folder in folders)
        {
            logger.LogWarning("Library folder {Folder} isn't reachable ({Reason}), so its movies are left as they are", folder, UnreachableFolders.Reason);
        }
        return string.Join("; ", folders.Select(folder => $"\"{folder}\" is {UnreachableFolders.Reason}"));
    }

    /// <summary>Promotes every Missing movie whose folder now holds a video file to Got, the way the
    /// per-movie Rescan does (MovieRescanService): the folder's .nfo is imported over the metadata stored
    /// while the movie was Missing, since that could only ever have been a guess. The folder listing
    /// pre-filters the candidates, so only a Missing movie that plausibly has a folder costs a lookup —
    /// a miss is the expensive case (see LibraryFolderResolver's root folder index). Media info, the folder
    /// state and LocalRootPath are left to the per-movie passes that follow in the same run.</summary>
    private async Task<List<PromotedMovie>> PromoteFoundMissingMoviesAsync(FolderCodeMatcher folders, UnreadableFolderLog unreadable, IProgress<TaskProgress> progress, CancellationToken ct)
    {
        List<(int Id, string Code)> candidates;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var missing = await db.Movies
                .Where(m => m.Status == MovieStatus.Missing)
                .Select(m => new { m.Id, m.Code })
                .ToListAsync(ct);
            candidates = missing.Where(m => folders.Matches(m.Code)).Select(m => (m.Id, m.Code)).ToList();
        }

        var promoted = new List<PromotedMovie>();
        var processed = 0;
        foreach (var chunk in candidates.Chunk(ApplyChunkSize))
        {
            // The folders are read first, then the chunk is applied in one go, on one context, with the actor
            // and tag catalogs loaded once for it instead of once per movie.
            var found = new List<(int Id, LocalMovieMetadata Metadata)>();
            foreach (var (id, code) in chunk)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var local = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
                    // Only a video file makes the movie Got: an .nfo or artwork on its own isn't the movie.
                    if (local.Found && local.Metadata is { VideoFiles.Count: > 0 } metadata)
                    {
                        found.Add((id, metadata));
                    }
                    else
                    {
                        // An unreadable folder looks like one without a video.
                        await NoteIfUnreadableAsync(unreadable, code, null, ct);
                    }
                }
                // As in import: one folder's I/O trouble leaves that movie Missing until the next run.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await NoteIfUnreadableAsync(unreadable, code, ex, ct);
                }
                progress.Report(new TaskProgress(++processed, candidates.Count, "Finding Wanted movies whose files arrived"));
            }

            // A movie changed elsewhere while its folder's metadata was applied is read again and redone; one that keeps
            // changing (or was marked Got meanwhile) is left for the next run.
            for (var tries = 0; found.Count > 0 && tries < MovieConcurrency.MaxAttempts; tries++)
            {
                var (done, skipped) = await PromoteChunkAsync(found, ct);
                promoted.AddRange(done);
                found = found.Where(f => skipped.Contains(f.Id)).ToList();
            }
        }

        if (promoted.Count > 0)
        {
            movieChangeNotifier.NotifyChanged();
        }
        return promoted;
    }

    /// <summary>How many movies are applied on one context (and under one hold of the tag lock) at a time.</summary>
    private const int ApplyChunkSize = 100;

    /// <summary>A movie marked Got, with whether its folder has no .nfo or why that couldn't be read.</summary>
    private sealed record PromotedMovie(int Id, string Code, bool NfoIsGenerated, string? NfoReadError);

    /// <summary>Marks the chunk's movies Got and applies their folders' metadata; returns the promoted movies, and the ids of those not saved because they were changed
    /// elsewhere meanwhile. A movie that is no longer Missing is left alone.</summary>
    private async Task<(List<PromotedMovie> Promoted, IReadOnlyCollection<int> Skipped)> PromoteChunkAsync(List<(int Id, LocalMovieMetadata Metadata)> found, CancellationToken ct)
    {
        var promoted = new List<PromotedMovie>();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = found.Select(f => f.Id).ToList();
        var movies = (await db.Movies.Where(m => ids.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var actors = await MovieActorAssociation.LoadActorIndexAsync(db, ct);
        // Held until the chunk is saved, so a tag created here is committed before another writer can look for it.
        using var tags = await TagNormalization.TagNormalizationSession.StartAsync(db, ct);

        foreach (var (id, metadata) in found)
        {
            if (!movies.TryGetValue(id, out var movie) || movie.Status != MovieStatus.Missing) continue;

            movie.Status = MovieStatus.Got;
            LocalLibraryMetadataMapper.ApplyDescriptiveMetadata(movie, metadata, timeProvider.GetUtcNow().UtcDateTime);
            await MovieActorAssociation.SynchronizeAsync(db, movie, actors, ct);
            if (metadata.HasNfoMetadata)
            {
                await tags.ApplyAsync(movie, metadata.Genres, ct);
            }
            promoted.Add(new PromotedMovie(id, movie.Code, metadata.IsGenerated, metadata.NfoReadError));
            logger.LogDebug("Local video file found for Wanted movie {Code} — marked Got", movie.Code);
        }

        var skipped = await tags.SaveAsync(ct);
        promoted.RemoveAll(p => skipped.Contains(p.Id));
        return (promoted, skipped);
    }

    /// <summary>Applying a promoted movie's .nfo blanks a runtime it lacks, so once ProbeMediaInfoAsync has
    /// recorded the video's duration the runtime is taken from that — as the per-movie Rescan does.</summary>
    private async Task FillPromotedRuntimesAsync(List<PromotedMovie> promoted, CancellationToken ct)
    {
        if (promoted.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = promoted.Select(p => p.Id).ToList();
        var movies = await db.Movies.Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        foreach (var item in promoted)
        {
            if (!movies.TryGetValue(item.Id, out var movie)) continue;
            LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(movie, new LocalMovieMetadata { IsGenerated = item.NfoIsGenerated, NfoReadError = item.NfoReadError });
        }
        // Only a runtime somebody just set conflicts, and theirs stays.
        await db.SaveSkippingConflictsAsync(ct);
    }

    /// <summary>Imports each folder that isn't a tracked movie's (whatever that movie's status) as one Got movie, with the
    /// code within its name when it has one of its own. A folder is a tracked movie's when either its whole name or that
    /// code is tracked: a tracked "ABCD-123-F" keeps its folder from being added as "ABCD-123" too. Earlier versions added
    /// both, and those pairs stay as they are. A code that differs from a tracked one only in zero-padding ("SAVR-01195" for
    /// "SAVR-1195") is that movie's, but a longer-named folder with such a code is added under its whole name when the
    /// movie reads another folder: nothing would show its files otherwise.</summary>
    private async Task<int> ImportNewMoviesAsync(List<LibraryMovieFolder> folders, UnreadableFolderLog unreadable, IProgress<TaskProgress> progress, CancellationToken ct)
    {
        List<string> trackedCodes;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            trackedCodes = await db.Movies.Select(m => m.Code).ToListAsync(ct);
        }

        var tracked = new FolderCodeMatcher(trackedCodes);
        var claimed = FindClaimedFolders(folders, trackedCodes);
        var newCodes = folders
            .Where(f => !tracked.Matches(f.Name) && !claimed.Contains(f))
            .Select(f => f.Code is { } code && !tracked.Matches(code) ? code : f.Name)
            .ToList();
        if (newCodes.Count == 0) return 0;

        var imported = 0;
        var processed = 0;
        var lastMovieChangeNotifyAt = timeProvider.GetUtcNow().UtcDateTime;
        using var semaphore = new SemaphoreSlim(MaxConcurrency);
        // The plays of deleted movies, read once per chunk rather than for each movie.
        var orphaned = await LoadOrphanedPlaybacksAsync(ct);

        foreach (var chunk in newCodes.Chunk(ApplyChunkSize))
        {
            // Create the rows and read the folders concurrently (that's the slow part), then apply the chunk's
            // metadata on one context with the actor and tag catalogs loaded once for it.
            var read = await Task.WhenAll(chunk.Select(async code =>
            {
                await semaphore.WaitAsync(ct);
                try
                {
                    return await CreateAndReadAsync(code, orphaned, ct);
                }
                // One folder's I/O trouble (permission-denied, a corrupt/inaccessible entry — see
                // ProbeMediaInfoAsync's comment below) must not take out the whole batch via
                // Task.WhenAll; just leave that code untracked for this run and retry it next time.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await NoteIfUnreadableAsync(unreadable, code, ex, ct);
                    return null;
                }
                // Added by somebody else since the tracked codes were read: theirs stays.
                catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
                {
                    return null;
                }
                finally
                {
                    var done = Interlocked.Increment(ref processed);
                    progress.Report(new TaskProgress(done, newCodes.Count, "Importing new movies"));
                    semaphore.Release();
                }
            }));

            // A movie deleted since that read isn't in it, so what this chunk's movies missed is looked for in the next one.
            orphaned = await LoadOrphanedPlaybacksAsync(ct);
            await ReconnectMissedPlaybacksAsync(chunk, orphaned, ct);

            var rows = read.OfType<ImportedRow>().ToList();
            var toApply = rows.Where(r => r.Metadata is not null).ToList();
            // As in promoting: a movie changed elsewhere meanwhile is read again and redone.
            for (var tries = 0; toApply.Count > 0 && tries < MovieConcurrency.MaxAttempts; tries++)
            {
                var skipped = await ApplyImportedChunkAsync(toApply, keepExisting: tries > 0, ct);
                toApply = toApply.Where(r => skipped.Contains(r.MovieId)).ToList();
            }
            imported += rows.Count;

            if (timeProvider.GetUtcNow().UtcDateTime - lastMovieChangeNotifyAt >= notifyThrottle)
            {
                lastMovieChangeNotifyAt = timeProvider.GetUtcNow().UtcDateTime;
                movieChangeNotifier.NotifyChanged();
            }
        }

        if (imported > 0)
        {
            movieChangeNotifier.NotifyChanged();
        }

        return imported;
    }

    /// <summary>The folders the tracked codes find, in the order LibraryFolderResolver looks: the exact name or code, then
    /// zero-padding tolerant, with a folder's whole name before the code within one.</summary>
    private static HashSet<LibraryMovieFolder> FindClaimedFolders(List<LibraryMovieFolder> folders, List<string> trackedCodes)
    {
        var byCode = new Dictionary<string, LibraryMovieFolder>(StringComparer.OrdinalIgnoreCase);
        var byPaddingKey = new Dictionary<string, LibraryMovieFolder>(StringComparer.Ordinal);
        foreach (var (code, folder) in folders.Select(f => (f.Name, f)).Concat(folders.Where(f => f.Code is not null).Select(f => (f.Code!, f))))
        {
            byCode.TryAdd(code, folder);
            if (CodeNormalization.GetZeroPaddingToleranceKey(code) is { } key) byPaddingKey.TryAdd(key, folder);
        }

        var claimed = new HashSet<LibraryMovieFolder>();
        foreach (var code in trackedCodes)
        {
            if (byCode.TryGetValue(code, out var folder)
                || CodeNormalization.GetZeroPaddingToleranceKey(code) is { } key && byPaddingKey.TryGetValue(key, out folder))
            {
                claimed.Add(folder);
            }
        }
        return claimed;
    }

    private async Task<OrphanedPlaybacks> LoadOrphanedPlaybacksAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await OrphanedPlaybacks.LoadAsync(db, ct);
    }

    private async Task ReconnectMissedPlaybacksAsync(string[] codes, OrphanedPlaybacks orphaned, CancellationToken ct)
    {
        var missed = codes.Where(orphaned.Has).ToList();
        if (missed.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Read again: a folder of the chunk may not have become a movie, or its movie may be gone or renamed by now.
        var movies = await db.Movies.AsNoTracking().Where(m => missed.Contains(m.Code)).ToListAsync(ct);
        foreach (var movie in movies) await orphaned.ReconnectAsync(db, movie, ct);
    }

    private sealed record ImportedRow(int MovieId, LocalMovieMetadata? Metadata);

    /// <summary>Saves the new Got row for a folder and reads its folder; the metadata is null when it has none. Null, with nothing
    /// saved, for a folder that is listed but can't be found: deleted meanwhile, or the folder above it may not be entered.
    /// Throws, before anything is saved, when the folder itself can't be read.</summary>
    private async Task<ImportedRow?> CreateAndReadAsync(string code, OrphanedPlaybacks orphaned, CancellationToken ct)
    {
        if (await folderResolver.ResolveMovieFolderPathAsync(code, ct) is not { } folder) return null;
        MovieFolderFiles.EnsureReadable(folder);

        var movie = new Movie { Code = code, Status = MovieStatus.Got, ContentType = MovieAddService.ContentTypeFor(code), NewArtworkPending = true };
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.Movies.Add(movie);
            await DeletedMovieHistory.ClearAsync(db, code, ct);
            await db.SaveChangesAsync(ct);
            await orphaned.ReconnectAsync(db, movie, ct);
        }

        var local = await localLibraryClient.TryGetMetadataAsync(code, ct);
        return new ImportedRow(movie.Id, local.Found ? local.Metadata : null);
    }

    /// <summary>Applies the folders' metadata and returns the ids of the movies not saved because they were changed
    /// elsewhere meanwhile. With <paramref name="keepExisting"/> (the redo of those) a movie that has metadata by now
    /// keeps it: it was edited, or a manual rescan imported the same folder.</summary>
    private async Task<IReadOnlyCollection<int>> ApplyImportedChunkAsync(List<ImportedRow> rows, bool keepExisting, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var ids = rows.Select(r => r.MovieId).ToList();
        var movies = (await db.Movies.Where(m => ids.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var actors = await MovieActorAssociation.LoadActorIndexAsync(db, ct);
        // Held until the chunk is saved, so a tag created here is committed before another writer can look for it.
        using var tags = await TagNormalization.TagNormalizationSession.StartAsync(db, ct);

        foreach (var row in rows)
        {
            if (!movies.TryGetValue(row.MovieId, out var tracked)) continue;
            if (keepExisting && LocalLibraryMetadataMapper.HasExistingMetadata(tracked)) continue;

            var metadata = row.Metadata!;
            LocalLibraryMetadataMapper.Apply(tracked, metadata, timeProvider.GetUtcNow().UtcDateTime);
            LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(tracked, metadata);
            await MovieActorAssociation.SynchronizeAsync(db, tracked, actors, ct);
            if (metadata.HasNfoMetadata)
            {
                await tags.ApplyAsync(tracked, metadata.Genres, ct);
            }
        }

        return await tags.SaveAsync(ct);
    }

    /// <summary>Reverts any Got movie whose folder isn't in the current listing back to Missing,
    /// clearing the local-file-derived fields that no longer describe anything real, and logs a
    /// debug message per reverted movie so the revert isn't silent. Movies in an unreachable folder
    /// are skipped, since the scan never looked inside it. While any folder can't be read no movie is reverted: it may have been
    /// moved in there. Returns the number of reverted movies and of those left alone for that reason.</summary>
    private async Task<(int Reverted, int NotFoundButKept)> RevertDeletedMoviesAsync(FolderCodeMatcher folders, UnreachableFolders unreachableFolders, UnreadableFolderLog unreadable, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Only what the check needs, untracked: the Got movies are most of the library.
        var gotMovies = await db.Movies
            .Where(m => m.Status == MovieStatus.Got)
            .Select(m => new { m.Id, Location = new MovieLocation(m.Code, m.LocalRootPath, m.LocalGroupFolder) })
            .ToListAsync(ct);

        var candidates = new List<(int Id, MovieLocation Location)>();
        foreach (var movie in gotMovies)
        {
            if (folders.Matches(movie.Location.Code)) continue;

            // The scan never looked inside an offline folder, so absence there proves nothing. A movie
            // with no recorded root could be on any root, so it's only judged when everything is reachable.
            if (unreachableFolders.MayHide(movie.Location.Root, movie.Location.GroupFolder)) continue;

            candidates.Add((movie.Id, movie.Location));
        }

        // The listing was taken before the promote and import phases, which can take minutes, so a folder that
        // appeared since (the torrent sorter organizing a movie, a manual Rescan) is missing from it. Look each
        // candidate's folder up afresh: only a folder that is really gone reverts the movie. The
        // listing may also have been a kept one, older than a drive's mount.
        if (candidates.Count > 0) folderResolver.ForgetFolderIndexes();
        // One walk for the lookups and for what it couldn't read: a later one may be able to read the folder that hid a movie.
        using var heldIndexes = candidates.Count > 0 ? folderResolver.HoldFolderIndexes() : null;
        var gone = new List<(int Id, MovieLocation Location)>();
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (string.IsNullOrWhiteSpace(await folderResolver.ResolveMovieFolderPathAsync(candidate.Location.Code, ct)))
                {
                    gone.Add(candidate);
                }
            }
            // A folder that can't be read proves nothing either way: leave the movie as it is until the next run.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(candidate.Location.Code, ex);
            }
        }

        var notFoundButKept = 0;
        // Not the list from the start of the run: the lookups above walked the folders again.
        if (gone.Count > 0 && await folderResolver.ListUnreadableFoldersAsync(ct) is { Count: > 0 } unreadableNow)
        {
            unreadableNow.ForEach(folder => unreadable.Add(folder));
            notFoundButKept = gone.Count;
            gone.Clear();
        }

        var reverted = 0;
        foreach (var chunk in gone.Chunk(ApplyChunkSize))
        {
            // Asked again after the lookups: a folder that went offline since the run started hides its movies from them too.
            var offlineNow = new UnreachableFolders(await folderResolver.GetUnreachableFoldersAsync([.. chunk.Select(c => c.Location)], ct));
            var ids = chunk.Where(c => !offlineNow.MayHide(c.Location.Root, c.Location.GroupFolder)).Select(c => c.Id).ToList();
            if (ids.Count == 0) continue;

            // Only the movies to revert are tracked. Status is checked again on the loaded row, so one that left
            // Got since the projection above isn't touched.
            var movies = await db.Movies.Include(m => m.MovieFiles)
                .Where(m => ids.Contains(m.Id) && m.Status == MovieStatus.Got)
                .AsSingleQuery()
                .ToListAsync(ct);
            foreach (var movie in movies)
            {
                movie.Status = MovieStatus.Missing;
                LocalLibraryMetadataMapper.ClearLocalFileData(movie);
                db.MovieFiles.RemoveRange(movie.MovieFiles);
                logger.LogDebug("Local file no longer found for {Code} — reverted to Wanted", movie.Code);
            }

            // One whose file details changed meanwhile isn't gone after all; the next run looks at it again.
            var skipped = await db.SaveSkippingConflictsAsync(ct);
            reverted += movies.Count - skipped.Count;
            db.ChangeTracker.Clear();
        }

        // Earlier versions reverted a movie without removing its version rows. A non-Got movie with no
        // recorded root has no files, but only when every folder is reachable could it not be in an offline one.
        // There are hardly ever any, and asking for the unreadable folders can walk every root again, so that comes last.
        var leftovers = db.MovieFiles.Where(f => f.Movie.Status != MovieStatus.Got && f.Movie.LocalRootPath == null);
        if (!unreachableFolders.MayHide(null, null)
            && await leftovers.AnyAsync(ct)
            && (await folderResolver.ListUnreadableFoldersAsync(ct)).Count == 0)
        {
            // One statement, so a row deleted or a movie promoted meanwhile can't fail the run.
            await leftovers.ExecuteDeleteAsync(ct);
        }

        if (reverted > 0)
        {
            movieChangeNotifier.NotifyChanged();
        }
        return (reverted, notFoundButKept);
    }

    /// <summary>Probes MediaInfo (and, since RefreshMediaInfoOnlyAsync now checks the video file's
    /// size/last-write time first, detects a video file upgrade/replacement too) — see the class
    /// doc. Runs against every Got movie, not a MediaScannedAt/MediaScanError-filtered subset,
    /// since that eligibility check now lives inside RefreshMediaInfoOnlyAsync itself (cheap to call
    /// even when it turns out there's nothing to do).
    ///
    /// A file that can't be looked at (a
    /// permission-denied entry) throws UnauthorizedAccessException out of RefreshMediaInfoOnlyAsync. Left uncaught,
    /// that exception would fail the shared Task.WhenAll below and abort probing for every other
    /// movie in the batch too — one bad folder is counted as failed instead (see RunPerMovieAsync).</summary>
    private async Task<string> ProbeMediaInfoAsync(UnreadableFolderLog unreadable, IProgress<TaskProgress> progress, CancellationToken ct) =>
        await RunPerMovieAsync(unreadable, progress, ct, localRefresh.RefreshMediaInfoOnlyAsync, "Probing MediaInfo", "probed", "MediaInfo for");

    /// <summary>One pass over every Got movie that, with the folder resolved once, recomputes the sidecar
    /// subtitle and trailer flags (every run — a file can appear at any time, independent of
    /// MediaInfo's retry gate), re-applies descriptive metadata when the .nfo was edited since last
    /// checked (see the class doc for the null-baseline guard against a whole-library false-positive
    /// on rollout), and detects a poster/fanart/extrafanart change — actually recaching is left to
    /// ImageCacheTask's own daily freshness check.</summary>
    private async Task<string> SyncFolderStateAsync(UnreadableFolderLog unreadable, IProgress<TaskProgress> progress, CancellationToken ct) =>
        await RunPerMovieAsync(unreadable, progress, ct, localRefresh.RefreshFolderStateAsync, "Syncing subtitles, trailers, .nfo files and images", "checked", "folder contents for");

    /// <summary>Checks every Got movie's .nfo; returns the summary text and the codes whose .nfo couldn't be read.</summary>
    private async Task<(string Summary, IReadOnlyList<string> UnreadableNfos)> DetectConflictsAsync(IProgress<TaskProgress> progress, CancellationToken ct)
    {
        var result = await nfoSyncService.DetectAllMovieConflictsAsync(progress, ct);
        return ($"{result.ConflictsFoundCount} .nfo conflict(s) detected", [.. result.Conflicts.Where(c => c.Unreadable).Select(c => c.MovieCode)]);
    }

    /// <summary>Shared shape for every per-movie sync phase above: query every Got movie with a
    /// code, call the given per-movie operation with bounded concurrency, and count successes —
    /// resilient to any one movie's I/O trouble (see ProbeMediaInfoAsync's doc) rather than letting
    /// it abort the whole batch via Task.WhenAll.</summary>
    private async Task<string> RunPerMovieAsync(
        UnreadableFolderLog unreadable,
        IProgress<TaskProgress> progress,
        CancellationToken ct,
        Func<int, CancellationToken, Task<OperationResult>> operation,
        string stage,
        string verb,
        string? subject = null)
    {
        progress.Report(new TaskProgress(0, null, stage));

        List<(int Id, string Code)> movies;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movies = (await db.Movies
                .Where(m => m.Status == MovieStatus.Got)
                .Select(m => new { m.Id, m.Code })
                .ToListAsync(ct)).Select(m => (m.Id, m.Code)).ToList();
        }

        var processed = 0;
        var succeeded = 0;
        using var semaphore = new SemaphoreSlim(MaxConcurrency);

        var tasks = movies.Select(async movie =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var result = await operation(movie.Id, ct);
                if (result.Success) Interlocked.Increment(ref succeeded);
                else await NoteIfUnreadableAsync(unreadable, movie.Code, null, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await NoteIfUnreadableAsync(unreadable, movie.Code, ex, ct);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // The movie (or one of its files) kept being changed elsewhere, or was deleted: the next run catches up.
                logger.LogDebug(ex, "{Stage}: movie {MovieId} was changed elsewhere meanwhile, skipped", stage, movie.Id);
            }
            finally
            {
                var done = Interlocked.Increment(ref processed);
                progress.Report(new TaskProgress(done, movies.Count, stage));
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        var subjectPart = subject is null ? "" : $" {subject}";
        return $"{verb}{subjectPart} {succeeded}/{processed} Got movies";
    }

    /// <summary>Whether a movie code has a folder in a set of codes, compared the way
    /// LibraryFolderResolver finds a movie's folder: case-insensitively, then zero-padding tolerant
    /// (CodeNormalization.GetZeroPaddingToleranceKey), so "SAVR-1195" and a "SAVR-01195" folder are the
    /// same movie in every step of this task.</summary>
    private sealed class FolderCodeMatcher
    {
        private readonly HashSet<string> codes;
        private readonly HashSet<string> paddingKeys;

        public FolderCodeMatcher(IEnumerable<string> codes)
        {
            this.codes = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
            paddingKeys = this.codes
                .Select(CodeNormalization.GetZeroPaddingToleranceKey)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        }

        public bool Matches(string code) =>
            codes.Contains(code)
            || CodeNormalization.GetZeroPaddingToleranceKey(code) is { } key && paddingKeys.Contains(key);
    }
}
