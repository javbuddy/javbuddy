using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <param name="ExternalMetadataApplied">javinizer-go filled in at least one field that was empty.</param>
/// <param name="MetadataSkipped">Why javinizer-go wasn't asked, or null when it was.</param>
public sealed record MovieRescanResult(
    bool Success,
    string? Message = null,
    bool LocalFound = false,
    bool MediaInfoProbed = false,
    bool NfoApplied = false,
    bool ExternalMetadataApplied = false,
    bool ActorsSynchronized = false,
    bool JellyfinLinked = false,
    bool TrickplayQueued = false,
    bool JellyfinLinkCleared = false,
    bool LibraryUnreachable = false,
    bool NfoUnreadable = false,
    string? MetadataSkipped = null);

public interface IMovieRescanService
{
    Task<MovieRescanResult> RescanAsync(int movieId, CancellationToken ct = default);
}

/// <summary>Coordinates on-demand rescan for a single movie:
/// 1. Rescan local library files and .nfo metadata (respecting canonical metadata rules and drift handling),
///    and queue trickplay generation when the main video file has none yet.
/// 2. Query external metadata providers (javinizer-go) if configured and applicable under unified precedence rules, and
///    fill in what the movie has no value for; what it has may be the user's own, so it stays.
/// 3. Re-synchronize actor relationships and alias mappings.
/// 4. Look the movie up in Jellyfin and store its "Open in Jellyfin" link, or clear one that turns out to be wrong.</summary>
public sealed class MovieRescanService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    ILocalLibraryClient localLibraryClient,
    ILocalNfoStore nfoStore,
    IMovieLocalRefreshService localRefresh,
    IJavinizerClient javinizerClient,
    IJellyfinClient jellyfinClient,
    INfoSyncService nfoSyncService,
    ITrickplayTrigger trickplayTrigger,
    MovieChangeNotifier movieChangeNotifier,
    ILogger<MovieRescanService> logger,
    TaskActivityTracker activities,
    TimeProvider timeProvider) : IMovieRescanService
{
    public const string SkippedForLibraryMetadata = "javinizer-go isn't asked for a movie whose metadata comes from its library folder.";
    public const string SkippedForUnreadableNfo = "The movie's .nfo goes before javinizer-go, but couldn't be read.";
    public const string SkippedAsNotConfigured = "javinizer-go isn't configured.";

    /// <summary>Names a button of the movie's page; an MCP tool says it in its own terms.</summary>
    public const string UseMarkAsWanted = "If you deleted the files, use Mark as Wanted.";

    public async Task<MovieRescanResult> RescanAsync(int movieId, CancellationToken ct = default)
    {
        string? code;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var m = await db.Movies.FindAsync([movieId], ct);
            if (m is null || string.IsNullOrWhiteSpace(m.Code))
            {
                return new MovieRescanResult(false, "Movie not found.");
            }
            code = m.Code;
        }

        var activityId = activities.Start($"Rescan · {code}", "Rescanning movie…", code);
        var isCompleted = false;

        try
        {
            var localFound = false;
            var mediaInfoProbed = false;
            var nfoApplied = false;
            var externalMetadataApplied = false;
            var jellyfinLinked = false;
            var jellyfinLinkCleared = false;
            var trickplayQueued = false;
            // The movie is Got, but its files couldn't be looked for, so it was left as it is.
            var libraryUnreachable = false;
            // Set along with it when that is because this library folder can't be read.
            string? unreadableFolder = null;

            // The .nfo's genres when step 1 applies it: step 3 makes them the movie's tags. Null leaves the tags it has,
            // and step 3 only applies the rules to them (e.g. a newly added one).
            List<string>? nfoGenres = null;
            // The genres javinizer-go found in step 2, which step 3 only uses for a movie without any.
            List<string> scrapedGenres = [];

            // 1. Rescan local library files and .nfo metadata (respecting canonical metadata rules and drift handling)
            // RefreshMediaInfoOnlyAsync below probes and synchronizes every file. The preceding
            // metadata lookup only needs NFO/image data, so it must not perform duplicate probes.
            var local = await localLibraryClient.TryGetMetadataAsync(code, ct, includeMediaInfo: false);
            localFound = local.Found;
            // An .nfo that couldn't be read says nothing: what's stored stays, also where the .nfo would have replaced it.
            var nfoReadError = local.Metadata?.NfoReadError;
            // Whether this rescan would have taken the .nfo over the stored metadata, had it been readable.
            var keptForUnreadableNfo = false;

            if (local.Found)
            {
                if (local.FolderPath is not null)
                {
                    var posterPath = Path.Combine(local.FolderPath, "poster.jpg");
                    if (File.Exists(posterPath))
                    {
                        await ImageConverter.EnsureLocalPosterCroppedAsync(posterPath, ct);
                    }
                }

                var mediaResult = await localRefresh.RefreshMediaInfoOnlyAsync(movieId, ct);
                mediaInfoProbed = mediaResult.Success;
                await localRefresh.SyncImagesSignatureAsync(movieId, ct);

                // Each step below that saves the movie starts over when it was changed meanwhile.
                await MovieConcurrency.RetryAsync(async () =>
                {
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    var movie = await db.Movies.FindAsync([movieId], ct);
                    nfoApplied = false;
                    nfoGenres = null;
                    keptForUnreadableNfo = false;
                    if (movie is not null)
                    {
                        var wasMissing = movie.Status == MovieStatus.Missing;

                        if (movie.LocalFileSizeBytes > 0 || movie.MediaVideoFileName is not null)
                        {
                            movie.Status = MovieStatus.Got;
                        }

                        // Canonical metadata rules: Javbuddy has absolute authority, with
                        // one exception: a Missing movie's descriptive metadata may only ever have
                        // come from a guess (e.g. a javinizer-go scrape run while it had no local file
                        // yet, whose title can carry a prepended code) — never from a person reviewing the
                        // real file. The moment it transitions to Got, the .nfo that shipped with the
                        // actual file becomes the best-known truth and is imported over that guess.
                        var hasExistingMetadata = LocalLibraryMetadataMapper.HasExistingMetadata(movie);

                        if ((wasMissing || !hasExistingMetadata) && local.Metadata is not null)
                        {
                            LocalLibraryMetadataMapper.ApplyDescriptiveMetadata(movie, local.Metadata, timeProvider.GetUtcNow().UtcDateTime);
                            LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(movie, local.Metadata);
                            nfoApplied = nfoReadError is null;
                            keptForUnreadableNfo = nfoReadError is not null;
                            // A folder without an .nfo has no genres to offer: leave the movie's tags alone.
                            nfoGenres = local.Metadata.HasNfoMetadata ? local.Metadata.Genres : null;
                        }

                        var nfoPath = await nfoStore.ResolveNfoFilePathAsync(code, ct);
                        // Not recorded for an unreadable .nfo, which counts as not seen yet.
                        if (nfoReadError is null && nfoPath is not null && File.Exists(nfoPath))
                        {
                            movie.MediaNfoLastWriteUtc = File.GetLastWriteTimeUtc(nfoPath);
                        }

                        await db.SaveChangesAsync(ct);
                    }
                });

                // The refresh above doesn't reach the new-file trigger for an unchanged file, and that
                // trigger honors the "Generate trickplay for new movie files" setting; a manual rescan
                // queues a missing set regardless, retrying one that failed earlier.
                trickplayQueued = await trickplayTrigger.OnRescanAsync(movieId, ct);
            }
            else if (!local.FolderUnreadable)
            {
                var anyRootReachable = await folderResolver.AnyRootReachableAsync(ct);
                await MovieConcurrency.RetryAsync(async () =>
                {
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    var movie = await db.Movies.Include(m => m.MovieFiles).FirstOrDefaultAsync(m => m.Id == movieId, ct);
                    if (movie is null) return;

                    // A Wanted movie without files, the usual case here: nothing to take back, so the library isn't looked through.
                    if (movie is { Status: MovieStatus.Missing, LocalRootPath: null, LocalFileSizeBytes: null, MediaVideoFileName: null, MovieFiles.Count: 0 }) return;

                    // A movie that may sit in an offline folder isn't known to be gone — leave it alone.
                    var unreachablePaths = await folderResolver.GetUnreachableFoldersAsync([new MovieLocation(code, movie.LocalRootPath, movie.LocalGroupFolder)], ct);
                    var unreachableFolders = new UnreachableFolders(unreachablePaths);
                    if (!anyRootReachable || unreachableFolders.MayHide(movie.LocalRootPath, movie.LocalGroupFolder))
                    {
                        libraryUnreachable = movie.Status == MovieStatus.Got && unreachableFolders.Any;
                        unreadableFolder = (await folderResolver.ListUnreadableFoldersAsync(ct))
                            .Find(folder => unreachablePaths.Any(path => UnreachableFolders.IsSameFolder(path, folder)));
                        return;
                    }

                    // Its drive may have come back between the lookup above and the check, which then says nothing about it.
                    // The kept folder listing can be older than that.
                    folderResolver.ForgetFolderIndexes();
                    if (!string.IsNullOrWhiteSpace(await folderResolver.ResolveMovieFolderPathAsync(code, ct))) return;

                    // It may have been moved into a folder that can't be looked into.
                    if ((await folderResolver.ListUnreadableFoldersAsync(ct)).FirstOrDefault() is { } unreadable)
                    {
                        libraryUnreachable = movie.Status == MovieStatus.Got;
                        unreadableFolder = unreadable;
                        return;
                    }

                    if (movie.Status == MovieStatus.Got)
                    {
                        movie.Status = MovieStatus.Missing;
                    }
                    LocalLibraryMetadataMapper.ClearLocalFileData(movie);
                    db.MovieFiles.RemoveRange(movie.MovieFiles);
                    await db.SaveChangesAsync(ct);
                });
            }

            // 2. Query external metadata providers (javinizer-go) if configured and applicable under unified precedence rules
            JavinizerScrapeResult? scraped = null;
            string? metadataSkipped = null;
            await MovieConcurrency.RetryAsync(async () =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var movie = await db.Movies.FindAsync([movieId], ct);
                metadataSkipped = null;
                if (movie is not null)
                {
                    // Unified precedence: Local .nfo metadata takes precedence over external scrapers.
                    // Only query javinizer-go if the movie's metadata is not sourced from Local, or would be now if its .nfo
                    // could be read. Any other movie is refreshed as with a readable .nfo, which it doesn't take either.
                    if (keptForUnreadableNfo)
                    {
                        metadataSkipped = SkippedForUnreadableNfo;
                    }
                    else if (movie.MetaSourceName is LocalLibraryMetadataMapper.LocalSourceName or LocalLibraryMetadataMapper.GeneratedSourceName)
                    {
                        metadataSkipped = SkippedForLibraryMetadata;
                    }
                    else
                    {
                        var javinizerBaseUrl = await javinizerClient.GetBaseUrlAsync(ct);
                        if (string.IsNullOrWhiteSpace(javinizerBaseUrl))
                        {
                            metadataSkipped = SkippedAsNotConfigured;
                        }
                        else
                        {
                            var scrapeResult = scraped ??= await javinizerClient.ScrapeAsync(code, ct);
                            if (scrapeResult.Success && scrapeResult.Movie is not null)
                            {
                                // The scraped runtime is that of the full video.
                                var removals = await db.CompletedSceneRemovals.AsNoTracking().Where(r => r.MovieId == movieId).ToListAsync(ct);
                                externalMetadataApplied = MovieMetadataMapper.FillMissing(movie, scrapeResult.Movie, timeProvider.GetUtcNow().UtcDateTime, fillRuntime: !SceneRemovalSavings.IsShortened(movie, removals));
                                await db.SaveChangesAsync(ct);
                                scrapedGenres = scrapeResult.Movie.Genres?.Select(g => g.Name).OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).ToList() ?? [];
                            }
                            else
                            {
                                logger.LogDebug("javinizer-go scrape for {Code} did not return metadata: {Error}", code, scrapeResult.ErrorMessage);
                            }
                        }
                    }
                }
            });

            // 3. Re-synchronize actor relationships and alias mappings
            await MovieConcurrency.RetryAsync(async () =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var movie = await db.Movies.FindAsync([movieId], ct);
                if (movie is not null)
                {
                    await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
                    // Asked here, not in step 2, so a tag added in between counts: the save below conflicts with a later one.
                    if (nfoGenres is null && scrapedGenres.Count > 0 && !await HasOwnGenresAsync(db, movie, ct))
                    {
                        await TagNormalization.ApplyToMovieAsync(db, movie, scrapedGenres, ct);
                        // Not when all of them are ignored, or are tags its clips already gave it.
                        if (await HasOwnGenresAsync(db, movie, ct)) externalMetadataApplied = true;
                    }
                    else if (nfoGenres is not null)
                    {
                        await TagNormalization.ApplyToMovieAsync(db, movie, nfoGenres, ct);
                    }
                    else
                    {
                        await TagNormalization.ApplyToMovieAsync(db, movie, ct);
                    }
                    await db.SaveChangesAsync(ct);
                }
            });

            if (localFound)
            {
                await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);
            }

            // 4. Look the movie up in Jellyfin and store its link
            if (await jellyfinClient.IsEnabledAsync(ct))
            {
                var link = await ReadJellyfinLinkAsync(movieId, ct);
                var lookupResult = await jellyfinClient.LookupMovieAsync(code, ct);
                var match = lookupResult.Success ? JellyfinMetadataMapper.FindMatch(lookupResult.Items, code) : null;
                if (lookupResult.Success && match is null && link is not null)
                {
                    jellyfinLinkCleared = await ClearWrongJellyfinLinkAsync(movieId, code, link, ct);
                }

                jellyfinLinked = await MovieConcurrency.RetryAsync(async () =>
                {
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    var movie = await db.Movies.FindAsync([movieId], ct);
                    if (movie is null) return false;

                    if (match is not null)
                    {
                        JellyfinMetadataMapper.ApplyMatch(movie, match, timeProvider.GetUtcNow().UtcDateTime);
                    }
                    else if (lookupResult.Success)
                    {
                        movie.JellyfinCheckedAt = timeProvider.GetUtcNow().UtcDateTime;
                        // A rescan usually follows a file change, so the link sync starts its back-off over.
                        movie.JellyfinRetryAt = null;
                    }
                    await db.SaveChangesAsync(ct);
                    return match is not null;
                });
            }

            movieChangeNotifier.NotifyChanged();

            var message = "Rescan completed.";
            if (local.FolderUnreadable)
            {
                message += $" The folder of {code} couldn't be read, so what Javbuddy knows of its files was kept. Check that the user Javbuddy runs as may read it.";
            }
            if (libraryUnreachable)
            {
                // In quotes, so that the API can replace all of a path with spaces in it (RedactPaths).
                var reason = unreadableFolder is null ? $"a library folder isn't reachable ({UnreachableFolders.Reason})" : $"the library folder \"{unreadableFolder}\" couldn't be read";
                message += $" The movie stays Got, although its files weren't found: {reason}. {UseMarkAsWanted}";
            }
            if (nfoReadError is not null)
            {
                message += $" The .nfo of {code} couldn't be read ({nfoReadError}){(externalMetadataApplied ? "" : ", so the movie's stored metadata was kept")}. Once the file is fixed, the next rescan reads it again.";
            }
            if (jellyfinLinkCleared)
            {
                message += $" Removed the Jellyfin link: it opened another movie, or one Jellyfin no longer has, and no match for {code} was found.";
            }
            activities.Complete(activityId, message);
            isCompleted = true;

            return new MovieRescanResult(
                Success: true,
                Message: message,
                LocalFound: localFound,
                MediaInfoProbed: mediaInfoProbed,
                NfoApplied: nfoApplied,
                ExternalMetadataApplied: externalMetadataApplied,
                ActorsSynchronized: true,
                JellyfinLinked: jellyfinLinked,
                TrickplayQueued: trickplayQueued,
                JellyfinLinkCleared: jellyfinLinkCleared,
                LibraryUnreachable: libraryUnreachable || local.FolderUnreadable,
                NfoUnreadable: nfoReadError is not null,
                // A try that lost to another save may have asked it.
                MetadataSkipped: scraped is null ? metadataSkipped : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            activities.Complete(activityId, "Rescan cancelled.");
            isCompleted = true;
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rescan failed for movie {Code} (id {MovieId})", code, movieId);
            activities.Complete(activityId, "Rescan failed.", failed: true);
            isCompleted = true;
            var reason = ex is DbUpdateException failure && MovieVersioning.MayBeLostRace(failure)
                ? "the movie, or an actor or tag of it, was changed or deleted in the meantime. Try again."
                : ex.Message;
            return new MovieRescanResult(false, $"Rescan failed: {reason}");
        }
        finally
        {
            if (!isCompleted)
            {
                activities.Complete(activityId, "Rescan interrupted or failed.", failed: true);
            }
        }
    }

    /// <summary>Whether the movie has genres besides the tags its clips carry, which stay next to any it gets.</summary>
    private static async Task<bool> HasOwnGenresAsync(AppDbContext db, Movie movie, CancellationToken ct)
    {
        var links = await db.MovieTags.AsNoTracking().Where(t => t.MovieId == movie.Id).Select(t => t.IsExplicit).ToListAsync(ct);
        // Genre text without a single link hasn't been made into tags yet.
        return links.Count > 0 ? links.Contains(true) : !string.IsNullOrWhiteSpace(movie.MetaGenres);
    }

    private sealed record JellyfinLink(string ItemId, string? ServerId, DateTime? CheckedAt);

    private async Task<JellyfinLink?> ReadJellyfinLinkAsync(int movieId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies
            .Where(m => m.Id == movieId && m.JellyfinItemId != null && m.JellyfinItemId != "")
            .Select(m => new JellyfinLink(m.JellyfinItemId!, m.JellyfinServerId, m.JellyfinCheckedAt))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Clears the link when the item it opens is certainly another movie or gone. That the search found no match
    /// isn't enough: it covers names and original titles only, so it misses a linked item whose title lacks the code.</summary>
    private async Task<bool> ClearWrongJellyfinLinkAsync(int movieId, string code, JellyfinLink link, CancellationToken ct)
    {
        var linked = await jellyfinClient.GetLinkedItemAsync(link.ItemId, link.ServerId, ct);
        var wrong = linked switch
        {
            { State: JellyfinLinkState.Gone } => !await MayBeOfflineAsync(movieId, ct),
            { State: JellyfinLinkState.Found, Item: { } item } => JellyfinMetadataMapper.IsAnotherMovie(item, code, await GetOwnedLongerCodesAsync(movieId, code, ct)),
            _ => false,
        };
        if (!wrong) return false;

        // The link fields are bookkeeping, for which the last save wins (see MovieVersioning), so the condition is what
        // keeps a link that the link sync or another rescan stored or confirmed while Jellyfin was being asked.
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cleared = await db.Movies
            .Where(m => m.Id == movieId && m.JellyfinItemId == link.ItemId && m.JellyfinCheckedAt == link.CheckedAt)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.JellyfinItemId, (string?)null)
                .SetProperty(m => m.JellyfinServerId, (string?)null), ct) > 0;
        if (cleared)
        {
            logger.LogInformation("Removed the Jellyfin link of {Code}: item {ItemId} is {Reason}", code, link.ItemId,
                linked.State == JellyfinLinkState.Gone ? "gone" : "another movie");
        }
        return cleared;
    }

    /// <summary>Whether the movie's files may be in a library folder that is offline now. Jellyfin may have dropped the item for
    /// the same reason, and gives it the same id when the files are back.</summary>
    private async Task<bool> MayBeOfflineAsync(int movieId, CancellationToken ct)
    {
        MovieLocation? movie;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movie = await db.Movies.Where(m => m.Id == movieId).Select(m => new MovieLocation(m.Code, m.LocalRootPath, m.LocalGroupFolder)).FirstOrDefaultAsync(ct);
        }
        if (movie is null) return false;

        return new UnreachableFolders(await folderResolver.GetUnreachableFoldersAsync([movie], ct)).MayHide(movie.Root, movie.GroupFolder);
    }

    /// <summary>The codes of other movies with a file that end in <paramref name="code"/> ("XABP-123" for "ABP-123").</summary>
    private async Task<List<string>> GetOwnedLongerCodesAsync(int movieId, string code, CancellationToken ct)
    {
        var pattern = SqlLike.EndsWith(code);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies
            .Where(m => m.Id != movieId && m.Status == MovieStatus.Got && DbText.Like(m.Code, pattern, SqlLike.EscapeChar))
            .Select(m => m.Code)
            .ToListAsync(ct);
    }
}
