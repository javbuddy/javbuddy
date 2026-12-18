using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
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
///    only an .nfo or artwork leaves the movie Missing.
/// 2. Discovers new movies: any top-level folder with no matching tracked Movie (zero-padding tolerant,
///    so "SAVR-01195" belongs to a tracked "SAVR-1195") is imported as Got, exactly like
///    LibraryImport.razor's Discover flow (create the row, then apply local .nfo/image metadata onto it).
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
/// Steps 4 and 5 use a null-stored-value-means-"never observed, establish the baseline, don't log or
/// re-apply" rule (see each LocalLibraryClient method) specifically so rolling this feature out to
/// an already-fully-scanned library doesn't fire a false "changed" event. Info in Javbuddy is authoritative.
///
/// Steps 1 to 3 all hinge on knowing which folders currently exist — if every configured root is
/// unreachable (e.g. a network share briefly unmounted), that would read as "the whole library was
/// deleted" and revert every Got movie at once. AnyRootReachableAsync guards against that: when no
/// root can be reached the whole run is skipped, leaving the tracked library untouched until the
/// share comes back (every per-movie folder lookup would only fail anyway).</summary>
public class LibraryRescanTask(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalLibraryClient localLibraryClient,
    ILogger<LibraryRescanTask> logger,
    INfoSyncService? nfoSyncService = null,
    MovieChangeNotifier? movieChangeNotifier = null,
    TimeSpan? movieChangeNotifyInterval = null,
    NewMovieArtworkSignal? newMovieArtworkSignal = null) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(24);
    private const int MaxConcurrency = 4;

    private readonly TimeSpan notifyThrottle = movieChangeNotifyInterval ?? TimeSpan.FromSeconds(2);

    public string Name => "Library Rescan";

    public string Description =>
        "Syncs the tracked Movies against your local library folders: marks Missing movies whose files " +
        "have arrived as Got, discovers new movies, reverts deleted ones to Missing, and detects video/subtitle/trailer/.nfo/image changes on existing ones.";

    public TimeSpan GetInterval() => DefaultInterval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        if (!await localLibraryClient.AnyRootReachableAsync(ct))
        {
            // No folder can be resolved, so every per-movie pass would only fail its lookup (one filesystem
            // round trip per movie per pass); there is nothing to detect or probe.
            movieChangeNotifier?.NotifyChanged();
            return "no configured local library root is currently reachable — skipped new/removed movie detection and the per-movie folder checks";
        }

        // Each stage below reports its own Current/Total range starting back at 0 — a bare
        // Current/Total without a Stage label would otherwise look like progress went backwards
        // partway through a run. Reported unconditionally before each stage (not just from inside
        // its per-item loop) so the label still updates even for a stage with zero items to
        // process (e.g. "Importing new movies" when nothing new was found) instead of leaving the
        // previous stage's label stuck on screen.
        // Taken before the scan: a root that was offline while scanning but remounted afterwards would
        // otherwise read as reachable, and its never-scanned movies would be reverted.
        var unreachableRoots = new UnreachableRoots(await localLibraryClient.GetUnreachableRootPathsAsync(ct));

        progress.Report(new TaskProgress(0, null, "Scanning local library folders"));
        var folderCodes = await localLibraryClient.ListMovieCodesAsync(ct);
        var folders = new FolderCodeMatcher(folderCodes);

        // Before import, so a folder that belongs to a Missing movie is never imported as a second one,
        // and before the per-movie passes below, so they already cover a promoted movie this run.
        progress.Report(new TaskProgress(0, null, "Finding Missing movies whose files arrived"));
        var promoted = await PromoteFoundMissingMoviesAsync(folders, progress, ct);

        progress.Report(new TaskProgress(0, null, "Importing new movies"));
        var imported = await ImportNewMoviesAsync(folderCodes, progress, ct);

        progress.Report(new TaskProgress(0, null, "Reverting deleted movies"));
        var reverted = await RevertDeletedMoviesAsync(folders, unreachableRoots, ct);

        var probed = await ProbeMediaInfoAsync(progress, ct);
        await FillPromotedRuntimesAsync(promoted, ct);
        // MediaInfo has now recorded the durations the artwork frames are taken by (NewMovieArtworkWorker).
        newMovieArtworkSignal?.Signal();
        var folderStateSynced = await SyncFolderStateAsync(progress, ct);
        var conflictsDetected = await DetectConflictsAsync(progress, ct);

        movieChangeNotifier?.NotifyChanged();

        return $"{folderCodes.Count} folders scanned, {promoted.Count} Missing movie(s) found and marked Got, {imported} new movie(s) imported, "
            + $"{reverted} movie(s) reverted to Missing (file no longer found), {probed}, {folderStateSynced}"
            + (conflictsDetected is not null ? $", {conflictsDetected}" : "");
    }

    /// <summary>Promotes every Missing movie whose folder now holds a video file to Got, the way the
    /// per-movie Rescan does (MovieRescanService): the folder's .nfo is imported over the metadata stored
    /// while the movie was Missing, since that could only ever have been a guess. The folder listing
    /// pre-filters the candidates, so only a Missing movie that plausibly has a folder costs a lookup —
    /// a miss is the expensive case (see LocalLibraryClient's root folder index). Media info, the folder
    /// state and LocalRootPath are left to the per-movie passes that follow in the same run. Returns each
    /// promoted movie with whether its folder had an .nfo, for FillPromotedRuntimesAsync.</summary>
    private async Task<List<(int Id, bool NfoIsGenerated)>> PromoteFoundMissingMoviesAsync(FolderCodeMatcher folders, IProgress<TaskProgress> progress, CancellationToken ct)
    {
        List<(int Id, string Code)> candidates;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var missing = await db.Movies
                .Where(m => m.Status == MovieStatus.Missing && m.Code != null)
                .Select(m => new { m.Id, m.Code })
                .ToListAsync(ct);
            candidates = missing.Where(m => folders.Matches(m.Code!)).Select(m => (m.Id, m.Code!)).ToList();
        }

        var promoted = new List<(int Id, bool NfoIsGenerated)>();
        var processed = 0;
        foreach (var (id, code) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await PromoteOneAsync(id, code, ct) is { } nfoIsGenerated)
                {
                    promoted.Add((id, nfoIsGenerated));
                }
            }
            // As in import: one folder's I/O trouble leaves that movie Missing until the next run.
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            progress.Report(new TaskProgress(++processed, candidates.Count, "Finding Missing movies whose files arrived"));
        }

        if (promoted.Count > 0)
        {
            movieChangeNotifier?.NotifyChanged();
        }
        return promoted;
    }

    /// <summary>Promotes one movie; returns whether its folder's metadata was generated (no .nfo), or null
    /// when it stays Missing.</summary>
    private async Task<bool?> PromoteOneAsync(int movieId, string code, CancellationToken ct)
    {
        // Media info is probed by ProbeMediaInfoAsync later in this run, so not here as well.
        var local = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
        // Only a video file makes the movie Got: an .nfo or artwork on its own isn't the movie.
        if (!local.Found || local.Metadata is not { VideoFiles.Count: > 0 } metadata) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.FindAsync([movieId], ct);
        if (movie is null || movie.Status != MovieStatus.Missing) return null;

        movie.Status = MovieStatus.Got;
        LocalLibraryMetadataMapper.ApplyDescriptiveMetadata(movie, metadata);
        await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
        if (!metadata.IsGenerated)
        {
            await TagNormalization.ApplyToMovieAsync(db, movie, metadata.Genres, ct);
        }
        await db.SaveChangesAsync(ct);
        logger.LogDebug("Local video file found for Missing movie {Code} — marked Got", code);
        return metadata.IsGenerated;
    }

    /// <summary>Applying a promoted movie's .nfo blanks a runtime it lacks, so once ProbeMediaInfoAsync has
    /// recorded the video's duration the runtime is taken from that — as the per-movie Rescan does.</summary>
    private async Task FillPromotedRuntimesAsync(List<(int Id, bool NfoIsGenerated)> promoted, CancellationToken ct)
    {
        if (promoted.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var (id, nfoIsGenerated) in promoted)
        {
            var movie = await db.Movies.FindAsync([id], ct);
            if (movie is null) continue;
            LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(movie, new LocalMovieMetadata { IsGenerated = nfoIsGenerated });
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Mirrors LibraryImport.razor's DiscoverFromLocalLibrary: any folder code with no
    /// existing tracked Movie (regardless of that movie's status) is imported as Got. A folder whose
    /// code differs from a tracked one only in zero-padding ("SAVR-01195" for "SAVR-1195") is that
    /// movie's folder, not a new movie.</summary>
    private async Task<int> ImportNewMoviesAsync(List<string> folderCodes, IProgress<TaskProgress> progress, CancellationToken ct)
    {
        FolderCodeMatcher tracked;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            tracked = new FolderCodeMatcher(await db.Movies.Where(m => m.Code != null).Select(m => m.Code!).ToListAsync(ct));
        }

        var newCodes = folderCodes.Where(c => !tracked.Matches(c)).ToList();
        if (newCodes.Count == 0) return 0;

        var imported = 0;
        var processed = 0;
        var lastMovieChangeNotifyAt = DateTime.UtcNow;
        var notifyLock = new object();
        using var semaphore = new SemaphoreSlim(MaxConcurrency);

        var tasks = newCodes.Select(async code =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                await ImportOneAsync(code, ct);
                Interlocked.Increment(ref imported);

                if (movieChangeNotifier is not null)
                {
                    var now = DateTime.UtcNow;
                    var shouldNotify = false;
                    lock (notifyLock)
                    {
                        if (now - lastMovieChangeNotifyAt >= notifyThrottle)
                        {
                            lastMovieChangeNotifyAt = now;
                            shouldNotify = true;
                        }
                    }
                    if (shouldNotify)
                    {
                        movieChangeNotifier.NotifyChanged();
                    }
                }
            }
            // One folder's I/O trouble (permission-denied, a corrupt/inaccessible entry — see
            // ProbeMediaInfoAsync's comment below) must not take out the whole batch via
            // Task.WhenAll; just leave that code untracked for this run and retry it next time.
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            finally
            {
                var done = Interlocked.Increment(ref processed);
                progress.Report(new TaskProgress(done, newCodes.Count, "Importing new movies"));
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        if (imported > 0)
        {
            movieChangeNotifier?.NotifyChanged();
        }

        return imported;
    }

    private async Task ImportOneAsync(string code, CancellationToken ct)
    {
        var movie = new Movie { Code = code, Status = MovieStatus.Got, ContentType = MovieAddService.ContentTypeFor(code), NewArtworkPending = true };
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.Movies.Add(movie);
            await DeletedMovieHistory.ClearAsync(db, code, ct);
            await db.SaveChangesAsync(ct);
        }

        var local = await localLibraryClient.TryGetMetadataAsync(code, ct);
        if (!local.Found || local.Metadata is null) return;

        await using var trackedDb = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await trackedDb.Movies.FindAsync(new object[] { movie.Id }, ct);
        if (tracked is null) return;

        LocalLibraryMetadataMapper.Apply(tracked, local.Metadata);
        LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(tracked, local.Metadata);
        await MovieActorAssociation.SynchronizeAsync(trackedDb, tracked, ct);
        if (!local.Metadata.IsGenerated)
        {
            await TagNormalization.ApplyToMovieAsync(trackedDb, tracked, local.Metadata.Genres, ct);
        }
        await trackedDb.SaveChangesAsync(ct);
    }

    /// <summary>Reverts any Got movie whose folder isn't in the current listing back to Missing,
    /// clearing the local-file-derived fields that no longer describe anything real, and logs a
    /// debug message per reverted movie so the revert isn't silent. Movies on an unreachable root
    /// are skipped, since the scan never looked inside it.</summary>
    private async Task<int> RevertDeletedMoviesAsync(FolderCodeMatcher folders, UnreachableRoots unreachableRoots, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var gotMovies = await db.Movies.Include(m => m.MovieFiles).Where(m => m.Status == MovieStatus.Got && m.Code != null).ToListAsync(ct);

        var reverted = 0;
        foreach (var movie in gotMovies)
        {
            if (folders.Matches(movie.Code!)) continue;

            // The scan never looked inside an offline root, so absence there proves nothing. A movie
            // with no recorded root could be on any root, so it's only judged when all are reachable.
            if (unreachableRoots.MayHide(movie.LocalRootPath)) continue;

            movie.Status = MovieStatus.Missing;
            LocalLibraryMetadataMapper.ClearLocalFileData(movie);
            db.MovieFiles.RemoveRange(movie.MovieFiles);
            logger.LogDebug("Local file no longer found for {Code} — reverted to Missing", movie.Code);
            reverted++;
        }

        // Earlier versions reverted a movie without removing its version rows. A non-Got movie with no
        // recorded root has no files, but only when every root is reachable could it not be on an offline one.
        if (!unreachableRoots.MayHide(null))
        {
            var stale = await db.MovieFiles
                .Where(f => f.Movie.Status != MovieStatus.Got && f.Movie.LocalRootPath == null)
                .ToListAsync(ct);
            db.MovieFiles.RemoveRange(stale);
        }

        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct);
        }

        if (reverted > 0)
        {
            movieChangeNotifier?.NotifyChanged();
        }
        return reverted;
    }

    /// <summary>Probes MediaInfo (and, since RefreshMediaInfoOnlyAsync now checks the video file's
    /// size/last-write time first, detects a video file upgrade/replacement too) — see the class
    /// doc. Runs against every Got movie, not a MediaScannedAt/MediaScanError-filtered subset,
    /// since that eligibility check now lives inside RefreshMediaInfoOnlyAsync itself (cheap to call
    /// even when it turns out there's nothing to do).
    ///
    /// A folder that exists but is unreadable (a
    /// permission-denied entry) throws UnauthorizedAccessException out of RefreshMediaInfoOnlyAsync. Left uncaught,
    /// that exception would fail the shared Task.WhenAll below and abort probing for every other
    /// movie in the batch too — one bad folder is counted as failed instead (see RunPerMovieAsync).</summary>
    private async Task<string> ProbeMediaInfoAsync(IProgress<TaskProgress> progress, CancellationToken ct) =>
        await RunPerMovieAsync(progress, ct, localLibraryClient.RefreshMediaInfoOnlyAsync, "Probing MediaInfo", "probed", "MediaInfo for");

    /// <summary>One pass over every Got movie that, with the folder resolved once, recomputes the sidecar
    /// subtitle and trailer flags (every run — a file can appear at any time, independent of
    /// MediaInfo's retry gate), re-applies descriptive metadata when the .nfo was edited since last
    /// checked (see the class doc for the null-baseline guard against a whole-library false-positive
    /// on rollout), and detects a poster/fanart/extrafanart change — actually recaching is left to
    /// ImageCacheTask's own daily freshness check.</summary>
    private async Task<string> SyncFolderStateAsync(IProgress<TaskProgress> progress, CancellationToken ct) =>
        await RunPerMovieAsync(progress, ct, localLibraryClient.RefreshFolderStateAsync, "Syncing subtitles, trailers, .nfo files and images", "checked", "folder contents for");

    private async Task<string?> DetectConflictsAsync(IProgress<TaskProgress> progress, CancellationToken ct)
    {
        if (nfoSyncService is null) return null;
        var result = await nfoSyncService.DetectAllMovieConflictsAsync(progress, ct);
        return $"{result.ConflictsFoundCount} .nfo conflict(s) detected";
    }

    /// <summary>Shared shape for every per-movie sync phase above: query every Got movie with a
    /// code, call the given per-movie operation with bounded concurrency, and count successes —
    /// resilient to any one movie's I/O trouble (see ProbeMediaInfoAsync's doc) rather than letting
    /// it abort the whole batch via Task.WhenAll.</summary>
    private async Task<string> RunPerMovieAsync(
        IProgress<TaskProgress> progress,
        CancellationToken ct,
        Func<int, CancellationToken, Task<OperationResult>> operation,
        string stage,
        string verb,
        string? subject = null)
    {
        progress.Report(new TaskProgress(0, null, stage));

        List<int> movieIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movieIds = await db.Movies
                .Where(m => m.Status == MovieStatus.Got && m.Code != null)
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var processed = 0;
        var succeeded = 0;
        using var semaphore = new SemaphoreSlim(MaxConcurrency);

        var tasks = movieIds.Select(async id =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var result = await operation(id, ct);
                if (result.Success) Interlocked.Increment(ref succeeded);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            finally
            {
                var done = Interlocked.Increment(ref processed);
                progress.Report(new TaskProgress(done, movieIds.Count, stage));
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        var subjectPart = subject is null ? "" : $" {subject}";
        return $"{verb}{subjectPart} {succeeded}/{processed} Got movies";
    }

    /// <summary>Whether a movie code has a folder in a set of codes, compared the way
    /// LocalLibraryClient finds a movie's folder: case-insensitively, then zero-padding tolerant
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
