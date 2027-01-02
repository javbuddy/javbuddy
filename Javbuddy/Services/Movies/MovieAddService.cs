using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Where an added movie's metadata came from.</summary>
public enum MovieMetadataSource
{
    Library,
    Javinizer,
}

/// <summary>The movie added, Got when its files are in the library already. <see cref="NfoUnreadable"/>: its folder has an .nfo that couldn't be read, and
/// <see cref="MetadataError"/> says why; javinizer-go wasn't asked then.</summary>
public sealed record MovieAddResult(Movie Movie, bool MetadataFound, string? MetadataError, bool NfoUnreadable = false)
{
    /// <summary>Null when it got no metadata. <see cref="MetadataFound"/> is also true for a movie whose folder has no .nfo:
    /// there was nothing to take, and javinizer-go wasn't asked.</summary>
    public MovieMetadataSource? MetadataSource { get; init; }
}

/// <summary><see cref="IMovieAddService.AddIfNotTrackedAsync"/>'s outcome: <see cref="Added"/> when the movie was
/// added, else <see cref="Existing"/>, the tracked movie the code already matches (it carries only <c>Id</c>,
/// <c>Code</c> and <c>Status</c>).</summary>
public sealed record MovieAddOutcome(MovieAddResult? Added, Movie? Existing)
{
    /// <summary>The movie of the code, added or not. Its code can be another form of the one asked for.</summary>
    public Movie Movie => Existing ?? Added!.Movie;
}

public interface IMovieAddService
{
    /// <summary>Adds a new Missing movie by code and looks it up: media server link (never marks it Got), then metadata
    /// from the local library first, falling back to javinizer-go. When its library folder has a video, it becomes Got as it
    /// would at the next rescan. When the library already tracks a movie the code
    /// matches the way codes match everywhere else (<see cref="ILibraryCodeMatcher"/>: exact, then ignoring zero-padding
    /// and distributor prefixes), nothing is added and that movie is returned, also when it is being added at the same moment.
    /// A code only in the delete history is added.
    /// <para>The movie gets the code in its standard form, so <see cref="Movie.Code"/> can differ from
    /// <paramref name="code"/>: as the r18.dev dump writes it, when one is imported and has the release, else
    /// <see cref="CodeNormalization.ToStandardForm"/>.</para></summary>
    Task<MovieAddOutcome> AddIfNotTrackedAsync(string code, CancellationToken ct = default);
}

