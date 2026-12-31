using System.Xml;
using System.Xml.Linq;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Tasks;
using Microsoft.EntityFrameworkCore;
using static Javbuddy.Services.Nfo.NfoActorMatching;
using static Javbuddy.Services.Nfo.NfoFieldSync;
using static Javbuddy.Services.Nfo.NfoXmlFormatter;

namespace Javbuddy.Services.Nfo;

public enum ActorNfoMovieStatus
{
    UpToDate,
    WillUpdate,
    NoNfoFound,
    ReadOnly,
    InvalidXml,
    NoMatchingActorInNfo,
    Error
}

public sealed record ActorNfoMoviePreview(
    int MovieId,
    string MovieCode,
    string? MovieTitle,
    string? NfoPath,
    ActorNfoMovieStatus Status,
    IReadOnlyList<string> CurrentNames,
    string ProposedName,
    string? ErrorMessage = null);

public sealed record ActorNfoSyncPreviewResult(
    int ActorId,
    string CanonicalName,
    IReadOnlyList<ActorNfoMoviePreview> Movies)
{
    public int TotalMovies => Movies.Count;
    public int WillUpdateCount => Movies.Count(m => m.Status == ActorNfoMovieStatus.WillUpdate);
    public int UpToDateCount => Movies.Count(m => m.Status == ActorNfoMovieStatus.UpToDate);
    public int NoNfoCount => Movies.Count(m => m.Status == ActorNfoMovieStatus.NoNfoFound);
    public int ProblemCount => Movies.Count(m => m.Status is ActorNfoMovieStatus.ReadOnly or ActorNfoMovieStatus.InvalidXml or ActorNfoMovieStatus.Error);
}

public sealed record ActorNfoMovieResult(
    int MovieId,
    string MovieCode,
    string? NfoPath,
    ActorNfoMovieStatus Status,
    string? Message = null);

public sealed record ActorNfoSyncResult(
    int ActorId,
    string CanonicalName,
    int TotalMovies,
    int UpdatedCount,
    int UpToDateCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<ActorNfoMovieResult> Details);

public sealed record ActorNfoConflictCheckResult(
    int MovieId,
    string MovieCode,
    bool HasConflict,
    string? ConflictDetails,
    bool Unreadable = false);

public sealed record ActorNfoConflictBatchResult(
    int TotalMoviesChecked,
    int ConflictsFoundCount,
    IReadOnlyList<ActorNfoConflictCheckResult> Conflicts);

public sealed record MovieNfoConflictResolutionResult(bool Success, bool FileChanged);

/// <summary>Outcome of a bulk .nfo push. StillDrifting counts movies that are still
/// drifting afterwards — written but with drift left over, or with nothing the proposal could
/// write (the sync creates the elements an .nfo lacks, so this is rare).</summary>
public sealed record NfoDriftPushResult(int Written, int SkippedExternal, int Failed, int StillDrifting);

/// <summary>A movie's .nfo compared with Javbuddy's metadata: which side changed, whether that's a conflict to resolve,
/// and what differs.</summary>
public sealed record MovieNfoDrift(int MovieId, string Code, NfoDriftKind Kind, bool HasConflict, string? Details);

public interface INfoSyncService
{
    /// <summary>Compares the movie's .nfo with Javbuddy's metadata now, or null when there's no such movie. With
    /// <paramref name="record"/> the drift found is saved on the movie, as
    /// <see cref="CheckMovieNfoConflictAsync"/> does; without it nothing is written. Never writes the .nfo.</summary>
    Task<MovieNfoDrift?> CheckMovieNfoDriftAsync(int movieId, bool record, CancellationToken ct = default);

    Task<ActorNfoSyncPreviewResult> PreviewSyncActorAsync(
        int actorId,
        IReadOnlyList<string>? extraNamesToMatch = null,
        CancellationToken ct = default);

    Task<ActorNfoSyncResult> SyncActorAsync(
        int actorId,
        IReadOnlyList<string>? extraNamesToMatch = null,
        CancellationToken ct = default);

    /// <summary>Checks the movie's .nfo for drift and records it on the movie. Never writes the .nfo: a field edited in
    /// Javbuddy whose .nfo element is blank or absent surfaces as a conflict the user can resolve.</summary>
    Task<ActorNfoConflictCheckResult> CheckMovieNfoConflictAsync(
        int movieId,
        CancellationToken ct = default);

    Task<ActorNfoConflictBatchResult> DetectAllMovieConflictsAsync(
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default);

    Task<string?> GenerateProposedNfoAsync(
        int movieId,
        CancellationToken ct = default);

    Task<MovieNfoConflictResolutionResult> ResolveMovieNfoConflictAsync(
        int movieId,
        string expectedOriginalNfoContent,
        string updatedNfoContent,
        CancellationToken ct = default);

    /// <summary>The conflict review's "Import from .nfo": the opposite resolution to
    /// ResolveMovieNfoConflictAsync — adopts the on-disk .nfo as the movie's metadata (descriptive
    /// fields, cast, tags) and leaves the file untouched, then re-checks drift. Only proceeds while the
    /// file still holds <paramref name="expectedOnDiskNfoContent"/> (what the user reviewed);
    /// otherwise returns FileChanged. Success is false for a missing or malformed .nfo.</summary>
    Task<MovieNfoConflictResolutionResult> ImportMovieNfoAsync(
        int movieId,
        string expectedOnDiskNfoContent,
        CancellationToken ct = default);

    /// <summary>The "Refresh with Javinizer" field picker's apply step: writes the movie's
    /// current descriptive Meta* fields into its local .nfo file, if one exists, via the same
    /// conservative element-reconciliation ApplyFieldUpdates already uses for the diff preview
    /// (GenerateProposedNfoAsync) — updates the element a field already has on disk, and creates it
    /// when the .nfo has none (or an empty one). A deliberate departure from MovieService.UpdateMetadataAsync's
    /// DB-only precedent, since the spec explicitly asks for a direct .nfo write on
    /// confirm. Re-checks remaining .nfo drift afterward, since an unselected field can still leave
    /// real drift. No-ops (returns false)
    /// when the movie has no local .nfo file, it's read-only or it can't be read (recorded as Unreadable drift). Returns whether anything was
    /// actually written.</summary>
    Task<bool> SyncMovieMetadataToNfoAsync(int movieId, CancellationToken ct = default);

    /// <summary>Writes only the runtime to the movie's .nfo, after the video itself got shorter: every other difference
    /// between Javbuddy and the file stays for the user to decide. A file with a runtime gets the new one even when Javbuddy
    /// has none for the movie; when neither has one, nothing is written. Otherwise like
    /// <see cref="SyncMovieMetadataToNfoAsync"/>.</summary>
    Task<bool> SyncRuntimeToNfoAsync(int movieId, int minutes, CancellationToken ct = default);

