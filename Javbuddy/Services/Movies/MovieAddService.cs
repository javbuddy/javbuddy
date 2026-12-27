using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>The movie added. <see cref="NfoUnreadable"/>: its folder has an .nfo that couldn't be read, and
/// <see cref="MetadataError"/> says why; javinizer-go wasn't asked then.</summary>
public sealed record MovieAddResult(Movie Movie, bool MetadataFound, string? MetadataError, bool NfoUnreadable = false);

/// <summary><see cref="IMovieAddService.AddIfNotTrackedAsync"/>'s outcome: <see cref="Added"/> when the movie was
/// added, else <see cref="Existing"/>, the tracked movie the code already matches (it carries only <c>Id</c>,
/// <c>Code</c> and <c>Status</c>).</summary>
public sealed record MovieAddOutcome(MovieAddResult? Added, Movie? Existing);

public interface IMovieAddService
{
    /// <summary>Adds a new Missing movie by code and runs the same lookup chain as the manual
    /// "Add a movie" page: media server link lookup (never marks it Got), then metadata from
    /// the local library first, falling back to javinizer-go. A movie added under the same code meanwhile is returned
    /// as it is.</summary>
    Task<MovieAddResult> AddAsync(string code, CancellationToken ct = default);

    /// <summary><see cref="AddAsync"/>, unless the library already tracks a movie the code matches the way codes match
    /// everywhere else (<see cref="ILibraryCodeMatcher"/>: exact, then ignoring zero-padding and distributor prefixes),
    /// in which case nothing is added and that movie is returned. A code only in the delete history is added.</summary>
    Task<MovieAddOutcome> AddIfNotTrackedAsync(string code, CancellationToken ct = default);
}

/// <summary>Shared by MovieAdd.razor (manual add) and MovieDetail.razor's r18.dev preview branch
/// ("Add to Library" on a movie not yet in the library) — both need the identical
/// local-library-then-javinizer-go metadata pipeline, not two copies that can drift apart.</summary>
public sealed class MovieAddService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMediaServerClient mediaServerClient,
    ILocalLibraryClient localLibraryClient,
    IMovieLocalRefreshService localRefresh,
    IJavinizerClient javinizerClient,
    MovieChangeNotifier movieChangeNotifier,
    ILibraryCodeMatcher codeMatcher,
    ILogger<MovieAddService> logger,
    TimeProvider timeProvider) : IMovieAddService
{
    /// <summary>Uncensored for a date-coded uncensored studio code, otherwise the default. Only used for a new movie, so it
    /// never overrides a value the user set.</summary>
    public static MovieContentType ContentTypeFor(string code) =>
        CodeNormalization.IsUncensoredStudioCode(code) ? MovieContentType.Uncensored : MovieContentType.Censored;

    public async Task<MovieAddOutcome> AddIfNotTrackedAsync(string code, CancellationToken ct = default)
    {
        if ((await codeMatcher.MatchAsync(code, ct)).Tracked is { } tracked)
        {
            return new MovieAddOutcome(null, new Movie { Id = tracked.Id, Code = tracked.Code, Status = tracked.Status });
        }

        Movie movie;
        try
        {
            movie = await InsertAsync(code, ct);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            // Added since the matcher's snapshot was taken, so the unique code index refused this one.
            if (await FindByCodeAsync(code, ct) is { } added) return new MovieAddOutcome(null, added);
            throw;
        }
        return new MovieAddOutcome(await LookUpAsync(movie, code, ct), null);
    }

    private async Task<Movie?> FindByCodeAsync(string code, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies.AsNoTracking()
            .Where(m => m.Code == code)
            .Select(m => new Movie { Id = m.Id, Code = m.Code, Status = m.Status })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<MovieAddResult> AddAsync(string code, CancellationToken ct = default)
    {
        Movie movie;
        try
        {
            movie = await InsertAsync(code, ct);
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
        {
            // The caller found no movie with this code, so another add or a rescan was first. Its own lookup fills it.
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            if (await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Code == code, ct) is { } added) return new MovieAddResult(added, true, null);
            throw;
        }
        return await LookUpAsync(movie, code, ct);
    }

    /// <summary>Saves the new Missing movie (the unique code index refuses a code already tracked) and clears its
    /// delete history.</summary>
    private async Task<Movie> InsertAsync(string code, CancellationToken ct)
    {
        var movie = new Movie { Code = code, ContentType = ContentTypeFor(code) };
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.Movies.Add(movie);
            await DeletedMovieHistory.ClearAsync(db, code, ct);
            await db.SaveChangesAsync(ct);
            await PlaybackHistoryService.ReconnectAsync(db, movie, ct);
        }
        movieChangeNotifier.NotifyChanged();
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
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Syncing the files of {Code} after adding it failed", code);
            }
            return local.Metadata.NfoReadError is { } error
                ? new MovieAddResult(movie, false, error, NfoUnreadable: true)
                : new MovieAddResult(movie, true, null);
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
            return new MovieAddResult(movie, true, null);
        }

        return new MovieAddResult(movie, false, scrapeResult.ErrorMessage);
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
