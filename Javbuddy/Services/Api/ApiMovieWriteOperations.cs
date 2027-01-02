using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Api;

/// <summary>A movie after fetched metadata was applied: which of the fields asked for changed, and which didn't because the fetch
/// had the same value or none.</summary>
public sealed record JavinizerApplied(MovieDetail Movie, IReadOnlyList<JavinizerField> Applied, IReadOnlyList<JavinizerField> Unchanged);

/// <summary>A movie after one tag was given to it or taken off it, and whether that call changed the movie's own tags.</summary>
public sealed record MovieTagChange(MovieDetail Movie, bool Changed);

/// <summary>The movie writes, shared by the REST write routes and the MCP write tools: each checks the movie exists (an
/// unknown one is <see cref="ApiErrorKind.NotFound"/>), acts through the same service the pages use, and turns a refusal
/// into <see cref="ApiErrorKind.Unprocessable"/> with its reason (server paths replaced), or into
/// <see cref="ApiErrorKind.Conflict"/> when the movie was changed elsewhere meanwhile. Only
/// <see cref="DeleteAsync"/> deletes anything.</summary>
public static class ApiMovieWriteOperations
{
    public const int MaxCodeLength = 50;

    /// <summary>The most movies one REST request may name: a bulk edit or an .nfo push by id. The MCP tool takes
    /// fewer.</summary>
    public const int MaxBulkMovies = 500;

    public const bool DeleteFilesByDefault = false;
    public const bool IncludeClipsByDefault = false;

    /// <summary>The per-movie review actions, by the name the REST route and the MCP tool take.</summary>
    public static readonly IReadOnlyDictionary<string, Func<IMovieCleanupService, int, CancellationToken, Task<OperationResult>>> ReviewActions =
        new Dictionary<string, Func<IMovieCleanupService, int, CancellationToken, Task<OperationResult>>>(StringComparer.Ordinal)
        {
            ["snooze"] = (cleanup, id, ct) => cleanup.SnoozeAsync(id, ct),
            ["unsnooze"] = (cleanup, id, ct) => cleanup.UnsnoozeAsync(id, ct),
            ["blacklist"] = (cleanup, id, ct) => cleanup.BlacklistAsync(id, ct),
            ["unblacklist"] = (cleanup, id, ct) => cleanup.UnblacklistAsync(id, ct),
            ["reviewed"] = (cleanup, id, ct) => cleanup.StampReviewedAsync(id, ct),
        };