/// <summary>The one way to add a movie by code, for the pages, the API, MCP, discovery and torrents: the same code
/// matching and the same lookup.</summary>
public sealed class MovieAddService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMediaServerClient mediaServerClient,
    ILocalLibraryClient localLibraryClient,
    ILibraryFolderResolver folderResolver,
    IMovieLocalRefreshService localRefresh,
    INfoSyncService nfoSync,
    IJavinizerClient javinizerClient,
    MovieChangeNotifier movieChangeNotifier,
    ILibraryCodeMatcher codeMatcher,
    IR18DevDumpStore dumpStore,
    MovieAddLock addLock,
    ILogger<MovieAddService> logger,
    TimeProvider timeProvider) : IMovieAddService
{
    /// <summary>Uncensored for a date-coded uncensored studio code, otherwise the default. Only used for a new movie, so it
    /// never overrides a value the user set.</summary>
    public static MovieContentType ContentTypeFor(string code) =>
        CodeNormalization.IsUncensoredStudioCode(code) ? MovieContentType.Uncensored : MovieContentType.Censored;

    public async Task<MovieAddOutcome> AddIfNotTrackedAsync(string code, CancellationToken ct = default)
    {
        if (await FindTrackedAsync(code, ct) is { } tracked) return new MovieAddOutcome(null, tracked);

        var standardCode = await GetStandardCodeAsync(code, ct);
        Movie movie;
        using (await addLock.TakeAsync(ct))
        {
            // Again: another add may have saved it meanwhile, in any spelling.
            if ((await FindTrackedAsync(code, ct) ?? await FindTrackedAsync(standardCode, ct)) is { } added)
            {
                return new MovieAddOutcome(null, added);
            }

            try
            {
                movie = await InsertAsync(standardCode, ct);
            }
            catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
            {
                // Added elsewhere (a library rescan) since the matcher's snapshot was taken, so the unique code index refused
                // this one.
                if (await FindByCodeAsync(standardCode, ct) is { } existing) return new MovieAddOutcome(null, existing);
                throw;
            }
        }
        return new MovieAddOutcome(await LookUpAsync(movie, standardCode, ct), null);
    }

    private async Task<Movie?> FindTrackedAsync(string code, CancellationToken ct) =>
        (await codeMatcher.MatchAsync(code, ct)).Tracked is { } tracked
            ? new Movie { Id = tracked.Id, Code = tracked.Code, Status = tracked.Status }
            : null;

    /// <summary>The form of <paramref name="code"/> a new movie gets.</summary>
    private async Task<string> GetStandardCodeAsync(string code, CancellationToken ct)
    {
        var standard = CodeNormalization.ToStandardForm(code);
        if (CodeNormalization.KeepsItsShape(code)) return standard;

        string? known = null;
        try
        {
            known = await dumpStore.FindCodeAsync(code, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The dump only improves the spelling, so a damaged one must not fail the add.
            logger.LogWarning(ex, "Looking up {Code} in the r18.dev dump failed", code);
        }
        if (known is null) return standard;

        // A movie's folder is found by its code, tolerating no more than zero-padding. One already named in the form that was
        // asked for (Torrent sort adds a movie after creating its folder) would be lost to the movie, and the next rescan
        // would import it as another one.
        return !LibraryFolderRules.IsFoundBy(standard, known) && await folderResolver.ResolveMovieFolderPathAsync(standard, ct) is not null
            ? standard
            : known;
    }

    private async Task<Movie?> FindByCodeAsync(string code, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies.AsNoTracking()
            .Where(m => m.Code == code)
            .Select(m => new Movie { Id = m.Id, Code = m.Code, Status = m.Status })
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Saves the new Missing movie (the unique code index refuses a code already tracked) and clears its
    /// delete history.</summary>
    private async Task<Movie> InsertAsync(string code, CancellationToken ct)
    {
        var movie = new Movie { Code = code, ContentType = ContentTypeFor(code) };
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            db.Movies.Add(movie);
            await DeletedMovieHistory.ClearAsync(db, code, ct);
            await db.SaveChangesAsync(ct);
            await PlaybackHistoryService.ReconnectAsync(db, movie, ct);
        }
        finally
        {
            // Drops the matcher's snapshot, also when the movie was saved and only the rest failed: the next add would miss it.
            movieChangeNotifier.NotifyChanged();
        }
        return movie;
    }

    /// <summary>The add's lookup chain for the movie just saved: media-server link, then local library metadata, else
    /// javinizer-go.</summary>
    private async Task<MovieAddResult> LookUpAsync(Movie movie, string code, CancellationToken ct)
    {
        // Link only: a Jellyfin match stores the "Open in Jellyfin" link and never marks the movie Got.
        // Metadata comes from the local/javinizer-go lookup below.
        var serverResult = await mediaServerClient.LookupMovieAsync(code, ct);
        var match = serverResult.Success ? JellyfinMetadataMapper.FindMatch(serverResult.Items, code) : null;

        if (match is not null)
        {
            await UpdateAsync(movie.Id, (_, tracked) =>
            {
                JellyfinMetadataMapper.ApplyMatch(tracked, match, timeProvider.GetUtcNow().UtcDateTime);
                return Task.CompletedTask;
            }, ct);
        }

        // Metadata: local library folders first, javinizer-go as fallback.
        var local = await localLibraryClient.TryGetMetadataAsync(code, ct);
        if (local.Found && local.Metadata is not null)
        {
            await UpdateAsync(movie.Id, async (db, tracked) =>
            {
                LocalLibraryMetadataMapper.Apply(tracked, local.Metadata, timeProvider.GetUtcNow().UtcDateTime);
                LocalLibraryMetadataMapper.FillMissingRuntimeFromMedia(tracked, local.Metadata);
                await MovieActorAssociation.SynchronizeAsync(db, tracked, ct);
                if (local.Metadata.HasNfoMetadata)
                {
                    await TagNormalization.ApplyToMovieAsync(db, tracked, local.Metadata.Genres, ct);
                }
            }, ct);

            // Metadata alone leaves MovieFiles, FileCount and VrType empty for a folder that already exists.
            // The rescan syncs the files and derives the VR format from them.
            // The movie and its metadata are saved by now, so a failed sync must not fail the add.
            try
            {
                var sync = await localRefresh.RefreshMediaInfoOnlyAsync(movie.Id, ct);
                if (!sync.Success)
                {
                    logger.LogInformation("Syncing the files of {Code} after adding it: {Message}", code, sync.ErrorMessage);
                }
                await MarkGotWhenFilesFoundAsync(movie, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Syncing the files of {Code} after adding it, or marking it Got, failed", code);
            }
            return local.Metadata.NfoReadError is { } error
                ? new MovieAddResult(movie, false, error, NfoUnreadable: true)
                : new MovieAddResult(movie, true, null) { MetadataSource = local.Metadata.HasNfoMetadata ? MovieMetadataSource.Library : null };
        }

        var scrapeResult = await javinizerClient.ScrapeAsync(code, ct);
        if (scrapeResult.Success && scrapeResult.Movie is not null)
        {
            await UpdateAsync(movie.Id, async (db, tracked) =>
            {
                MovieMetadataMapper.Apply(tracked, scrapeResult.Movie, timeProvider.GetUtcNow().UtcDateTime);
                await MovieActorAssociation.SynchronizeAsync(db, tracked, ct);
                await TagNormalization.ApplyToMovieAsync(db, tracked, scrapeResult.Movie.Genres?.Select(g => g.Name) ?? [], ct);
            }, ct);
            return new MovieAddResult(movie, true, null) { MetadataSource = MovieMetadataSource.Javinizer };
        }

        return new MovieAddResult(movie, false, scrapeResult.ErrorMessage);
    }

    /// <summary>Marks the movie just added Got when the sync found its files, and records what a rescan does for a Got
    /// movie.</summary>
    private async Task MarkGotWhenFilesFoundAsync(Movie movie, CancellationToken ct)
    {
        var status = movie.Status;
        await UpdateAsync(movie.Id, async (db, tracked) =>
        {
            // The lookup filled in the video's name and size before the sync, so they say nothing about one that failed.
            // The file rows are the sync's own.
            if (await db.MovieFiles.AnyAsync(f => f.MovieId == tracked.Id, ct)) MovieFlags.MarkGotWithVideo(tracked);
            status = tracked.Status;
        }, ct);
        // Only once it is saved: callers go by the returned movie.
        movie.Status = status;
        if (status != MovieStatus.Got) return;

        // The matcher's snapshot has the movie as Missing.
        movieChangeNotifier.NotifyChanged();
        await localRefresh.RefreshFolderStateAsync(movie.Id, ct);
        await nfoSync.CheckMovieNfoConflictAsync(movie.Id, ct);
    }

    /// <summary>Changes and saves the movie just added, unless it was deleted meanwhile; redone when it was changed
    /// meanwhile (a rescan or an open page can already reach it).</summary>
    private Task UpdateAsync(int movieId, Func<AppDbContext, Movie, Task> change, CancellationToken ct) =>
        MovieConcurrency.RetryAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (await db.Movies.FindAsync([movieId], ct) is not { } tracked) return;
            await change(db, tracked);
            await db.SaveChangesAsync(ct);
        });
}