    /// <summary>The Movies page's "Write Javbuddy metadata to .nfo" bulk action: for each
    /// movie whose stored drift is JavbuddyChanged — or ExternalEdit/BothChanged too, when
    /// <paramref name="includeExternal"/> — applies the same changes as GenerateProposedNfoAsync,
    /// but to the file as loaded (its own formatting kept, no re-indent), writes it through
    /// NfoFileWriter (keeping the replaced content as an NfoGeneration) and re-checks drift against what was written. Movies with
    /// no drift, an Unreadable .nfo, or an ineligible direction are left untouched.</summary>
    Task<NfoDriftPushResult> PushNfoDriftAsync(
        IReadOnlyList<int> movieIds,
        bool includeExternal,
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Checks the movie's .nfo and, when all of its drift is Javbuddy's own (JavbuddyChanged), writes it to the
    /// file as <see cref="PushNfoDriftAsync"/> does. With <paramref name="onlyImported"/> only for a movie whose import
    /// isn't written back yet (Movie.NfoImportedLastWriteUtc), and only what an import normalizes: actor names, genres and
    /// runtime. A file with any field changed outside Javbuddy is left alone, also where that isn't drift.</summary>
    Task<NfoAutoResolveResult> ResolveOwnDriftAsync(int movieId, bool onlyImported, CancellationToken ct = default);

    /// <summary>Settles that what importing the movies' .nfo files normalized isn't written back (Movie.NfoImportedLastWriteUtc).
    /// The drift stays as recorded. Does nothing for an import no check has looked at yet.</summary>
    Task ForgetImportsAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);
}

public enum NfoAutoResolveResult
{
    NothingToDo,
    Written,

    /// <summary>The file is missing, read-only or can't be written, or kept changing.</summary>
    NotWritten,
}

