using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.SceneMedia;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Combines what used to be two separate tasks — LocalImageCacheTask for movie images,
/// ActorImageCacheTask for actor images — into one. Both always shared the same underlying WebP
/// cache directory (ILocalImageCache), and each task's own cleanup sweep had to separately query
/// the *other* task's table just to avoid deleting its live files out from under it (see the old
/// tasks' CleanupAsync comments). One task means one combined "live StorageIds" set and one
/// filesystem sweep, instead of two tasks cross-referencing each other's tables to stay out of
/// each other's way.
///
/// 0. Copies images an older version kept only in the cache to the object store (see ICacheOnlyImageCopier).
/// 1. Caches every tracked Movie's poster/fanart/extrafanart images (unchanged from
///    LocalImageCacheTask — see ILocalImageCacheService). Images already cached and up to date are
///    skipped, so repeat runs after the first full scan are fast.
///    While DeoVR is enabled, each movie's DeoVR thumbnail (a JPEG of its fanart — see
///    IDeoVrThumbnailService) and timeline preview mosaic (built from its trickplay set — see
///    IDeoVrTimelineService) are built here too, so DeoVR's list and seek bar don't wait on conversions.
/// 2. Caches every tracked Actor's image the same way (unchanged from ActorImageCacheTask — see
///    IActorImageCacheService).
///    Actor photos too; one whose cached file was cut off while it was written (which older versions could leave behind) is
///    converted again from its original (see IActorPhotoService.GetOrRepairBothAsync).
/// 3. One combined cleanup pass: prunes CachedImages rows (movies no longer tracked, or an
///    extrafanart index beyond a still-live folder's current count) and ActorImages rows (actors
///    no longer tracked), then sweeps the whole cache directory for any file neither table
///    references any more.</summary>
public sealed class ImageCacheTask(
    ILibraryFolderResolver folderResolver,
    ILocalLibraryClient localLibraryClient,
    ILocalImageCacheService movieImageCacheService,
    IActorImageCacheService actorImageCacheService,
    ILocalImageCache imageCache,
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageDataStore dataStore,
    ILogger<ImageCacheTask> logger,
    IActorPhotoService actorPhotoService,
    IDeoVrSettingsService deoVrSettingsService,
    IDeoVrThumbnailService deoVrThumbnailService,
    IDeoVrTimelineService deoVrTimelineService,
    ICacheOnlyImageCopier cacheOnlyImages,
    TimeProvider timeProvider) : IScheduledTask
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(24);

    // Under SQLite's bound-parameter limit, so one IN (...) list per statement is always valid.
    private const int DeleteBatchSize = 500;

    // Movies, and actor photos, whose rows the caching passes read in one query.
    private const int MovieBatchSize = 200;
    private const int PhotoBatchSize = 500;

    // Rows read (and pruned) at a time by the cleanup, so it never holds a whole table.
    private const int CleanupBatchSize = 1000;

    // The sweep leaves files written since this long before the run started. Files written during the run may belong to rows
    // the cleanup had already read past; the margin covers an encode that started earlier and hasn't written for a while.
    private static readonly TimeSpan SweepMargin = TimeSpan.FromHours(1);

    public string Name => "Image Cache";

    public string Slug => "image-cache";

    public string Description =>
        "Caches poster/fanart/extrafanart images for every tracked movie (and its DeoVR thumbnail and timeline preview while DeoVR is enabled), actor portraits, and actor photos, " +
        "then prunes cached files for anything no longer tracked.";

    public TimeSpan GetInterval() => DefaultInterval;

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        var startedAt = timeProvider.GetUtcNow().UtcDateTime;
        progress.Report(new TaskProgress(0, null, "Copying images that exist only in the cache"));
        var cacheOnly = await cacheOnlyImages.CopyAsync(ct);
        // Before the conversions, and cheap: it only reads thumbnails already on disk, so an upgraded library gets its
        // placeholders straight away instead of after the (slow) conversion passes below.
        var hashesBackfilled = await BackfillPosterBlurHashesAsync(progress, ct);
        var portraitHashesBackfilled = await BackfillPortraitBlurHashesAsync(progress, ct);
        var (movieCodes, moviesProcessed, moviesFailed, sourcelessRoles, offlineCodes, extraFanartCounts) = await CacheMoviesAsync(progress, ct);
        var (actorIds, actorsProcessed, actorsFailed) = await CacheActorsAsync(progress, ct);
        var (photoIds, photosProcessed, photosFailed) = await CacheActorPhotosAsync(progress, ct);
        var (rowsPruned, filesPruned) = await CleanupAsync(movieCodes, actorIds, sourcelessRoles, offlineCodes, extraFanartCounts, startedAt, ct);

        var imagesProcessed = moviesProcessed + actorsProcessed + photosProcessed;
        var imagesFailed = moviesFailed + actorsFailed + photosFailed;

        var summary = $"scanned {movieCodes.Count} movies / {actorIds.Count} actors / {photoIds.Count} photos, {imagesProcessed} images cached/up to date";
        if (imagesFailed > 0) summary += $", {imagesFailed} failed";
        if (cacheOnly.Copied > 0) summary += $", {cacheOnly.Copied} cache-only images copied to the object store";
        if (hashesBackfilled > 0) summary += $", {hashesBackfilled} poster placeholders computed";
        if (portraitHashesBackfilled > 0) summary += $", {portraitHashesBackfilled} portrait placeholders computed";
        if (rowsPruned > 0 || filesPruned > 0) summary += $", pruned {rowsPruned} orphaned rows / {filesPruned} orphaned files";
        return summary;
    }

    private Task<int> BackfillPosterBlurHashesAsync(IProgress<TaskProgress> progress, CancellationToken ct) =>
        BackfillBlurHashesAsync("Computing poster placeholders",
            (db, lastId) => db.CachedImages
                .Where(c => c.Id > lastId && c.Role == LocalImageCacheService.RolePoster && c.Variant == LocalImageCacheService.VariantThumb && c.BlurHash == null)
                .OrderBy(c => c.Id)
                .Select(c => new UnhashedThumbnail(c.Id, c.StorageId)),
            (db, thumbnail, hash) => db.CachedImages
                .Where(c => c.Id == thumbnail.Id && c.BlurHash == null)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.BlurHash, hash), ct),
            progress, ct);

    private Task<int> BackfillPortraitBlurHashesAsync(IProgress<TaskProgress> progress, CancellationToken ct) =>
        BackfillBlurHashesAsync("Computing portrait placeholders",
            (db, lastId) => db.ActorImages
                .Where(a => a.Id > lastId && a.Variant == ActorImageCacheService.VariantThumb && a.BlurHash == null)
                .OrderBy(a => a.Id)
                .Select(a => new UnhashedThumbnail(a.Id, a.StorageId)),
            (db, thumbnail, hash) => db.ActorImages
                .Where(a => a.Id == thumbnail.Id && a.BlurHash == null)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.BlurHash, hash), ct),
            progress, ct);

    private sealed record UnhashedThumbnail(int Id, Guid StorageId);

    /// <summary>Fills in the BlurHash placeholder of thumbnails cached before their table had the column. Thumbnails
    /// converted since carry theirs from the start, so after the first run this finds nothing.
    /// A row whose file is gone or undecodable is left for the next run. Each hash is written only where the
    /// column is still empty, so a conversion that rewrote the thumbnail meanwhile keeps its own, and a row purged
    /// meanwhile is simply not updated. It's an optional extra: a failure is logged and never stops the cache passes.</summary>
    /// <param name="unhashed">The thumbnails without a hash whose id is above the given one, by id.</param>
    private async Task<int> BackfillBlurHashesAsync(
        string stage,
        Func<AppDbContext, int, IQueryable<UnhashedThumbnail>> unhashed,
        Func<AppDbContext, UnhashedThumbnail, string, Task<int>> save,
        IProgress<TaskProgress> progress,
        CancellationToken ct)
    {
        const int batchSize = 200;
        progress.Report(new TaskProgress(0, null, stage));

        var done = 0;
        try
        {
            var lastId = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var rows = await unhashed(db, lastId).Take(batchSize).ToListAsync(ct);
                if (rows.Count == 0) break;

                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    lastId = row.Id;
                    if (BlurHashes.FromFile(imageCache.GetStoragePath(row.StorageId)) is { } hash) done += await save(db, row, hash);
                }

                progress.Report(new TaskProgress(done, null, stage));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{Stage} failed; continuing with the image cache", stage);
        }

        return done;
    }

    /// <summary>Discovers *which* movies to process from the Movies table, not by enumerating the
    /// configured root paths directly: a library folder can sit on disk long before (or without)
    /// ever being added here, and this task has no business touching/caching those — that's exactly
    /// what "Discover from Local Library" is for (see LibraryImport.razor). A tracked movie with no
    /// matching local folder at all (Missing, nothing downloaded yet) is simply skipped by
    /// CacheMovieBothAsync below (GetOrCreateBothAsync returns null — no local source, not an
    /// error).</summary>
    private async Task<(List<string> Codes, int Processed, int Failed, HashSet<(string Code, string Role)> SourcelessRoles, HashSet<string> OfflineCodes, Dictionary<string, int> ExtraFanartCounts)> CacheMoviesAsync(IProgress<TaskProgress> progress, CancellationToken ct)
    {
        const string stage = "Caching movie images";
        progress.Report(new TaskProgress(0, null, stage));

        List<string> codes;
        List<MovieLocation> gotMovies;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var movies = await db.Movies
                .Select(m => new { m.Status, Location = new MovieLocation(m.Code, m.LocalRootPath, m.LocalGroupFolder) })
                .ToListAsync(ct);
            codes = movies.Select(m => m.Location.Code).ToList();
            gotMovies = movies.Where(m => m.Status == MovieStatus.Got).Select(m => m.Location).ToList();
        }

        var scanned = 0;
        var processed = 0;
        var failed = 0;

        var roots = await folderResolver.GetRootPathsAsync(ct) ?? [];
        var allRootsOffline = roots.Count > 0 && !await folderResolver.AnyRootReachableAsync(ct);
        if (allRootsOffline)
        {
            logger.LogWarning("Configured media library roots are currently inaccessible — skipping sourceless image cleanup");
        }
        // Movies whose files can't be looked for now, so that finding no images says nothing.
        var unreachableFolders = new UnreachableFolders(allRootsOffline ? [] : await folderResolver.GetUnreachableFoldersAsync(ct));
        var offlineCodes = (allRootsOffline ? codes : gotMovies.Where(m => unreachableFolders.MayHide(m.Root, m.GroupFolder)).Select(m => m.Code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Poster/fanart (index 0) rows whose local source no longer exists — e.g. the movie's
        // poster.jpg was deleted while the movie is still tracked — so any cached copy still
        // referenced by CachedImages is now stale and should be pruned by CleanupAsync. This is
        // only tracked for the single-source poster/fanart roles; extrafanart's equivalent case
        // (an index beyond the folder's current file count) is already handled by CleanupAsync
        // via ListExtraFanartFileNamesAsync.
        var sourcelessRoles = new HashSet<(string Code, string Role)>();
        var extraFanartCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var deoVrEnabled = (await deoVrSettingsService.GetEffectiveAsync(ct)).Enabled;
        var deoVrThumbnails = deoVrEnabled ? deoVrThumbnailService : null;
        var deoVrTimelines = deoVrEnabled ? deoVrTimelineService : null;
        // With the cache disabled PregenerateAsync is null for every movie, which says nothing about its trickplay.
        var timelinesCached = imageCache.Settings.Mode != ImageCacheMode.Disabled;

        // Each movie's folder is looked up several times below, and a movie without one (every Wanted movie) is only
        // found missing in the roots' folder index, which would otherwise be walked again every 30 seconds of the run.
        // Not one from before the check above: a drive mounted since would have no images in it.
        folderResolver.ForgetFolderIndexes();
        using var heldIndexes = folderResolver.HoldFolderIndexes();

        // A movie that isn't found may be in one of these.
        var unreadableFolders = await folderResolver.ListUnreadableFoldersAsync(ct);
        unreadableFolders.ForEach(folder => LogUnreadable(folder, null));

        ILookup<(string Code, string Role, int Index), CachedImage> cachedImages = null!;
        // The batch's posters and fanart without a source or, going by the rows read ahead, a cached copy.
        var unconfirmed = new List<(string Code, string Role)>();
        foreach (var (position, code) in codes.Index())
        {
            ct.ThrowIfCancellationRequested();
            if (position % MovieBatchSize == 0) cachedImages = await ReadCachedImagesAsync(codes.GetRange(position, Math.Min(MovieBatchSize, codes.Count - position)), ct);
            scanned++;
            progress.Report(new TaskProgress(scanned, codes.Count, stage));
            // The images this movie has no source for now.
            var sourceless = new List<string>();

            switch (await CacheMovieBothAsync(code, LocalImageCacheService.RolePoster, 0, cachedImages, ct))
            {
                case true: processed += 2; break;
                case false: failed += 2; break;
                case null:
                    sourceless.Add(LocalImageCacheService.RolePoster);
                    unconfirmed.Add((code, LocalImageCacheService.RolePoster));
                    break;
            }
            switch (await CacheMovieBothAsync(code, LocalImageCacheService.RoleFanart, 0, cachedImages, ct))
            {
                case true: processed += 2; break;
                case false: failed += 2; break;
                case null:
                    sourceless.Add(LocalImageCacheService.RoleFanart);
                    unconfirmed.Add((code, LocalImageCacheService.RoleFanart));
                    // Built from the fanart, so it's as stale as a cached copy of it.
                    sourceless.Add(DeoVrThumbnailService.CacheRole);
                    break;
            }
            if (deoVrThumbnails is not null)
            {
                switch (await CacheDeoVrThumbnailAsync(deoVrThumbnails, code, ct))
                {
                    case true: processed++; break;
                    case false: failed++; break;
                }
            }
            if (deoVrTimelines is not null)
            {
                switch (await CacheDeoVrTimelineAsync(deoVrTimelines, code, ct))
                {
                    case true: processed++; break;
                    case false: failed++; break;
                    // The main file's trickplay set is gone (or the file is), so a mosaic cached from an older one is stale.
                    case null when timelinesCached: sourceless.Add(DeoVrTimeline.CacheRole); break;
                }
            }

            // Listed once here and reused for every image and for CleanupAsync's stale-index check, rather
            // than re-listed per image (each a directory enumeration, slow on a network share).
            List<string> extraNames;
            try
            {
                extraNames = await localLibraryClient.ListExtraFanartFileNamesAsync(code, ct) ?? new List<string>();
            }
            catch (IOException)
            {
                extraNames = new List<string>();
            }
            extraFanartCounts[code] = extraNames.Count;

            // Asked only when something wasn't found, and after looking, so that it covers what was found.
            if ((sourceless.Count > 0 || extraNames.Count == 0) && !offlineCodes.Contains(code) && await MayHaveUnseenImagesAsync(code, unreadableFolders, ct))
            {
                offlineCodes.Add(code);
            }
            if (!offlineCodes.Contains(code)) sourcelessRoles.UnionWith(sourceless.Select(role => (code, role)));

            var extraFolder = extraNames.Count > 0 ? await folderResolver.ResolveMovieFolderPathAsync(code, ct) : null;
            for (var i = 0; extraFolder is not null && i < extraNames.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                switch (await CacheMovieBothAsync(code, LocalImageCacheService.RoleExtraFanart, i, cachedImages, ct, Path.Combine(extraFolder, "extrafanart", extraNames[i])))
                {
                    case true: processed += 2; break;
                    case false: failed += 2; break;
                }
            }

            // Being sourceless gets an image's rows pruned, so the rows as they are now have to say so too.
            if (unconfirmed.Count > 0 && ((position + 1) % MovieBatchSize == 0 || position + 1 == codes.Count))
            {
                foreach (var image in await movieImageCacheService.FindCachedWithoutSourceAsync(unconfirmed, ct))
                {
                    processed += 2;
                    sourcelessRoles.Remove(image);
                    if (image.Role == LocalImageCacheService.RoleFanart) sourcelessRoles.Remove((image.Code, DeoVrThumbnailService.CacheRole));
                }
                unconfirmed.Clear();
            }
        }

        return (codes, processed, failed, sourcelessRoles, offlineCodes, extraFanartCounts);
    }

    /// <summary>The rows of these movies' own images, by image, so that one already cached costs no query of its own. They are
    /// out of date as soon as something else touches the cache, so they only go to <see cref="ILocalImageCacheService"/>, which
    /// reads an image's rows again before it converts it; one found missing is confirmed at the end of the batch.</summary>
    private async Task<ILookup<(string Code, string Role, int Index), CachedImage>> ReadCachedImagesAsync(List<string> codes, CancellationToken ct)
    {
        string[] roles = [LocalImageCacheService.RolePoster, LocalImageCacheService.RoleFanart, LocalImageCacheService.RoleExtraFanart];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.CachedImages.AsNoTracking()
            .Where(c => codes.Contains(c.Code) && roles.Contains(c.Role))
            .Select(c => new CachedImage { Code = c.Code, Role = c.Role, Index = c.Index, Variant = c.Variant, StorageId = c.StorageId, SourceLength = c.SourceLength, SourceLastWriteUtc = c.SourceLastWriteUtc, UpdatedAt = c.UpdatedAt })
            .ToListAsync(ct);
        return rows.ToLookup(row => ImageKey(row.Code, row.Role, row.Index));
    }

    // A row can have the movie's code in another case.
    private static (string Code, string Role, int Index) ImageKey(string code, string role, int index) => (code.ToUpperInvariant(), role, index);

    /// <summary>Whether finding no image for the movie leaves open that it has some: its folder can't be read, or wasn't found
    /// while others can't be.</summary>
    private async Task<bool> MayHaveUnseenImagesAsync(string code, List<string> unreadableFolders, CancellationToken ct)
    {
        if (await folderResolver.ResolveMovieFolderPathAsync(code, ct) is not { } folder) return unreadableFolders.Count > 0;
        if (MovieFolderFiles.FindUnreadable(folder) is not { } unreadable) return false;
        LogUnreadable(unreadable.Folder, unreadable.Reason);
        return true;
    }

    private void LogUnreadable(string folder, Exception? reason) =>
        logger.LogWarning("Library folder {Folder} couldn't be read{Reason}, so the cached images of movies that may be in it are kept. Check that the user Javbuddy runs as may read it",
            folder, reason is null ? "" : $" ({reason.Message.TrimEnd('.')})");

    private Task<(List<int> Ids, int Processed, int Failed)> CacheActorsAsync(IProgress<TaskProgress> progress, CancellationToken ct) =>
        CacheEachAsync("Caching actor images", db => db.Actors.Select(a => a.Id), CacheActorBothAsync, progress, ct);

    /// <summary>Runs <paramref name="cacheBoth"/> for every id <paramref name="ids"/> selects, reporting progress as
    /// <paramref name="stage"/>. Each id counts as two images, its thumbnail and its full size. <paramref name="readBatch"/>
    /// gets the ids of each batch of <see cref="PhotoBatchSize"/> before its first one is cached.</summary>
    private async Task<(List<int> Ids, int Processed, int Failed)> CacheEachAsync(string stage, Func<AppDbContext, IQueryable<int>> ids, Func<int, CancellationToken, Task<bool?>> cacheBoth, IProgress<TaskProgress> progress, CancellationToken ct, Func<List<int>, Task>? readBatch = null)
    {
        progress.Report(new TaskProgress(0, null, stage));

        List<int> found;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            found = await ids(db).ToListAsync(ct);
        }

        var scanned = 0;
        var processed = 0;
        var failed = 0;

        foreach (var (position, id) in found.Index())
        {
            ct.ThrowIfCancellationRequested();
            if (readBatch is not null && position % PhotoBatchSize == 0) await readBatch(found.GetRange(position, Math.Min(PhotoBatchSize, found.Count - position)));
            scanned++;
            progress.Report(new TaskProgress(scanned, found.Count, stage));

            switch (await cacheBoth(id, ct))
            {
                case true: processed += 2; break;
                case false: failed += 2; break;
            }
        }

        return (found, processed, failed);
    }

    /// <summary>Runs one item's caching; when it fails, logs that through <paramref name="logFailure"/> and returns false.
    /// Broad by design: a single bad source image (undecodable, wrong format, corrupt file) can fail at several different
    /// points in the decode/convert/write pipeline with different exception types (UnconvertibleImageException
    /// from ImageConverter and ActorImageDataStore, IOException/UnauthorizedAccessException from disk I/O).
    /// Skip this one item and keep the run going rather than enumerating every failure mode one exception type at a
    /// time.</summary>
    private static async Task<bool?> TryCacheAsync(Func<Task<bool?>> cache, Action<Exception> logFailure)
    {
        try
        {
            return await cache();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logFailure(ex);
            return false;
        }
    }

    /// <summary>Converts/caches both Thumb and Full images in a single decode pass if a local source exists
    /// (GetOrCreateBothAsync skips the work if both cached copies are already fresh).</summary>
    private Task<bool?> CacheMovieBothAsync(string code, string role, int index, ILookup<(string Code, string Role, int Index), CachedImage> cachedImages, CancellationToken ct, string? knownSourcePath = null) =>
        TryCacheAsync(
            async () =>
            {
                List<CachedImage> known = [.. cachedImages[ImageKey(code, role, index)]];
                var (thumb, full) = knownSourcePath is null
                    ? await movieImageCacheService.GetOrCreateBothAsync(code, role, index, ct, known)
                    : await movieImageCacheService.GetOrCreateBothFromSourceAsync(code, role, index, knownSourcePath, ct, known);
                return thumb is not null || full is not null ? true : null;
            },
            ex => logger.LogWarning(ex, "Failed to cache image for movie {Code} ({Role} index {Index}) — skipping", code, role, index));

    private Task<bool?> CacheDeoVrThumbnailAsync(IDeoVrThumbnailService thumbnails, string code, CancellationToken ct) =>
        TryCacheAsync(
            () => thumbnails.PregenerateAsync(code, ct),
            ex => logger.LogWarning(ex, "Failed to cache the DeoVR thumbnail for movie {Code} — skipping", code));

    private Task<bool?> CacheDeoVrTimelineAsync(IDeoVrTimelineService timelines, string code, CancellationToken ct) =>
        TryCacheAsync(
            () => timelines.PregenerateAsync(code, ct),
            ex => logger.LogWarning(ex, "Failed to cache the DeoVR timeline preview for movie {Code} — skipping", code));

    private Task<bool?> CacheActorBothAsync(int actorId, CancellationToken ct) =>
        TryCacheAsync(
            async () =>
            {
                var (thumb, full) = await actorImageCacheService.GetOrCreateBothAsync(actorId, ct);
                return thumb is not null || full is not null ? true : null;
            },
            ex => logger.LogWarning(ex, "Failed to cache image for actor {ActorId} — skipping", actorId));

    private Task<(List<int> Ids, int Processed, int Failed)> CacheActorPhotosAsync(IProgress<TaskProgress> progress, CancellationToken ct)
    {
        // As ReadCachedImagesAsync: only for IActorPhotoService, which reads a photo's row again before it changes anything.
        Dictionary<int, ActorPhoto> photos = [];
        return CacheEachAsync("Caching actor photos", db => db.ActorPhotos.Select(p => p.Id), (id, token) => CacheActorPhotoBothAsync(id, photos.GetValueOrDefault(id), token), progress, ct, readBatch: async ids =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            photos = await db.ActorPhotos.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Select(p => new ActorPhoto { Id = p.Id, ThumbStorageId = p.ThumbStorageId, FullStorageId = p.FullStorageId, AspectRatio = p.AspectRatio })
                .ToDictionaryAsync(p => p.Id, ct);
        });
    }

    private Task<bool?> CacheActorPhotoBothAsync(int photoId, ActorPhoto? known, CancellationToken ct) =>
        TryCacheAsync(
            async () =>
            {
                var (thumb, full, conversionFailed) = await actorPhotoService.GetOrRepairBothAsync(photoId, ct, known);
                if (conversionFailed) return false; // logged by the service
                return thumb is not null || full is not null ? true : null;
            },
            ex => logger.LogWarning(ex, "Failed to cache photo {PhotoId} — skipping", photoId));

    /// <summary>Removes CachedImages rows for movies no longer tracked (or an extrafanart index
    /// beyond a still-live folder's current image count, or a poster/fanart row whose local source
    /// file no longer exists even though the movie itself is still tracked — see sourcelessRoles),
    /// and ActorImages and ActorPhotos rows for actors no longer tracked, then sweeps the shared storage directory
    /// for files no table references any more — one combined "kept" set, so this single sweep can't mistake
    /// one kind of image for another's garbage the way separate sweeps had to guard against.
    /// The tables are read in id-ordered batches and only the kept storage ids stay in memory: CachedImages alone
    /// can hold hundreds of thousands of rows. Browsing, clip media and DeoVR keep writing to the cache meanwhile, so
    /// nothing written since the run started is pruned; the next run judges it.</summary>
    private async Task<(int RowsPruned, int FilesPruned)> CleanupAsync(List<string> liveCodes, List<int> liveActorIds, HashSet<(string Code, string Role)> sourcelessRoles, HashSet<string> offlineCodes, Dictionary<string, int> extraFanartCounts, DateTime startedAt, CancellationToken ct)
    {
        var kept = new KeptFiles();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (imageRows, imageFiles) = await PruneCachedImagesAsync(db, kept, liveCodes, sourcelessRoles, offlineCodes, extraFanartCounts, startedAt, ct);
        var (actorImageRows, actorImageFiles) = await PruneActorImagesAsync(db, kept, liveActorIds, ct);
        var (actorPhotoRows, actorPhotoFiles) = await PruneActorPhotosAsync(db, kept, liveActorIds, ct);
        var sweptFiles = SweepUnreferencedFiles(kept, startedAt - SweepMargin, ct);

        return (imageRows + actorImageRows + actorPhotoRows, imageFiles + actorImageFiles + actorPhotoFiles + sweptFiles);
    }

    private async Task<(int Rows, int Files)> PruneCachedImagesAsync(AppDbContext db, KeptFiles kept, List<string> liveCodes, HashSet<(string Code, string Role)> sourcelessRoles, HashSet<string> offlineCodes, Dictionary<string, int> extraFanartCounts, DateTime startedAt, CancellationToken ct)
    {
        var liveCodeSet = new HashSet<string>(liveCodes, StringComparer.OrdinalIgnoreCase);
        // The Index of a scene, highlight or apex row is that item's id, and deleting the item doesn't delete its media.
        // One created after these are read only has rows written since the run started, which are kept anyway.
        var liveSceneIds = (await db.Scenes.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var liveHighlightIds = (await db.MovieHighlights.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var liveApexIds = (await db.MovieApexes.Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        // Seeded with the counts the caching pass already listed, so a code is only re-listed if that pass never reached it.
        var extraCountsByCode = new Dictionary<string, int>(extraFanartCounts, StringComparer.OrdinalIgnoreCase);

        async Task<bool> IsStaleAsync(CachedImage row)
        {
            if (row.UpdatedAt >= startedAt) return false;
            if (!liveCodeSet.Contains(row.Code)) return true;
            if (row.SourceUrl == null && sourcelessRoles.Contains((row.Code, row.Role))) return true;
            return row.Role switch
            {
                SceneMediaService.Role => !liveSceneIds.Contains(row.Index),
                HighlightMediaService.Role => !liveHighlightIds.Contains(row.Index),
                ApexMediaService.Role => !liveApexIds.Contains(row.Index),
                LocalImageCacheService.RoleExtraFanart when !offlineCodes.Contains(row.Code) => row.Index >= await ExtraFanartCountAsync(extraCountsByCode, row.Code, ct),
                _ => false,
            };
        }

        var rowsPruned = 0;
        var filesPruned = 0;
        var lastId = 0;
        while (true)
        {
            var rows = await db.CachedImages.AsNoTracking()
                .Where(c => c.Id > lastId)
                .OrderBy(c => c.Id)
                .Take(CleanupBatchSize)
                .Select(c => new CachedImage { Id = c.Id, Code = c.Code, Role = c.Role, Index = c.Index, Variant = c.Variant, StorageId = c.StorageId, SourceUrl = c.SourceUrl, UpdatedAt = c.UpdatedAt })
                .ToListAsync(ct);
            if (rows.Count == 0) return (rowsPruned, filesPruned);
            lastId = rows[^1].Id;

            var stale = new List<CachedImage>();
            foreach (var row in rows)
            {
                if (await IsStaleAsync(row)) stale.Add(row);
                else kept.Add(row.StorageId, ILocalImageCache.FileExtension(row.Variant));
            }

            // Rows first, and only those not rewritten since they were read: a reconversion keeps the storage id, so its new
            // file would be deleted as the old one.
            foreach (var batch in stale.Chunk(DeleteBatchSize))
            {
                var ids = batch.Select(row => row.Id).ToList();
                await db.CachedImages.Where(row => ids.Contains(row.Id) && row.UpdatedAt < startedAt).ExecuteDeleteAsync(ct);
                var rewritten = (await db.CachedImages.Where(row => ids.Contains(row.Id)).Select(row => row.Id).ToListAsync(ct)).ToHashSet();
                foreach (var row in batch)
                {
                    if (rewritten.Contains(row.Id))
                    {
                        kept.Add(row.StorageId, ILocalImageCache.FileExtension(row.Variant));
                        continue;
                    }
                    rowsPruned++;
                    if (BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(row))) filesPruned++;
                }
            }
        }
    }

    private async Task<int> ExtraFanartCountAsync(Dictionary<string, int> countsByCode, string code, CancellationToken ct)
    {
        if (countsByCode.TryGetValue(code, out var count)) return count;
        try
        {
            count = (await localLibraryClient.ListExtraFanartFileNamesAsync(code, ct))?.Count ?? 0;
        }
        catch (IOException)
        {
            count = 0;
        }
        return countsByCode[code] = count;
    }

    private async Task<(int Rows, int Files)> PruneActorImagesAsync(AppDbContext db, KeptFiles kept, List<int> liveActorIds, CancellationToken ct)
    {
        var liveActorIdSet = liveActorIds.ToHashSet();
        var rowsPruned = 0;
        var filesPruned = 0;
        var lastId = 0;
        while (true)
        {
            var rows = await db.ActorImages.AsNoTracking()
                .Where(a => a.Id > lastId)
                .OrderBy(a => a.Id)
                .Take(CleanupBatchSize)
                .Select(a => new { a.Id, a.ActorId, a.StorageId, a.SourceStorageId, a.SourceExtension })
                .ToListAsync(ct);
            if (rows.Count == 0) return (rowsPruned, filesPruned);
            lastId = rows[^1].Id;

            var orphanedActorIds = await FindDeletedActorsAsync(db, liveActorIdSet, rows.Select(row => row.ActorId), ct);
            // Rows first, and only those whose actor is still gone in that same statement: a merge can have moved one to
            // another actor since it was read, and its files, the durable original included, go with it.
            var surviving = new HashSet<int>();
            foreach (var ids in rows.Where(row => orphanedActorIds.Contains(row.ActorId)).Select(row => row.Id).Chunk(DeleteBatchSize))
            {
                await db.ActorImages.Where(row => ids.Contains(row.Id) && !db.Actors.Any(a => a.Id == row.ActorId)).ExecuteDeleteAsync(ct);
                surviving.UnionWith(await db.ActorImages.Where(row => ids.Contains(row.Id)).Select(row => row.Id).ToListAsync(ct));
            }

            var sources = new List<(Guid Id, string? Extension)>();
            foreach (var row in rows)
            {
                if (!orphanedActorIds.Contains(row.ActorId) || surviving.Contains(row.Id))
                {
                    kept.Add(row.StorageId, KeptFiles.StillExtension);
                    continue;
                }
                rowsPruned++;
                if (BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(row.StorageId))) filesPruned++;
                if (row.SourceStorageId is { } sourceStorageId) sources.Add((sourceStorageId, row.SourceExtension));
            }
            await DeleteUnreferencedSourcesAsync(db, sources, ct);
        }
    }

    private async Task<(int Rows, int Files)> PruneActorPhotosAsync(AppDbContext db, KeptFiles kept, List<int> liveActorIds, CancellationToken ct)
    {
        var liveActorIdSet = liveActorIds.ToHashSet();
        var rowsPruned = 0;
        var filesPruned = 0;
        var lastId = 0;
        while (true)
        {
            var rows = await db.ActorPhotos.AsNoTracking()
                .Where(p => p.Id > lastId)
                .OrderBy(p => p.Id)
                .Take(CleanupBatchSize)
                .Select(p => new { p.Id, p.ActorId, p.ThumbStorageId, p.FullStorageId, p.SourceStorageId, p.SourceExtension })
                .ToListAsync(ct);
            if (rows.Count == 0) return (rowsPruned, filesPruned);
            lastId = rows[^1].Id;

            var orphanedActorIds = await FindDeletedActorsAsync(db, liveActorIdSet, rows.Select(row => row.ActorId), ct);
            // As for the portraits: a photo merged into another actor since it was read stays.
            var surviving = new HashSet<int>();
            foreach (var ids in rows.Where(row => orphanedActorIds.Contains(row.ActorId)).Select(row => row.Id).Chunk(DeleteBatchSize))
            {
                await db.ActorPhotos.Where(row => ids.Contains(row.Id) && !db.Actors.Any(a => a.Id == row.ActorId)).ExecuteDeleteAsync(ct);
                surviving.UnionWith(await db.ActorPhotos.Where(row => ids.Contains(row.Id)).Select(row => row.Id).ToListAsync(ct));
            }

            var sources = new List<(Guid Id, string? Extension)>();
            foreach (var row in rows)
            {
                if (!orphanedActorIds.Contains(row.ActorId) || surviving.Contains(row.Id))
                {
                    kept.Add(row.ThumbStorageId, KeptFiles.StillExtension);
                    kept.Add(row.FullStorageId, KeptFiles.StillExtension);
                    continue;
                }
                rowsPruned++;
                if (BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(row.ThumbStorageId))) filesPruned++;
                if (BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(row.FullStorageId))) filesPruned++;
                if (row.SourceStorageId is { } sourceStorageId) sources.Add((sourceStorageId, row.SourceExtension));
            }
            await DeleteUnreferencedSourcesAsync(db, sources, ct);
        }
    }

    /// <summary>Deletes the durable originals of pruned rows that no remaining portrait or photo uses. One left behind by a
    /// cancelled run is deleted by <see cref="LibraryMaintenanceTask"/>.</summary>
    private async Task DeleteUnreferencedSourcesAsync(AppDbContext db, List<(Guid Id, string? Extension)> sources, CancellationToken ct)
    {
        foreach (var batch in sources.DistinctBy(source => source.Id).Chunk(DeleteBatchSize))
        {
            var ids = batch.Select(source => (Guid?)source.Id).ToList();
            var referenced = (await db.ActorImages.Where(image => ids.Contains(image.SourceStorageId)).Select(image => image.SourceStorageId).ToListAsync(ct))
                .Concat(await db.ActorPhotos.Where(photo => ids.Contains(photo.SourceStorageId)).Select(photo => photo.SourceStorageId).ToListAsync(ct))
                .ToHashSet();
            foreach (var (id, extension) in batch)
            {
                if (!referenced.Contains(id)) await dataStore.DeleteAsync(id, extension, ct);
            }
        }
    }

    /// <summary>Which of <paramref name="actorIds"/> no longer exist. One missing from the list read when the run started is
    /// looked up again: it may have been added since, and pruning its images would delete their durable originals too.</summary>
    private static async Task<HashSet<int>> FindDeletedActorsAsync(AppDbContext db, HashSet<int> liveActorIds, IEnumerable<int> actorIds, CancellationToken ct)
    {
        var missing = actorIds.Where(id => !liveActorIds.Contains(id)).ToHashSet();
        foreach (var ids in missing.ToList().Chunk(DeleteBatchSize))
        {
            missing.ExceptWith(await db.Actors.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct));
        }
        return missing;
    }

    /// <summary>The cache files some row still references: storage ids by file extension, not storage ids alone, since a hover
    /// preview written before is a .webp under its row's storage id, while the row now expects a .webm, so it's swept as stale.</summary>
    private sealed class KeptFiles
    {
        public const string StillExtension = ".webp";

        private readonly Dictionary<string, HashSet<Guid>> storageIdsByExtension = new(StringComparer.OrdinalIgnoreCase);

        public void Add(Guid storageId, string extension)
        {
            if (!storageIdsByExtension.TryGetValue(extension, out var storageIds)) storageIdsByExtension[extension] = storageIds = [];
            storageIds.Add(storageId);
        }

        public bool Contains(string fileName) =>
            storageIdsByExtension.TryGetValue(Path.GetExtension(fileName), out var storageIds)
            && Guid.TryParseExact(Path.GetFileNameWithoutExtension(fileName), "N", out var storageId)
            && storageIds.Contains(storageId);
    }

    /// <summary>Deletes any cached file under the cache root that no row references and that was last written before
    /// <paramref name="writtenBefore"/> — the harmless leftover from a losing side of a concurrent cache-miss race, or the temp
    /// file of an interrupted encode. A newer one may be an encode in progress, or belong to a row added since the tables
    /// were read.</summary>
    private int SweepUnreferencedFiles(KeptFiles kept, DateTime writtenBefore, CancellationToken ct)
    {
        if (!Directory.Exists(imageCache.RootPath)) return 0;

        IEnumerable<FileInfo> files;
        try
        {
            files = ILocalImageCache.EnumerateFileInfos(imageCache.RootPath);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            if (!kept.Contains(file.Name) && file.LastWriteTimeUtc < writtenBefore)
            {
                if (BestEffortFile.TryDeleteFile(file.FullName)) deleted++;
            }
        }

        return deleted;
    }
}