    /// <summary>The release code of a movie to add or find, trimmed, or the reason it isn't one. Other text is taken only when
    /// it names a movie the library has. Only for a caller's text: the Add New page takes any, as the way in for an unusual
    /// code.</summary>
    public static async Task<ApiOutcome<string>> ValidateCodeAsync(string? code, ILibraryCodeMatcher matcher, CancellationToken ct)
    {
        var trimmed = code?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return ApiError.Invalid("code", "code is required.");
        }
        if (trimmed.Length > MaxCodeLength)
        {
            return ApiError.Invalid("code", $"code can be at most {MaxCodeLength} characters.");
        }
        if (!CodeNormalization.LooksLikeCode(trimmed) && !await IsTrackedAsync(trimmed, matcher, ct))
        {
            return ApiError.Invalid("code", $"\"{trimmed}\" isn't a release code. Send one like VLVO-135.");
        }
        return ApiOutcome.Ok(trimmed);
    }

    /// <summary>Whether text that doesn't look like a code names a tracked movie. Loose matching is meant for codes and can
    /// find anything for other text ("summer-best 10" is SUMMER-010 to it), so that must be the movie's own code, but for
    /// letter case, hyphens and spaces.</summary>
    private static async Task<bool> IsTrackedAsync(string text, ILibraryCodeMatcher matcher, CancellationToken ct) =>
        (await matcher.MatchAsync(text, ct)).Tracked is { } tracked
        && (CodeNormalization.IsOneDigitCode(text) || CodeNormalization.Normalize(tracked.Code) == CodeNormalization.Normalize(text));

    /// <summary>Adds <paramref name="code"/>, unless the library already tracks it (matched as
    /// /movies/status matches): the service's outcome says which.</summary>
    public static async Task<ApiOutcome<MovieAddOutcome>> AddAsync(string? code, IMovieAddService adds, ILibraryCodeMatcher matcher, CancellationToken ct)
    {
        var valid = await ValidateCodeAsync(code, matcher, ct);
        return valid.IsSuccess
            ? ApiOutcome.Ok(await adds.AddIfNotTrackedAsync(valid.Value, ct))
            : valid.Error;
    }

    /// <summary>The conflict for adding a movie the library already has, naming it (<c>movieId</c>,
    /// <c>matchedCode</c>), with the outcome's <c>warning</c> if it has one.</summary>
    public static ApiError AlreadyTracked(Movie existing, string? warning = null)
    {
        var extensions = new Dictionary<string, object?> { ["movieId"] = existing.Id, ["matchedCode"] = existing.Code };
        if (warning is not null) extensions["warning"] = warning;
        return ApiError.Conflict($"The library already has {existing.Code}.", extensions);
    }

    /// <summary>Removes the movie from the library, as Delete on its page does, keeping its deleted-history entry. With
    /// <paramref name="deleteFiles"/> its library folder is deleted from disk first (only a folder directly inside a
    /// configured library root; a folder that can't be deleted keeps the movie and is refused). The movie's code, for a
    /// summary.</summary>
    public static async Task<ApiOutcome<string>> DeleteAsync(int id, bool deleteFiles, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id);
        }
        var result = await movies.DeleteAsync(id, deleteFiles, ct);
        return result.Success ? ApiOutcome.Ok(movie.Code) : ApiError.Refused(result);
    }

    /// <summary>Applies one status, favorite and tag edit to up to <paramref name="maxMovies"/> movies, with a result
    /// per movie. A tag id that names no tag is a 404 for the whole request, before any movie changes.</summary>
    public static async Task<ApiOutcome<MovieBulkEditResponse>> BulkEditAsync(MovieBulkEditRequest? request, int maxMovies, IMovieBulkEditService bulk, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request?.MovieIds is not { Count: > 0 } ids || ids.Count > maxMovies)
        {
            errors["movieIds"] = [$"movieIds must hold between 1 and {maxMovies} ids."];
        }
        if (request is not null && request.Status is null && request.IsFavorite is null && request.AddTagIds is not { Count: > 0 } && request.RemoveTagIds is not { Count: > 0 })
        {
            errors[""] = ["Send at least one of status, isFavorite, addTagIds or removeTagIds."];
        }
        if (request?.AddTagIds is { } add && request.RemoveTagIds is { } remove && add.Intersect(remove).Any())
        {
            errors["removeTagIds"] = ["A tag can't be both added and removed."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (await FirstUnknownTagAsync([.. request!.AddTagIds ?? [], .. request.RemoveTagIds ?? []], tags, ct) is { } unknownTag)
        {
            return ApiError.TagNotFound(unknownTag);
        }

        var outcome = await bulk.ApplyAsync(
            request!.MovieIds!,
            new MovieBulkEdit(request.Status is { } status ? ApiMappers.ToMovieStatus(status) : null, request.IsFavorite, request.AddTagIds, request.RemoveTagIds),
            ct);
        return outcome.ErrorMessage is { } error ? ApiError.UnprocessableWithNames(error) : ApiOutcome.Ok(ApiMappers.ToMovieBulkEditResponse(outcome));
    }

    public static async Task<ApiOutcome<MovieDetail>> SetStatusAsync(int id, ApiMovieStatus? status, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        var outcome = await SetStatusWithWarningAsync(id, status, movies, details, ct);
        return outcome.IsSuccess ? ApiOutcome.Ok(outcome.Value.Movie) : outcome.Error;
    }

    /// <summary><see cref="SetStatusAsync"/>, with <see cref="MovieFlags.StatusWarning"/> for the movie afterwards.</summary>
    public static async Task<ApiOutcome<(MovieDetail Movie, string? Warning)>> SetStatusWithWarningAsync(int id, ApiMovieStatus? status, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (status is not { } value)
        {
            return ApiError.Invalid("status", $"status must be {string.Join(" or ", ApiEnum.Names<ApiMovieStatus>())}.");
        }
        var movie = await SetFlagAsync(id, () => movies.SetStatusAsync(id, ApiMappers.ToMovieStatus(value), ct), details, ct);
        if (!movie.IsSuccess) return movie.Error;
        return ApiOutcome.Ok((await ApiMovieOperations.ToDetailAsync(movie.Value, null, details, ct), MovieFlags.StatusWarning(movie.Value)));
    }

    public static async Task<ApiOutcome<MovieDetail>> SetFavoriteAsync(int id, bool? isFavorite, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (isFavorite is not { } value)
        {
            return ApiError.FlagRequired();
        }
        var movie = await SetFlagAsync(id, () => movies.SetFavoriteAsync(id, value, ct), details, ct);
        return movie.IsSuccess ? ApiOutcome.Ok(await ApiMovieOperations.ToDetailAsync(movie.Value, null, details, ct)) : movie.Error;
    }

    /// <summary>Runs a status or favorite setter, which answers false for an unknown movie and, unlike the writes that
    /// return a result, throws when every retry lost to another save. Answers the movie as read afterwards.</summary>
    private static async Task<ApiOutcome<Movie>> SetFlagAsync(int id, Func<Task<bool>> set, IMovieDetailQueryService details, CancellationToken ct)
    {
        bool found;
        try
        {
            found = await set();
        }
        catch (DbUpdateException ex) when (MovieVersioning.MayBeLostRace(ex))
        {
            return ApiError.Conflict(OperationResult.ChangedElsewhereMessage);
        }
        return found && await details.GetByIdAsync(id, ct) is { } movie ? ApiOutcome.Ok(movie) : ApiError.MovieNotFound(id);
    }

    /// <summary>Leaves the movie out of the Cleanup queue for good (<paramref name="value"/> true) or puts it back
    /// (false), as blacklist and unblacklist in <see cref="ReviewActions"/> do.</summary>
    public static async Task<ApiOutcome<MovieDetail>> SetBlacklistedAsync(int id, bool? value, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (value is not { } flag)
        {
            return ApiError.FlagRequired();
        }
        return await WriteAsync(id, details, null, () => flag ? cleanup.BlacklistAsync(id, ct) : cleanup.UnblacklistAsync(id, ct), ct);
    }

    /// <summary>Runs one of <see cref="ReviewActions"/> on the movie and answers the movie afterwards. An unknown action is
    /// invalid.</summary>
    public static async Task<ApiOutcome<MovieDetail>> ReviewAsync(int id, string? action, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (action is null || !ReviewActions.TryGetValue(action.Trim().ToLowerInvariant(), out var apply))
        {
            return ApiError.Invalid("action", $"action must be one of {string.Join(", ", ReviewActions.Keys)}.");
        }
        return await WriteAsync(id, details, null, () => apply(cleanup, id, ct), ct);
    }

    /// <summary>Overlays a metadata PATCH body onto <paramref name="current"/> and saves it (see
    /// <see cref="ApiMappers.TryReadMetadataPatch"/>). <paramref name="createMissingNfo"/>: whether a movie folder with
    /// no .nfo gets one, as when saving in the app.</summary>
    public static async Task<ApiOutcome<MovieMetadataPatchResult>> PatchMetadataAsync(
        Movie current,
        JsonElement body,
        bool createMissingNfo,
        IMovieService movies,
        IMovieDetailQueryService details,
        CancellationToken ct)
    {
        if (!ApiMappers.TryReadMetadataPatch(body, current, out var update, out var errors))
        {
            return ApiError.Invalid(errors);
        }

        // The body was laid over the movie as read just before, so a field changed since then is a conflict.
        var result = await movies.UpdateMetadataAsync(current.Id, update, createMissingNfo, ApiMappers.ToMetadataUpdate(current), ct);
        if (!result.Success)
        {
            return ApiError.Refused(result);
        }
        if (await details.GetByIdAsync(current.Id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(current.Id);
        }
        // A success's message is a warning: the edits are saved.
        return ApiOutcome.Ok(new MovieMetadataPatchResult(
            await ApiMovieOperations.ToDetailAsync(movie, null, details, ct),
            ApiMappers.RedactPaths(result.ErrorMessage)));
    }

    /// <summary>The not-found error for a version the movie doesn't have, else null.</summary>
    public static ApiError? VersionNotFound(int movieId, IEnumerable<MovieFile> files, int fileId) =>
        files.Any(f => f.Id == fileId) ? null : ApiError.NotFound($"Movie {movieId} has no version with the id {fileId}.");

    /// <summary>Applies a version edit read from a files PATCH body (see <see cref="ApiMappers.TryReadFilePatch"/>) and
    /// answers the movie's versions afterwards.</summary>
    public static async Task<ApiOutcome<ItemList<MovieVersion>>> PatchFileAsync(int id, int fileId, JsonElement body, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!ApiMappers.TryReadFilePatch(body, out var edit, out var errors))
        {
            return ApiError.Invalid(errors);
        }

        var result = await movies.UpdateFileAsync(id, fileId, edit, ct);
        if (!result.Success)
        {
            return ApiError.Refused(result);
        }

        return await ApiMovieOperations.GetVersionsAsync(id, details, ct);
    }

    /// <summary>The first of <paramref name="ids"/> that names no tag at all, or null. Actor tags exist, so they pass:
    /// the service refuses those with its own reason.</summary>
    public static async Task<int?> FirstUnknownTagAsync(IReadOnlyCollection<int> ids, ITagService tags, CancellationToken ct) =>
        ids.Count > 0 && await tags.GetUnknownTagIdsAsync(ids, ct) is [var first, ..] ? first : null;

    /// <summary>Runs <paramref name="write"/> on an existing movie and answers the movie afterwards. The movie is checked
    /// first, then <paramref name="secondaryNotFound"/> (an unknown actor or tag the write names), so neither unknown id
    /// reaches the service as a 422 or a no-op. The writes are cast, tag and review changes, which refuse in Javbuddy's own
    /// words (<see cref="ApiError.RefusedWithNames"/>).</summary>
    private static async Task<ApiOutcome<MovieDetail>> WriteAsync(
        int id,
        IMovieDetailQueryService details,
        Func<Task<ApiError?>>? secondaryNotFound,
        Func<Task<OperationResult>> write,
        CancellationToken ct)
    {
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        if (secondaryNotFound is not null && await secondaryNotFound() is { } notFound)
        {
            return notFound;
        }
        var result = await write();
        return result.Success ? await ApiMovieOperations.GetDetailAsync(id, details, ct) : ApiError.RefusedWithNames(result);
    }

    private static Func<Task<ApiError?>> ActorExists(int actorId, IActorService actors, CancellationToken ct) =>
        async () => await actors.ExistsAsync(actorId, ct) ? null : ApiError.ActorNotFound(actorId);

    private static Func<Task<ApiError?>> TagExists(int tagId, ITagService tags, CancellationToken ct) =>
        async () => await tags.GetByIdAsync(tagId, ct) is null ? ApiError.TagNotFound(tagId) : null;

    public static Task<ApiOutcome<MovieDetail>> AddActorAsync(int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        WriteAsync(id, details, ActorExists(actorId, actors, ct), () => movies.AddActorToMovieAsync(id, actorId, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> RemoveActorAsync(int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        WriteAsync(id, details, ActorExists(actorId, actors, ct), () => movies.RemoveActorFromMovieAsync(id, actorId, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> RemoveCastNameAsync(int id, string name, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        WriteAsync(id, details, null, () => movies.RemoveActorFromMovieAsync(id, name, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> AddTagAsync(int id, int tagId, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        WriteAsync(id, details, TagExists(tagId, tags, ct), async () => ToResult(await tags.AddTagToMovieAsync(id, tagId, ct)), ct);

    private static OperationResult ToResult(TagOperationResult added) => new(added.Success, added.ErrorMessage) { IsConflict = added.IsConflict };

    /// <summary>Takes the tag off the movie; with <paramref name="includeClips"/>, off its scenes, highlights and
    /// apexes too.</summary>
    public static Task<ApiOutcome<MovieDetail>> RemoveTagAsync(int id, int tagId, bool includeClips, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        WriteAsync(id, details, TagExists(tagId, tags, ct), () => includeClips ? tags.RemoveTagFromMovieAndClipsAsync(id, tagId, ct) : tags.RemoveTagFromMovieAsync(id, tagId, ct), ct);

    /// <summary><see cref="AddTagAsync"/> for the MCP tool, which says whether this call changed the movie: one that already
    /// has the tag is no error there. The caller has checked that the movie and the tag exist.</summary>
    public static async Task<ApiOutcome<MovieTagChange>> GiveTagAsync(int id, int tagId, ITagService tags, IMovieDetailQueryService details, CancellationToken ct)
    {
        var added = await tags.AddTagToMovieAsync(id, tagId, ct);
        return await ToTagChangeAsync(id, ToResult(added), added.Changed, details, ct);
    }

    /// <summary><see cref="RemoveTagAsync"/> for the MCP tool, as <see cref="GiveTagAsync"/>: a movie without the tag is no
    /// error.</summary>
    public static async Task<ApiOutcome<MovieTagChange>> TakeTagOffAsync(int id, int tagId, ITagService tags, IMovieDetailQueryService details, CancellationToken ct)
    {
        var removed = await tags.RemoveTagFromMovieAsync(id, tagId, ct);
        return await ToTagChangeAsync(id, removed, (removed as MovieTagRemoval)?.Changed, details, ct);
    }

    private static async Task<ApiOutcome<MovieTagChange>> ToTagChangeAsync(int id, OperationResult result, bool? changed, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!result.Success && changed != false)
        {
            return ApiError.RefusedWithNames(result);
        }
        var movie = await ApiMovieOperations.GetDetailAsync(id, details, ct);
        return movie.IsSuccess ? ApiOutcome.Ok(new MovieTagChange(movie.Value, changed ?? true)) : movie.Error;
    }

    public static async Task<ApiOutcome<MovieRescan>> RescanAsync(int id, IMovieRescanService rescan, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        var result = await rescan.RescanAsync(id, ct);
        return result.Success ? ApiOutcome.Ok(ApiMappers.ToMovieRescan(id, result)) : ApiError.Unprocessable(result.Message);
    }

    /// <summary>Scrapes the movie with javinizer-go and compares it field by field, holding the scrape in
    /// <paramref name="handoffs"/> under the returned <c>fetchId</c>. Changes nothing. A release javinizer-go
    /// doesn't know is <see cref="ApiErrorKind.Unprocessable"/>: a 404 would read as an unknown movie id.</summary>
    public static async Task<ApiOutcome<JavinizerFetch>> FetchJavinizerAsync(int id, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id);
        }

        var fetched = await movies.FetchJavinizerMetadataAsync(id, ct);
        if (!fetched.Success || fetched.Scraped is not { } scraped)
        {
            return fetched.Failure switch
            {
                JavinizerScrapeFailure.NotConfigured => ApiError.Unavailable("javinizer-go isn't configured."),
                JavinizerScrapeFailure.NotFound => ApiError.Unprocessable(fetched.ErrorMessage),
                _ => ApiError.BadGateway(fetched.ErrorMessage ?? "javinizer-go returned no metadata."),
            };
        }

        var handoff = handoffs.Add(id, fetched);
        return ApiOutcome.Ok(ApiMappers.ToJavinizerFetch(handoff, MovieMetadataFetchDiff.Build(movie, scraped, fetched.Actresses, fetched.IsShortened)));
    }

    public const string FetchIdRequired = "fetchId is required: the one /metadata/javinizer/fetch returned.";

    public const string FetchGoneMessage = "That fetchId is unknown, expired (a fetch is kept for 30 minutes) or another movie's. Fetch again.";

    /// <summary>The error for a fetch id that's unknown, expired or another movie's.</summary>
    public static ApiError FetchGone() => ApiError.Gone(FetchGoneMessage);

    /// <summary>Applies <paramref name="fields"/> from the javinizer-go fetch held under <paramref name="fetchId"/> for
    /// movie <paramref name="id"/>, and answers the movie afterwards with what really changed. At least one field is
    /// required.</summary>
    public static async Task<ApiOutcome<JavinizerApplied>> ApplyJavinizerAsync(
        int id,
        string? fetchId,
        IReadOnlyList<JavinizerField>? fields,
        IMovieService movies,
        IMovieDetailQueryService details,
        ApiHandoffCache handoffs,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(fetchId))
        {
            errors["fetchId"] = [FetchIdRequired];
        }
        if (fields is not { Count: > 0 } || fields.Any(f => !Enum.IsDefined(f)))
        {
            errors["fields"] = [$"fields must name at least one of {string.Join(", ", ApiEnum.Names<JavinizerField>())}."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        if (handoffs.Find<MovieMetadataFetchResult>(fetchId, id) is not { Scraped: { } scraped })
        {
            return FetchGone();
        }

        var options = MovieMetadataFetchDiff.ToImportOptions(fields!.Select(ApiMappers.ToMovieMetadataField));
        var result = await movies.ApplyJavinizerMetadataAsync(id, scraped, options, ct);
        if (!result.Success)
        {
            return ApiError.Refused(result);
        }
        var movie = await ApiMovieOperations.GetDetailAsync(id, details, ct);
        if (!movie.IsSuccess)
        {
            return movie.Error;
        }
        var applied = (MovieMetadataApplied)result;
        return ApiOutcome.Ok(new JavinizerApplied(
            movie.Value,
            [.. applied.Applied.Select(ApiMappers.ToJavinizerField)],
            [.. applied.Unchanged.Select(ApiMappers.ToJavinizerField)]));
    }

    /// <summary>Writes Javbuddy's metadata into the movie's existing .nfo.</summary>
    public static async Task<ApiOutcome<NfoSyncResult>> SyncNfoAsync(int id, INfoSyncService nfo, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        var written = await nfo.SyncMovieMetadataToNfoAsync(id, ct);
        return await details.GetNfoDriftAsync(id, ct) is { } drift
            ? ApiOutcome.Ok(new NfoSyncResult(id, written, ApiMappers.ToApiNfoDrift(drift)))
            : ApiError.MovieNotFound(id);
    }

    /// <summary>Starts writing Javbuddy's metadata into the .nfo of many drifting movies in the background: up to
    /// <paramref name="maxMovies"/> by id, or all a filter matches. A push already running is a conflict. The push as it
    /// starts; <see cref="GetNfoPush"/> follows it by its id.</summary>
    public static async Task<ApiOutcome<NfoPushJob>> PushNfoAsync(NfoPushRequest? request, int maxMovies, IMovieGridQueryService grid, IActorService actors, ITagService tags, NfoDriftPushLauncher launcher, CancellationToken ct)
    {
        if (request is null || (request.MovieIds is null) == (request.Filter is null))
        {
            return ApiError.Invalid("", "Send either movieIds or filter, not both.");
        }
        if (request.MovieIds is { } ids && (ids.Count == 0 || ids.Count > maxMovies))
        {
            return ApiError.Invalid("movieIds", $"movieIds must hold between 1 and {maxMovies} ids; use filter for more.");
        }

        var errors = new Dictionary<string, string[]>();
        ApiMovieOperations.CheckFilterRanges(request.Filter, errors);
        await ApiMovieOperations.CheckFilterIdsAsync(request.Filter, actors, tags, errors, ct);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        // As the Movies page's push: Javbuddy-changed drift, plus outside edits when asked. Explicit ids are checked
        // against the same directions by the push itself.
        NfoDriftKind[] kinds = request.IncludeExternal
            ? [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit, NfoDriftKind.BothChanged]
            : [NfoDriftKind.JavbuddyChanged];
        IReadOnlyList<int> movieIds = request.MovieIds is { } given
            ? [.. given.Distinct()]
            : await grid.GetNfoDriftMovieIdsAsync(ApiMappers.ToGridFilter(request.Filter), kinds, ct);

        _ = launcher.TryQueue(movieIds, request.IncludeExternal, out var job);
        return job is null
            ? ApiError.Conflict("A write to .nfo files is already running.")
            : ApiOutcome.Ok(ApiMappers.ToNfoPushJob(job));
    }

    /// <summary>How a push <see cref="PushNfoAsync"/> started is doing. Only the most recent ones are kept, until a
    /// restart.</summary>
    public static ApiOutcome<NfoPushJob> GetNfoPush(string id, NfoDriftPushLauncher launcher) =>
        launcher.FindJob(id) is { } job
            ? ApiOutcome.Ok(ApiMappers.ToNfoPushJob(job))
            : ApiError.NotFound($"No .nfo push has the id {id}. Only the last {NfoDriftPushLauncher.KeptJobs} are kept, until Javbuddy restarts.");
}