public sealed class NfoSyncService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalNfoStore nfoStore,
    ILogger<NfoSyncService> logger,
    DatabaseMaintenanceGate maintenanceGate,
    TimeProvider timeProvider,
    INfoAutoResolveQueue autoResolve) : INfoSyncService
{
    /// <summary>How many movies <see cref="SyncActorAsync"/> loads at a time.</summary>
    public const int ActorSyncChunkSize = 100;

    public async Task<ActorNfoSyncPreviewResult> PreviewSyncActorAsync(
        int actorId,
        IReadOnlyList<string>? extraNamesToMatch = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors
            .AsNoTracking()
            .Include(a => a.Aliases)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);

        if (actor is null || !actor.HasName)
        {
            return new ActorNfoSyncPreviewResult(actorId, string.Empty, []);
        }

        var canonicalName = actor.DisplayName;
        var nameMatcher = CreateNameMatcher(actor, extraNamesToMatch);

        var movieIds = await db.MovieActors
            .AsNoTracking()
            .Where(ma => ma.ActorId == actorId)
            .Select(ma => ma.MovieId)
            .Distinct()
            .ToListAsync(ct);

        // The other actors tell cast members apart whose names differ only by a number, as in SyncActorAsync.
        var movies = await db.ReadSnapshotAsync(() => WithActorsAndTags(db.Movies)
            .AsNoTracking()
            .Where(m => movieIds.Contains(m.Id))
            .OrderBy(m => m.Code)
            .ToListAsync(ct), ct);

        var previews = new List<ActorNfoMoviePreview>();

        foreach (var movie in movies)
        {
            if (string.IsNullOrWhiteSpace(movie.Code)) continue;

            var nfoPath = await ResolveExistingNfoPathAsync(movie.Code, ct);
            ActorNfoCheck check;
            try
            {
                check = await CheckActorInNfoAsync(nfoPath, nameMatcher, canonicalName, CastMatchers(movie), ct);
            }
            catch (XmlException ex)
            {
                check = new ActorNfoCheck(ActorNfoMovieStatus.InvalidXml, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                check = new ActorNfoCheck(ActorNfoMovieStatus.Error, ex.Message);
            }

            previews.Add(new ActorNfoMoviePreview(
                movie.Id,
                movie.Code,
                movie.Title ?? movie.MetaTitle,
                nfoPath,
                check.Status,
                check.Match?.CurrentNames ?? [],
                canonicalName,
                check.Message));
        }

        return new ActorNfoSyncPreviewResult(actorId, canonicalName, previews);
    }

    public async Task<ActorNfoSyncResult> SyncActorAsync(
        int actorId,
        IReadOnlyList<string>? extraNamesToMatch = null,
        CancellationToken ct = default)
    {
        // Refused before any file is overwritten when the text it replaces couldn't be kept.
        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors
            .AsNoTracking()
            .Include(a => a.Aliases)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);

        if (actor is null || !actor.HasName)
        {
            return new ActorNfoSyncResult(actorId, string.Empty, 0, 0, 0, 0, 0, []);
        }

        var canonicalName = actor.DisplayName;
        var nameMatcher = CreateNameMatcher(actor, extraNamesToMatch);

        var movieIds = await db.Movies
            .Where(m => m.MovieActors.Any(ma => ma.ActorId == actorId))
            .OrderBy(m => m.Code)
            .Select(m => m.Id)
            .ToListAsync(ct);

        var results = new List<ActorNfoMovieResult>();
        int totalMovies = 0;
        int updatedCount = 0;
        int upToDateCount = 0;
        int skippedCount = 0;
        int failedCount = 0;

        // Every save looks for changes in all the movies its context tracks, so each chunk has a context of its own. It is
        // read only when its turn comes: a movie edited or unlinked while the earlier ones were written is seen as it is now.
        foreach (var chunkIds in movieIds.Chunk(ActorSyncChunkSize))
        {
            await using var chunkDb = await dbFactory.CreateDbContextAsync(ct);
            // Actors and tags loaded for the post-write drift re-check (RecordWrite).
            var movies = await chunkDb.ReadSnapshotAsync(() => WithActorsAndTags(chunkDb.Movies)
                .Where(m => chunkIds.Contains(m.Id) && m.MovieActors.Any(ma => ma.ActorId == actorId))
                .OrderBy(m => m.Code)
                .ToListAsync(ct), ct);
            totalMovies += movies.Count;
            foreach (var movie in movies) await SyncMovieAsync(chunkDb, movie);
        }

        async Task SyncMovieAsync(AppDbContext movieDb, Movie movie)
        {
            if (string.IsNullOrWhiteSpace(movie.Code))
            {
                skippedCount++;
                return;
            }

            var nfoPath = await ResolveExistingNfoPathAsync(movie.Code, ct);

            try
            {
                var castMatchers = CastMatchers(movie);
                var (check, rename) = await RenameActorInNfoAsync(nfoPath, nameMatcher, canonicalName, castMatchers, ct);
                if (rename?.Written.Status == NfoWriteStatus.FileChanged)
                {
                    // Edited after it was read: once more, on the file as it is now.
                    (check, rename) = await RenameActorInNfoAsync(nfoPath, nameMatcher, canonicalName, castMatchers, ct);
                }
                if (nfoPath is null || rename is null)
                {
                    if (check.Status is ActorNfoMovieStatus.UpToDate) upToDateCount++;
                    else if (check.Status is ActorNfoMovieStatus.NoNfoFound or ActorNfoMovieStatus.NoMatchingActorInNfo) skippedCount++;
                    else failedCount++;
                    results.Add(new ActorNfoMovieResult(movie.Id, movie.Code, nfoPath, check.Status, check.Message));
                    return;
                }

                var (preWrite, root, written) = rename;
                if (written.Status != NfoWriteStatus.Saved)
                {
                    failedCount++;
                    results.Add(new ActorNfoMovieResult(movie.Id, movie.Code, nfoPath, ToActorNfoStatus(written.Status),
                        written.Status == NfoWriteStatus.FileChanged ? "Something else kept changing the file, so it was left as it is. Try again." : "File could not be written."));
                    return;
                }

                // Update timestamps and MetaActresses in database
                await SaveWriteAsync(movieDb, movie, preWrite, root, written, nfoPath, NfoWriteTrigger.ActorSync,
                    m => UpdateMovieMetaActresses(m, nameMatcher, canonicalName, castMatchers: CastMatchers(m)));

                updatedCount++;
                results.Add(new ActorNfoMovieResult(movie.Id, movie.Code, nfoPath, ActorNfoMovieStatus.UpToDate, "Updated successfully."));
                logger.LogInformation("Synchronized actor name to '{CanonicalName}' in {NfoPath}", canonicalName, nfoPath);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Its unsaved changes mustn't fail the next movie's save too.
                movieDb.StopTracking([movie.Id]);
                failedCount++;
                results.Add(new ActorNfoMovieResult(movie.Id, movie.Code, nfoPath, ActorNfoMovieStatus.Error, ex.Message));
                logger.LogWarning(ex, "Failed to synchronize actor name in {Code} ({NfoPath})", movie.Code, nfoPath);
            }
        }

        return new ActorNfoSyncResult(
            actorId,
            canonicalName,
            totalMovies,
            updatedCount,
            upToDateCount,
            skippedCount,
            failedCount,
            results);
    }

    public async Task<ActorNfoConflictCheckResult> CheckMovieNfoConflictAsync(int movieId, CancellationToken ct = default) =>
        await CheckMovieNfoDriftAsync(movieId, record: true, ct) is { } drift
            ? new ActorNfoConflictCheckResult(movieId, drift.Code, drift.HasConflict, drift.Details, drift.Kind == NfoDriftKind.Unreadable)
            : new ActorNfoConflictCheckResult(movieId, "", false, null);

    public async Task<MovieNfoDrift?> CheckMovieNfoDriftAsync(int movieId, bool record, CancellationToken ct = default)
    {
        try
        {
            // The drift is worked out from the movie as read, so it's checked again when the movie changed before the save.
            var drift = await MovieConcurrency.RetryAsync(() => CheckMovieNfoDriftCoreAsync(movieId, record, ct));
            if (record && drift is { HasConflict: true, Kind: NfoDriftKind.JavbuddyChanged }) autoResolve.Enqueue([movieId]);
            return drift;
        }
        catch (MovieConflictException ex)
        {
            // Every change of a movie is followed by a check of its own, and a rescan checks them all.
            logger.LogDebug(ex, "The .nfo drift of movie {MovieId} wasn't recorded: the movie kept changing", movieId);
            return await CheckMovieNfoDriftCoreAsync(movieId, record: false, ct);
        }
    }

    private async Task<MovieNfoDrift?> CheckMovieNfoDriftCoreAsync(int movieId, bool record, CancellationToken ct, bool reread = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await LoadForNfoAsync(db, movieId, ct);

        if (movie is null)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(movie.Code) || movie.Status != MovieStatus.Got)
        {
            return new MovieNfoDrift(movieId, movie.Code, movie.NfoDriftKind, false, null);
        }

        // Sets the drift on the tracked movie; it only reaches the database when saved.
        var (result, changed) = await CheckMovieNfoConflictInMemoryAsync(movie, ct, reread: reread);
        if (changed && record)
        {
            await db.SaveChangesAsync(ct);
        }

        return new MovieNfoDrift(movieId, movie.Code, movie.NfoDriftKind, result.HasConflict, result.ConflictDetails);
    }

    public async Task<ActorNfoConflictBatchResult> DetectAllMovieConflictsAsync(
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default)
    {
        // Movies are loaded in id-ordered chunks, each on its own short-lived context, so the tracked graph
        // (actors, aliases, tags per movie) is bounded by the chunk size rather than the whole library.
        const int chunkSize = 200;
        int total;
        await using (var countDb = await dbFactory.CreateDbContextAsync(ct))
        {
            total = await countDb.Movies.CountAsync(m => m.Status == MovieStatus.Got, ct);
        }

        var conflicts = new List<ActorNfoConflictCheckResult>();
        var processed = 0;
        var lastId = 0;
        // Looked for once, when the first movie's folder isn't found: it reads every folder movies are recorded in.
        UnreachableFolders? unreachableFolders = null;
        async Task<UnreachableFolders> UnreachableFoldersAsync() => unreachableFolders ??= await nfoStore.FindUnreachableFoldersAsync(null, ct);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await using var db = await dbFactory.CreateDbContextAsync(ct);

            var movies = await db.ReadSnapshotAsync(() => WithActorsAndTags(db.Movies)
                .Where(m => m.Status == MovieStatus.Got && m.Id > lastId)
                .OrderBy(m => m.Id)
                .Take(chunkSize)
                .ToListAsync(ct), ct);
            if (movies.Count == 0) break;

            var anyDirty = false;
            foreach (var movie in movies)
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                progress?.Report(new TaskProgress(Math.Min(processed, total), total, "Detecting .nfo metadata conflicts"));

                var result = await CheckMovieNfoConflictInMemoryAsync(movie, ct, UnreachableFoldersAsync);
                if (result.changed) anyDirty = true;
                if (result.result.HasConflict)
                {
                    conflicts.Add(result.result);
                }
            }

            if (anyDirty)
            {
                // A movie changed elsewhere while its chunk was checked is checked again on its own.
                foreach (var movieId in await db.SaveSkippingConflictsAsync(ct))
                {
                    conflicts.RemoveAll(c => c.MovieId == movieId);
                    if (await CheckMovieNfoConflictAsync(movieId, ct) is { HasConflict: true } conflict) conflicts.Add(conflict);
                }
            }

            autoResolve.Enqueue([.. movies.Where(m => m.NfoDriftKind == NfoDriftKind.JavbuddyChanged).Select(m => m.Id)]);

            lastId = movies[^1].Id;
        }

        return new ActorNfoConflictBatchResult(processed, conflicts.Count, conflicts);
    }

    /// <summary>Checks a single already-loaded movie for .nfo drift without creating a new
    /// DbContext. Mutates <paramref name="movie"/>'s drift fields in-place; the caller is
    /// responsible for calling SaveChangesAsync on the owning context. The .nfo is only re-read
    /// when its last-write time or size differs from the fingerprint of the values cached in
    /// NfoBaselineJson — an unchanged file costs one stat, so a library-wide rescan only parses
    /// the files that actually changed. A run over many movies passes <paramref name="unreachableFolders"/>, to
    /// look for the offline library folders once. <paramref name="reread"/> reads the file even then: it was just seen to
    /// hold something else.</summary>
    private async Task<(ActorNfoConflictCheckResult result, bool changed)> CheckMovieNfoConflictInMemoryAsync(
        Movie movie, CancellationToken ct, Func<Task<UnreachableFolders>>? unreachableFolders = null, bool reread = false)
    {
        var nfoPath = await nfoStore.ResolveNfoFilePathAsync(movie.Code, ct);
        var info = nfoPath is null ? null : new FileInfo(nfoPath);
        if (info is null || !info.Exists)
        {
            var location = new MovieLocation(movie.Code, movie.LocalRootPath, movie.LocalGroupFolder);
            if (await nfoStore.MayHaveUnseenNfoAsync(location, unreachableFolders ?? (() => nfoStore.FindUnreachableFoldersAsync(location, ct)), ct))
            {
                // What the last look at the .nfo found still stands.
                return (new ActorNfoConflictCheckResult(
                    movie.Id, movie.Code, movie.NfoDriftKind != NfoDriftKind.None, movie.NfoConflictDetails, movie.NfoDriftKind == NfoDriftKind.Unreadable), false);
            }

            // The baseline is kept: if the .nfo comes back, drift is still judged against it.
            bool cleared = movie.NfoDriftKind != NfoDriftKind.None || movie.NfoConflictDetails is not null;
            movie.NfoDriftKind = NfoDriftKind.None;
            movie.NfoConflictDetails = null;
            return (new ActorNfoConflictCheckResult(movie.Id, movie.Code, false, null), cleared);
        }

        var baseline = NfoBaselineState.FromJson(movie.NfoBaselineJson);
        NfoFieldValues disk;
        if (!reread
            && baseline?.LastDisk is { } cached
            && movie.NfoBaselineLastWriteUtc == info.LastWriteTimeUtc
            && movie.NfoBaselineSize == info.Length)
        {
            disk = cached;
        }
        else
        {
            try
            {
                var doc = (await NfoText.LoadAsync(info.FullName, LoadOptions.PreserveWhitespace, ct)).Xml;

                if (doc.Root is null)
                {
                    return SetUnreadable(movie, "Invalid .nfo XML: missing root element.");
                }
                disk = NfoDriftDetector.ReadNfo(doc.Root);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return SetUnreadable(movie, $"Error reading .nfo: {ex.Message}");
            }
        }

        // An edit that kept the file's time and size shows only in what was read from it before.
        var imported = movie.NfoImportedLastWriteUtc == info.LastWriteTimeUtc
            && movie.NfoImportedSize == info.Length
            && !(reread && baseline?.LastDisk is { } last && !NfoDriftDetector.AreSame(last, disk));
        var outcome = NfoDriftDetector.Evaluate(movie, disk, baseline, settled: imported ? disk : null,
            editedSinceImport: movie.NfoImportedLastWriteUtc is not null && !imported);
        var forget = movie.NfoImportedLastWriteUtc is not null && (!imported || outcome.Kind == NfoDriftKind.None);
        if (forget) (movie.NfoImportedLastWriteUtc, movie.NfoImportedSize) = (null, null);
        var applied = ApplyOutcome(movie, outcome, info.LastWriteTimeUtc, info.Length);
        return (applied.result, applied.changed || forget);

        static (ActorNfoConflictCheckResult, bool) SetUnreadable(Movie m, string detail)
        {
            // Baseline and fingerprint untouched, so the next check re-reads the file.
            bool changed = m.NfoDriftKind != NfoDriftKind.Unreadable || m.NfoConflictDetails != detail;
            m.NfoDriftKind = NfoDriftKind.Unreadable;
            m.NfoConflictDetails = detail;
            return (new ActorNfoConflictCheckResult(m.Id, m.Code, true, detail, Unreadable: true), changed);
        }
    }

    /// <summary>Stores a drift outcome and the fingerprint of the .nfo its disk values came from.</summary>
    private static (ActorNfoConflictCheckResult result, bool changed) ApplyOutcome(
        Movie movie, NfoDriftOutcome outcome, DateTime nfoLastWriteUtc, long nfoSize)
    {
        var baselineJson = outcome.Baseline.ToJson();
        bool changed = movie.NfoDriftKind != outcome.Kind
            || movie.NfoConflictDetails != outcome.Details
            || movie.NfoBaselineJson != baselineJson
            || movie.NfoBaselineLastWriteUtc != nfoLastWriteUtc
            || movie.NfoBaselineSize != nfoSize;

        movie.NfoDriftKind = outcome.Kind;
        movie.NfoConflictDetails = outcome.Details;
        movie.NfoBaselineJson = baselineJson;
        movie.NfoBaselineLastWriteUtc = nfoLastWriteUtc;
        movie.NfoBaselineSize = nfoSize;

        return (new ActorNfoConflictCheckResult(movie.Id, movie.Code, outcome.Kind != NfoDriftKind.None, outcome.Details), changed);
    }

    /// <summary>Re-checks drift right after a Javbuddy .nfo write, against the document it just
    /// wrote (no re-read) — so whatever drift the write left behind is reported as-is, and fields
    /// the write changed on disk aren't later mistaken for an outside edit (see
    /// NfoDriftDetector.Evaluate's preWriteDisk). What a conflict review leaves different from
    /// Javbuddy's values it was made with (<paramref name="reviewed"/>) is what the user decided the file should say, so it
    /// reads as the file's change. Requires the movie's actors and tags loaded.</summary>
    private static void RecordWrite(Movie movie, NfoFieldValues preWrite, XElement writtenRoot, NfoWriteResult written, NfoWriteTrigger trigger, NfoFieldValues? reviewed)
    {
        var baseline = NfoBaselineState.FromJson(movie.NfoBaselineJson);
        var outcome = NfoDriftDetector.Evaluate(
            movie,
            NfoDriftDetector.ReadNfo(writtenRoot),
            baseline,
            preWriteDisk: preWrite,
            settled: reviewed);
        // Asked for by the user: an outside edit it had nothing to say about no longer holds back automatic writes.
        if (trigger == NfoWriteTrigger.DriftPush) outcome = outcome with { Baseline = NfoDriftDetector.SettleOneSided(movie, outcome.Baseline) };

        // An actor sync or an edit writes only its own fields: the rest of an import is then still to be written, now to this file.
        var stillImported = trigger is NfoWriteTrigger.ActorSync or NfoWriteTrigger.MetadataSync
            && outcome.Kind == NfoDriftKind.JavbuddyChanged
            && movie.NfoImportedLastWriteUtc is not null
            && movie.NfoImportedLastWriteUtc == movie.NfoBaselineLastWriteUtc
            && movie.NfoImportedSize == movie.NfoBaselineSize
            && baseline?.LastDisk is { } last
            && NfoDriftDetector.AreSame(last, preWrite);
        (movie.NfoImportedLastWriteUtc, movie.NfoImportedSize) = stillImported ? (written.LastWriteUtc, written.Size) : (null, null);
        ApplyOutcome(movie, outcome, written.LastWriteUtc!.Value, written.Size!.Value);
    }

    /// <summary>Stores what writing <paramref name="writtenRoot"/> to a movie's .nfo changed: the file's stamp, the cast
    /// text (<paramref name="updateCast"/>), the drift it left and the content it replaced. The file is written already, so
    /// when the movie was changed elsewhere meanwhile the same is recorded on the movie as it is now, on a context of its
    /// own, and the drift says what the file lacks of the other change. Not cancellable, because the content it replaced
    /// exists nowhere else by now; when it can't be stored, the file is put back. Returns the movie as saved.</summary>
    private async Task<Movie> SaveWriteAsync(AppDbContext db, Movie movie, NfoFieldValues preWrite, XElement writtenRoot, NfoWriteResult written,
        string nfoPath, NfoWriteTrigger trigger, Action<Movie> updateCast)
    {
        try
        {
            return await SaveWriteCoreAsync(db, movie, preWrite, writtenRoot, written, trigger, updateCast);
        }
        catch when (written.PreviousContent is not null)
        {
            await PutBackAsync(nfoPath, written);
            throw;
        }
    }

    /// <summary>Undoes a write whose replaced content couldn't be stored, unless something else has rewritten the file since.
    /// Never throws: the caller reports the failure that led here.</summary>
    private async Task PutBackAsync(string nfoPath, NfoWriteResult written)
    {
        try
        {
            var file = new FileInfo(nfoPath);
            if (file.Exists && file.LastWriteTimeUtc == written.LastWriteUtc && file.Length == written.Size)
            {
                var current = await NfoText.ReadAsync(nfoPath, CancellationToken.None);
                var result = await NfoFileWriter.WriteTextAsync(nfoPath, written.PreviousContent!, current, CancellationToken.None);
                if (result.Status == NfoWriteStatus.Saved) return;
            }
            logger.LogError("The version of {NfoPath} that Javbuddy replaced couldn't be stored in its history, and the file couldn't be put back", nfoPath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The version of {NfoPath} that Javbuddy replaced couldn't be stored in its history, and the file couldn't be put back", nfoPath);
        }
    }

    private async Task<Movie> SaveWriteCoreAsync(AppDbContext db, Movie movie, NfoFieldValues preWrite, XElement writtenRoot, NfoWriteResult written,
        NfoWriteTrigger trigger, Action<Movie> updateCast)
    {
        var ct = CancellationToken.None;
        var reviewed = trigger == NfoWriteTrigger.ConflictResolution ? NfoDriftDetector.ReadMovie(movie) : null;

        async Task SaveAsync(AppDbContext context, Movie target)
        {
            target.MediaNfoLastWriteUtc = written.LastWriteUtc;
            updateCast(target);
            RecordWrite(target, preWrite, writtenRoot, written, trigger, reviewed);
            await NfoHistoryService.AddGenerationAsync(context, target.Id, written.PreviousContent, written.Content, trigger, timeProvider.GetUtcNow().UtcDateTime, ct);
            await context.SaveChangesAsync(ct);
        }

        try
        {
            await SaveAsync(db, movie);
            return movie;
        }
        // Postgres reports a movie deleted meanwhile as the history row that refers to it.
        catch (DbUpdateException ex) when (ex is MovieConflictException || DbConstraintErrors.IsMissingReference(ex))
        {
            db.StopTracking([movie.Id]);
        }

        return await MovieConcurrency.RetryAsync(async () =>
        {
            await using var retryDb = await dbFactory.CreateDbContextAsync(ct);
            // Deleted meanwhile: nothing left to record it on.
            if (await LoadForNfoAsync(retryDb, movie.Id, ct) is not { } current) return movie;
            try
            {
                await SaveAsync(retryDb, current);
            }
            // Deleted since it was read again.
            catch (DbUpdateException ex) when (DbConstraintErrors.IsMissingReference(ex))
            {
                return movie;
            }
            return current;
        });
    }

    /// <summary>Puts each linked actor's main name into the cast text, for the names the .nfo now has.</summary>
    private static void NameLinkedActors(Movie movie)
    {
        var actors = LinkedActors(movie);
        var matchers = actors.Select(a => CreateNameMatcher(a, null)).ToList();
        foreach (var (actor, matcher) in actors.Zip(matchers))
        {
            UpdateMovieMetaActresses(movie, matcher, actor.DisplayName, castMatchers: matchers);
        }
    }

    private static List<Actor> LinkedActors(Movie movie) =>
        movie.MovieActors.Select(ma => ma.Actor).Where(a => a != null && a.HasName).ToList();

    /// <summary>How the names of the movie's linked actors are matched, to tell cast members apart whose names differ only
    /// by a number.</summary>
    private static List<HashSet<string>> CastMatchers(Movie movie) => LinkedActors(movie).ConvertAll(a => CreateNameMatcher(a, null));

    /// <summary>The movie, tracked, with what a drift check compares and a proposed .nfo is built from.</summary>
    private static Task<Movie?> LoadForNfoAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        db.ReadSnapshotAsync(() => WithActorsAndTags(db.Movies).FirstOrDefaultAsync(m => m.Id == movieId, ct), ct);

    /// <summary>Includes the actors (with aliases) and tags (with parents) <see cref="NfoDriftDetector"/> and
    /// <see cref="ApplyProposedChanges"/> read. The aliases are a collection inside a collection, so even a lookup by id
    /// runs in <see cref="ReadSnapshot.ReadSnapshotAsync"/>.</summary>
    private static IQueryable<Movie> WithActorsAndTags(IQueryable<Movie> movies) =>
        movies
            .AsSplitQuery()
            .Include(m => m.MovieActors)
            .ThenInclude(ma => ma.Actor)
            .ThenInclude(a => a.Aliases)
            .Include(m => m.MovieTags)
            .ThenInclude(mt => mt.Tag)
            .ThenInclude(t => t.ParentTag);

    /// <summary>The path of the movie's .nfo, or null when it has none or the file is gone.</summary>
    private async Task<string?> ResolveExistingNfoPathAsync(string code, CancellationToken ct) =>
        await nfoStore.ResolveNfoFilePathAsync(code, ct) is { } nfoPath && File.Exists(nfoPath) ? nfoPath : null;

    public Task<bool> SyncMovieMetadataToNfoAsync(int movieId, CancellationToken ct = default) =>
        WriteToNfoAsync(movieId, ApplyFieldUpdates, ct);

    public Task<bool> SyncRuntimeToNfoAsync(int movieId, int minutes, CancellationToken ct = default) =>
        WriteToNfoAsync(
            movieId,
            (movie, root) => (movie.MetaRuntimeMinutes ?? NfoDriftDetector.ReadNfo(root).RuntimeMinutes) is > 0
                && NfoFieldSync.ApplyRuntime(root, minutes),
            ct);

    private async Task<bool> WriteToNfoAsync(int movieId, Func<Movie, XElement, bool> apply, CancellationToken ct)
    {
        using var access = maintenanceGate.EnterSharedOrThrow();
        // Edited after it was read: once more, on the file as it is now.
        var written = await TryWriteToNfoAsync(movieId, apply, ct) ?? await TryWriteToNfoAsync(movieId, apply, ct);
        if (written is null)
        {
            logger.LogWarning("Did not write Javbuddy's metadata to the .nfo of movie {MovieId}: something else kept changing the file", movieId);
            await CheckMovieNfoConflictAsync(movieId, ct);
        }
        return written ?? false;
    }

    /// <summary>One attempt at <see cref="WriteToNfoAsync"/>. Null, with nothing written, when the file was edited after it
    /// was read.</summary>
    private async Task<bool?> TryWriteToNfoAsync(int movieId, Func<Movie, XElement, bool> apply, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await LoadForNfoAsync(db, movieId, ct);

        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return false;
        }

        var nfoPath = await ResolveExistingNfoPathAsync(movie.Code, ct);
        if (nfoPath is null)
        {
            return false;
        }

        if (new FileInfo(nfoPath).IsReadOnly)
        {
            return false;
        }

        NfoDocument doc;
        try
        {
            doc = await NfoText.LoadAsync(nfoPath, LoadOptions.PreserveWhitespace, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            logger.LogWarning(ex, "Did not write Javbuddy's metadata to the .nfo of {Code}: the file couldn't be read", movie.Code);
            await CheckMovieNfoConflictAsync(movieId, ct);
            return false;
        }

        var root = doc.Xml.Root;
        if (root is null)
        {
            return false;
        }

        // Re-check remaining drift either way: what apply doesn't write (rating and actor differences, for one) is
        // real drift the user should still see.
        var preWrite = NfoDriftDetector.ReadNfo(root);
        var changed = apply(movie, root);
        if (changed)
        {
            var written = await NfoFileWriter.WriteXmlAsync(nfoPath, doc, ct);
            if (written.Status == NfoWriteStatus.FileChanged) return null;
            changed = written.Status == NfoWriteStatus.Saved;
            if (changed)
            {
                movie = await SaveWriteAsync(db, movie, preWrite, root, written, nfoPath, NfoWriteTrigger.MetadataSync, _ => { });
            }
        }

        if (!changed)
        {
            await CheckMovieNfoConflictInMemoryAsync(movie, ct);
            if ((await db.SaveSkippingConflictsAsync(ct)).Count > 0) await CheckMovieNfoConflictAsync(movieId, ct);
        }

        // The actors aren't written here, so they can still differ.
        if (movie.NfoDriftKind == NfoDriftKind.JavbuddyChanged) autoResolve.Enqueue([movieId]);
        return changed;
    }

    private static NfoFieldValues? TryReadNfo(string content)
    {
        try
        {
            return XDocument.Parse(content).Root is { } root ? NfoDriftDetector.ReadNfo(root) : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Maps a refused NfoFileWriter write (the file vanished or turned read-only between
    /// this service's own checks and the write) onto the per-movie status the actor sync UI shows.</summary>
    private static ActorNfoMovieStatus ToActorNfoStatus(NfoWriteStatus status) => status switch
    {
        NfoWriteStatus.NotFound => ActorNfoMovieStatus.NoNfoFound,
        NfoWriteStatus.ReadOnly => ActorNfoMovieStatus.ReadOnly,
        _ => ActorNfoMovieStatus.Error,
    };

    public async Task<string?> GenerateProposedNfoAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.ReadSnapshotAsync(() => WithActorsAndTags(db.Movies.AsNoTrackingWithIdentityResolution())
            .FirstOrDefaultAsync(m => m.Id == movieId, ct), ct);

        if (movie is null || string.IsNullOrWhiteSpace(movie.Code)) return null;

        var nfoPath = await ResolveExistingNfoPathAsync(movie.Code, ct);
        if (nfoPath is null) return null;

        XDocument doc;
        try
        {
            doc = (await NfoText.LoadAsync(nfoPath, LoadOptions.None, ct)).Xml;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            // The editor can offer the raw content for manual repair; malformed XML (or a file that
            // can't be opened) must not terminate the Blazor circuit when the conflict review is opened.
            return null;
        }

        var root = doc.Root;
        if (root is null) return null;

        ApplyProposedChanges(movie, root);

        return SerializeXmlFormatted(doc);
    }

    /// <summary>The changes the conflict review proposes (and the bulk push writes): every
    /// descriptive field via ApplyFieldUpdates, then the linked actors via ReconcileActors.
    /// Returns whether anything changed.</summary>
    private static bool ApplyProposedChanges(Movie movie, XElement root)
    {
        var fieldsChanged = ApplyFieldUpdates(movie, root);
        var actorsChanged = ReconcileActors(root, LinkedActors(movie));
        return fieldsChanged || actorsChanged;
    }

    /// <summary>Makes the .nfo list each of a movie's linked actors once under their canonical name: a matching entry is
    /// renamed, duplicates are consolidated, and an actor without one is appended (a lone entry counts as a lone
    /// actor's, whatever its name: FindMatchingActorElements' single-actor fallback). Returns whether anything changed.
    /// Unlike <see cref="SyncActorAsync"/>, which is asked about one actor and neither appends nor uses the
    /// fallback.</summary>
    private static bool ReconcileActors(XElement root, IReadOnlyList<Actor> linkedActors)
    {
        var changed = false;
        var matchers = linkedActors.Select(a => CreateNameMatcher(a, null)).ToList();
        foreach (var (actor, matcher) in linkedActors.Zip(matchers))
        {
            var match = MatchActor(root, matcher, actor.DisplayName, matchers, linkedActors.Count);
            if (match.Elements.Count == 0)
            {
                root.Add(new XElement("actor", new XElement("name", actor.DisplayName)));
                changed = true;
                continue;
            }

            if (match.IsUpToDate) continue;

            ConsolidateAndUpdateActorElements(match.Elements, actor.DisplayName);
            changed = true;
        }

        return changed;
    }

    /// <summary>An actor's entries in an .nfo, the distinct names they have there, and whether that's already just one
    /// entry under the canonical name.</summary>
    private sealed record ActorNfoMatch(List<XElement> Elements, IReadOnlyList<string> CurrentNames, bool IsUpToDate);

    private static ActorNfoMatch MatchActor(XElement root, HashSet<string> nameMatcher, string canonicalName,
        IReadOnlyCollection<HashSet<string>> castMatchers, int linkedActorCount = 0)
    {
        var elements = FindMatchingActorElements(root, nameMatcher, linkedActorCount, castMatchers);
        var currentNames = elements
            .Select(a => a.Element("name")?.Value?.Trim())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .Distinct()
            .ToList();
        var upToDate = elements.Count == 1 && string.Equals(currentNames.FirstOrDefault(), canonicalName, StringComparison.Ordinal);
        return new ActorNfoMatch(elements, currentNames, upToDate);
    }

    /// <summary>Where one movie's .nfo stands for an actor name sync. <c>Match</c> and <c>Document</c> are set once the
    /// file was read and lists the actor.</summary>
    private sealed record ActorNfoCheck(
        ActorNfoMovieStatus Status, string? Message = null, ActorNfoMatch? Match = null, NfoDocument? Document = null);

    /// <summary>Classifies a movie's .nfo for <see cref="PreviewSyncActorAsync"/> and <see cref="SyncActorAsync"/> without
    /// writing anything. A file that can't be read or parsed throws: the two handle different exceptions.</summary>
    private static async Task<ActorNfoCheck> CheckActorInNfoAsync(
        string? nfoPath, HashSet<string> nameMatcher, string canonicalName, IReadOnlyCollection<HashSet<string>> castMatchers, CancellationToken ct)
    {
        if (nfoPath is null) return new(ActorNfoMovieStatus.NoNfoFound);
        if (new FileInfo(nfoPath).IsReadOnly) return new(ActorNfoMovieStatus.ReadOnly, "File is marked read-only.");

        var doc = await NfoText.LoadAsync(nfoPath, LoadOptions.PreserveWhitespace, ct);
        if (doc.Xml.Root is not { } root) return new(ActorNfoMovieStatus.InvalidXml, "Missing root element.");

        var match = MatchActor(root, nameMatcher, canonicalName, castMatchers);
        if (match.Elements.Count == 0) return new(ActorNfoMovieStatus.NoMatchingActorInNfo);

        return new(match.IsUpToDate ? ActorNfoMovieStatus.UpToDate : ActorNfoMovieStatus.WillUpdate, Match: match, Document: doc);
    }

    /// <summary>An .nfo's values before and its root after an actor was renamed in it, and how the write went.</summary>
    private sealed record ActorNfoRename(NfoFieldValues PreWrite, XElement Root, NfoWriteResult Written);

    /// <summary>Renames the actor in one .nfo, when <see cref="CheckActorInNfoAsync"/> finds something to rename. The
    /// rename is null when it doesn't.</summary>
    private static async Task<(ActorNfoCheck Check, ActorNfoRename? Rename)> RenameActorInNfoAsync(
        string? nfoPath, HashSet<string> nameMatcher, string canonicalName, IReadOnlyCollection<HashSet<string>> castMatchers, CancellationToken ct)
    {
        var check = await CheckActorInNfoAsync(nfoPath, nameMatcher, canonicalName, castMatchers, ct);
        if (nfoPath is null || check is not { Status: ActorNfoMovieStatus.WillUpdate, Match: { } match, Document: { Xml.Root: { } root } nfo })
        {
            return (check, null);
        }

        var preWrite = NfoDriftDetector.ReadNfo(root);
        ConsolidateAndUpdateActorElements(match.Elements, canonicalName);
        return (check, new ActorNfoRename(preWrite, root, await NfoFileWriter.WriteXmlAsync(nfoPath, nfo, ct)));
    }

    public async Task<NfoDriftPushResult> PushNfoDriftAsync(
        IReadOnlyList<int> movieIds,
        bool includeExternal,
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default)
    {
        int written = 0, skippedExternal = 0, failed = 0, stillDrifting = 0;

        for (int i = 0; i < movieIds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new TaskProgress(i + 1, movieIds.Count, "Writing .nfo files"));

            var outcome = await PushOneAsync(movieIds[i], includeExternal, NfoWriteTrigger.DriftPush, ct);
            if (outcome == PushOutcome.FileChanged)
            {
                // Edited after it was read. The drift is judged again first: that edit may make it a movie to skip.
                try
                {
                    await MovieConcurrency.RetryAsync(() => CheckMovieNfoDriftCoreAsync(movieIds[i], record: true, ct, reread: true));
                    outcome = await PushOneAsync(movieIds[i], includeExternal, NfoWriteTrigger.DriftPush, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to write Javbuddy metadata to the .nfo of movie {MovieId} after the file changed", movieIds[i]);
                    outcome = PushOutcome.Failed;
                }
            }

            switch (outcome)
            {
                case PushOutcome.Written:
                    written++;
                    break;
                case PushOutcome.WrittenStillDrifting:
                    written++;
                    stillDrifting++;
                    break;
                case PushOutcome.NothingToWrite:
                    stillDrifting++;
                    break;
                case PushOutcome.SkippedExternal:
                    skippedExternal++;
                    break;
                case PushOutcome.Failed:
                    failed++;
                    break;
                case PushOutcome.FileChanged:
                    failed++;
                    logger.LogWarning("Did not write Javbuddy metadata to the .nfo of movie {MovieId}: something else kept changing the file", movieIds[i]);
                    break;
            }
        }

        return new NfoDriftPushResult(written, skippedExternal, failed, stillDrifting);
    }

    private enum PushOutcome
    {
        NotEligible,
        SkippedExternal,
        NothingToWrite,
        Written,
        WrittenStillDrifting,
        Failed,

        /// <summary>The file was edited after it was read, so nothing was written.</summary>
        FileChanged,
    }

    private async Task<PushOutcome> PushOneAsync(int movieId, bool includeExternal, NfoWriteTrigger trigger, CancellationToken ct, bool onlyImported = false)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await LoadForNfoAsync(db, movieId, ct);

        if (movie is null || string.IsNullOrWhiteSpace(movie.Code) || movie.Status != MovieStatus.Got) return PushOutcome.NotEligible;
        if (movie.NfoDriftKind is (NfoDriftKind.ExternalEdit or NfoDriftKind.BothChanged) && !includeExternal) return PushOutcome.SkippedExternal;
        if (movie.NfoDriftKind is not (NfoDriftKind.JavbuddyChanged or NfoDriftKind.ExternalEdit or NfoDriftKind.BothChanged)) return PushOutcome.NotEligible;

        try
        {
            if (await ResolveExistingNfoPathAsync(movie.Code, ct) is not { } nfoPath) return PushOutcome.Failed;

            var nfo = await NfoText.LoadAsync(nfoPath, LoadOptions.PreserveWhitespace, ct);
            if (nfo.Xml.Root is not { } root) return PushOutcome.Failed;

            var preWrite = NfoDriftDetector.ReadNfo(root);
            // The drift was judged on other content than this, so it doesn't say whether anyone edited the file.
            if (!includeExternal && NfoBaselineState.FromJson(movie.NfoBaselineJson)?.LastDisk is { } judged && !NfoDriftDetector.AreSame(judged, preWrite))
            {
                return PushOutcome.FileChanged;
            }
            if (trigger == NfoWriteTrigger.AutoResolve && !NfoDriftDetector.MayWriteUnasked(movie, NfoBaselineState.FromJson(movie.NfoBaselineJson)))
            {
                return PushOutcome.SkippedExternal;
            }
            // Not what was edited in Javbuddy while the import was waiting.
            var anyChange = onlyImported
                ? ApplyImportedFields(movie, root) | ReconcileActors(root, LinkedActors(movie))
                : ApplyProposedChanges(movie, root);
            if (!anyChange) return PushOutcome.NothingToWrite;

            var result = await NfoFileWriter.WriteXmlAsync(nfoPath, nfo, ct);
            if (result.Status == NfoWriteStatus.FileChanged) return PushOutcome.FileChanged;
            if (result.Status != NfoWriteStatus.Saved) return PushOutcome.Failed;

            var saved = await SaveWriteAsync(db, movie, preWrite, root, result, nfoPath, trigger, NameLinkedActors);
            if (trigger == NfoWriteTrigger.AutoResolve && result.Content == result.PreviousContent) return PushOutcome.NothingToWrite;
            return saved.NfoDriftKind == NfoDriftKind.None ? PushOutcome.Written : PushOutcome.WrittenStillDrifting;
        }
        // Tried again by every library rescan, and NfoAutoResolveQueue says that files can't be written.
        catch (Exception ex) when (trigger == NfoWriteTrigger.AutoResolve && ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Couldn't write Javbuddy metadata to the .nfo of {Code}", movie.Code);
            return PushOutcome.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to write Javbuddy metadata to the .nfo of {Code}", movie.Code);
            return PushOutcome.Failed;
        }
    }

    public async Task<NfoAutoResolveResult> ResolveOwnDriftAsync(int movieId, bool onlyImported, CancellationToken ct = default)
    {
        if (onlyImported && !await IsImportPendingAsync(movieId, ct)) return NfoAutoResolveResult.NothingToDo;

        var outcome = PushOutcome.FileChanged;
        for (var tries = 0; outcome == PushOutcome.FileChanged && tries < 2; tries++)
        {
            // The recorded drift may be older than an outside edit, which must not be overwritten.
            await MovieConcurrency.RetryAsync(() => CheckMovieNfoDriftCoreAsync(movieId, record: true, ct, reread: tries > 0));
            // The check found that the imported file is gone or edited, or that nothing differs.
            if (onlyImported && !await IsImportPendingAsync(movieId, ct)) return NfoAutoResolveResult.NothingToDo;
            outcome = await PushOneAsync(movieId, includeExternal: false, NfoWriteTrigger.AutoResolve, ct, onlyImported);
        }

        switch (outcome)
        {
            case PushOutcome.Written or PushOutcome.WrittenStillDrifting:
                return NfoAutoResolveResult.Written;
            case PushOutcome.Failed or PushOutcome.FileChanged:
                return NfoAutoResolveResult.NotWritten;
            case PushOutcome.NothingToWrite:
                await ForgetImportsAsync([movieId], ct);
                break;
        }
        return NfoAutoResolveResult.NothingToDo;
    }

    private async Task<bool> IsImportPendingAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies.AnyAsync(m => m.Id == movieId && m.NfoImportedLastWriteUtc != null, ct);
    }

    public async Task ForgetImportsAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The check stored the file it looked at as the baseline's.
        await db.Movies
            .Where(m => movieIds.Contains(m.Id) && m.NfoImportedLastWriteUtc != null
                && m.NfoImportedLastWriteUtc == m.NfoBaselineLastWriteUtc && m.NfoImportedSize == m.NfoBaselineSize)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.NfoImportedLastWriteUtc, (DateTime?)null)
                .SetProperty(m => m.NfoImportedSize, (long?)null), ct);
    }

    public async Task<MovieNfoConflictResolutionResult> ResolveMovieNfoConflictAsync(
        int movieId,
        string expectedOriginalNfoContent,
        string updatedNfoContent,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(updatedNfoContent)) return new(false, false);

        XDocument updatedDoc;
        try
        {
            updatedDoc = XDocument.Parse(updatedNfoContent);
        }
        catch (XmlException)
        {
            return new(false, false);
        }

        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await LoadForNfoAsync(db, movieId, ct);

        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            logger.LogWarning("Cannot resolve .nfo conflict for movie {MovieId}: movie not found or has no code", movieId);
            return new(false, false);
        }

        var saveResult = await nfoStore.SaveRawNfoIfUnchangedAsync(movie.Code, expectedOriginalNfoContent, updatedNfoContent, ct);
        if (saveResult is not ConditionalNfoSaveResult.Saved)
        {
            return new(false, saveResult is ConditionalNfoSaveResult.FileChanged);
        }

        // Report whatever drift the accepted content still has (usually none) rather than assuming the review resolved
        // everything. The write only happens when the file still matched expectedOriginalNfoContent.
        var nfoPath = await nfoStore.ResolveNfoFilePathAsync(movie.Code, CancellationToken.None);
        if (nfoPath is not null && new FileInfo(nfoPath) is { Exists: true } savedFile)
        {
            await SaveWriteAsync(
                db,
                movie,
                TryReadNfo(expectedOriginalNfoContent) ?? NfoDriftDetector.ReadNfo(updatedDoc.Root!),
                updatedDoc.Root!,
                new NfoWriteResult(NfoWriteStatus.Saved, savedFile.LastWriteTimeUtc, savedFile.Length,
                    string.Equals(expectedOriginalNfoContent, updatedNfoContent, StringComparison.Ordinal) ? null : expectedOriginalNfoContent),
                nfoPath,
                NfoWriteTrigger.ConflictResolution,
                NameLinkedActors);
        }
        else
        {
            // Gone again right after the write: only what it replaced is left to keep.
            await NfoHistoryService.AddGenerationAsync(db, movie.Id, expectedOriginalNfoContent, updatedNfoContent, NfoWriteTrigger.ConflictResolution, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return new(true, false);
    }

    // Importing is asked for as "the file over what's stored", so it's done again when the movie changed meanwhile.
    public Task<MovieNfoConflictResolutionResult> ImportMovieNfoAsync(
        int movieId,
        string expectedOnDiskNfoContent,
        CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => ImportMovieNfoCoreAsync(movieId, expectedOnDiskNfoContent, ct));

    private async Task<MovieNfoConflictResolutionResult> ImportMovieNfoCoreAsync(int movieId, string expectedOnDiskNfoContent, CancellationToken ct)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var movie = await db.Movies.FirstOrDefaultAsync(m => m.Id == movieId, ct);
            if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
            {
                logger.LogWarning("Cannot import .nfo for movie {MovieId}: movie not found or has no code", movieId);
                return new(false, false);
            }

            var nfoPath = await nfoStore.ResolveNfoFilePathAsync(movie.Code, ct);
            if (nfoPath is null) return new(false, false);

            // The file is stat'ed before and after it is read: if it moved in between, what was parsed
            // isn't what was reviewed (or what gets recorded as the file's write time).
            FileInfo before;
            XDocument doc;
            try
            {
                before = new FileInfo(nfoPath);
                if (!before.Exists) return new(false, false);

                var current = await nfoStore.GetRawNfoAsync(movie.Code, ct);
                if (current is null) return new(false, false);
                if (!NfoText.AreSame(current, expectedOnDiskNfoContent)) return new(false, true);

                doc = XDocument.Parse(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                return new(false, false);
            }
            if (doc.Root is null) return new(false, false);

            var after = new FileInfo(nfoPath);
            if (!after.Exists || after.LastWriteTimeUtc != before.LastWriteTimeUtc || after.Length != before.Length)
            {
                return new(false, true);
            }

            var metadata = LocalNfoParser.Parse(doc.Root);
            (metadata.NfoLastWriteUtc, metadata.NfoSize) = (after.LastWriteTimeUtc, after.Length);

            // Fields an .nfo Javbuddy writes never holds (rating, remote image URLs) are kept unless the file
            // itself provides them. The metadata source becomes "Local" like any other adoption of .nfo-backed
            // metadata, so a rescan doesn't re-scrape over what was just imported.
            var (score, votes, cover, backdrop) =
                (movie.MetaRatingScore, movie.MetaRatingVotes, movie.MetaCoverUrl, movie.MetaBackdropUrl);
            LocalLibraryMetadataMapper.ApplyDescriptiveMetadata(movie, metadata, timeProvider.GetUtcNow().UtcDateTime);
            movie.MetaRatingScore ??= score;
            movie.MetaRatingVotes ??= votes;
            movie.MetaCoverUrl ??= cover;
            movie.MetaBackdropUrl ??= backdrop;
            LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(movie, metadata);

            await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
            // Saves the changes made above along with the tag links.
            await TagNormalization.ApplyToMovieAsync(db, movie, metadata.Genres, ct);
            movie.MediaNfoLastWriteUtc = after.LastWriteTimeUtc;
            await db.SaveChangesAsync(ct);
        }

        // What the import normalized reads as Javbuddy's change, unless the file was edited since.
        await CheckMovieNfoConflictAsync(movieId, ct);
        // Asked for by the user, who chose the file's side: "On import" is about sorts and rescans.
        await ForgetImportsAsync([movieId], ct);
        return new(true, false);
    }
}
