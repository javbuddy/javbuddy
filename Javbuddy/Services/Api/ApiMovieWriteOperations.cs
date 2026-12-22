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

/// <summary>The movie writes, shared by the REST write routes and the MCP write tools: each checks the movie exists (an
/// unknown one is <see cref="ApiErrorKind.NotFound"/>), acts through the same service the pages use, and turns a refusal
/// into <see cref="ApiErrorKind.Unprocessable"/> with its reason (server paths replaced), or into
/// <see cref="ApiErrorKind.Conflict"/> when the movie was changed elsewhere meanwhile. Only
/// <see cref="DeleteAsync"/> deletes anything.</summary>
public static class ApiMovieWriteOperations
{
    public const int MaxCodeLength = 50;

    /// <summary>The per-movie review actions, by the name the REST route and the MCP tool take.</summary>
    public static readonly IReadOnlyDictionary<string, Func<IMovieCleanupService, int, CancellationToken, Task<OperationResult>>> ReviewActions =
        new Dictionary<string, Func<IMovieCleanupService, int, CancellationToken, Task<OperationResult>>>(StringComparer.Ordinal)
        {
            ["snooze"] = (cleanup, id, ct) => cleanup.SnoozeAsync(id, ct),
            ["blacklist"] = (cleanup, id, ct) => cleanup.BlacklistAsync(id, ct),
            ["unblacklist"] = (cleanup, id, ct) => cleanup.UnblacklistAsync(id, ct),
            ["reviewed"] = (cleanup, id, ct) => cleanup.StampReviewedAsync(id, ct),
        };

    /// <summary>The release code to add, trimmed, or the reason it isn't one.</summary>
    public static ApiOutcome<string> ValidateCode(string? code)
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
        if (!trimmed.Any(char.IsLetterOrDigit))
        {
            return ApiError.Invalid("code", $"\"{trimmed}\" isn't a release code.");
        }
        return ApiOutcome.Ok(trimmed);
    }

    /// <summary>Adds <paramref name="code"/> as wanted, unless the library already tracks it (matched as
    /// /movies/status matches): the service's outcome says which.</summary>
    public static async Task<ApiOutcome<MovieAddOutcome>> AddAsync(string? code, IMovieAddService adds, CancellationToken ct)
    {
        var valid = ValidateCode(code);
        return valid.IsSuccess
            ? ApiOutcome.Ok(await adds.AddIfNotTrackedAsync(valid.Value, ct))
            : valid.Error;
    }

    /// <summary>The conflict for adding a movie the library already has, naming it (<c>movieId</c>,
    /// <c>matchedCode</c>).</summary>
    public static ApiError AlreadyTracked(Movie existing) => ApiError.Conflict(
        $"The library already has {existing.Code}.",
        new Dictionary<string, object?> { ["movieId"] = existing.Id, ["matchedCode"] = existing.Code });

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
        return result.Success ? ApiOutcome.Ok(movie.Code ?? $"movie {id}") : ApiError.Refused(result);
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
        return outcome.ErrorMessage is { } error ? ApiError.Unprocessable(error) : ApiOutcome.Ok(ApiMappers.ToMovieBulkEditResponse(outcome));
    }

    public static async Task<ApiOutcome<MovieDetail>> SetStatusAsync(int id, ApiMovieStatus? status, IMovieService movies, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        if (status is not { } value)
        {
            return ApiError.Invalid("status", $"status must be {string.Join(" or ", ApiEnum.Names<ApiMovieStatus>())}.");
        }
        return await SetFlagAsync(id, () => movies.SetStatusAsync(id, ApiMappers.ToMovieStatus(value), ct), details, pathBase, ct);
    }

    public static async Task<ApiOutcome<MovieDetail>> SetFavoriteAsync(int id, bool? isFavorite, IMovieService movies, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        if (isFavorite is not { } value)
        {
            return ApiError.Invalid("value", "value must be true or false.");
        }
        return await SetFlagAsync(id, () => movies.SetFavoriteAsync(id, value, ct), details, pathBase, ct);
    }

    /// <summary>Runs a status or favorite setter, which answers false for an unknown movie and, unlike the writes that
    /// return a result, throws when every retry lost to another save.</summary>
    private static async Task<ApiOutcome<MovieDetail>> SetFlagAsync(int id, Func<Task<bool>> set, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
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
        return found ? await ApiMovieOperations.GetDetailAsync(id, details, pathBase, ct) : ApiError.MovieNotFound(id);
    }

    public static async Task<ApiOutcome<MovieDetail>> SetBrokenBFramesAsync(int id, bool? value, IMovieCleanupService cleanup, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        if (value is not { } flag)
        {
            return ApiError.Invalid("value", "value must be true or false.");
        }
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        var result = flag ? await cleanup.MarkBrokenBFrameAsync(id, ct) : await cleanup.UnmarkBrokenBFrameAsync(id, ct);
        return result.Success ? await ApiMovieOperations.GetDetailAsync(id, details, pathBase, ct) : ApiError.Refused(result);
    }

    /// <summary>Leaves the movie out of the Cleanup queue for good (<paramref name="value"/> true) or puts it back
    /// (false), as blacklist and unblacklist in <see cref="ReviewActions"/> do.</summary>
    public static async Task<ApiOutcome<MovieDetail>> SetBlacklistedAsync(int id, bool? value, IMovieCleanupService cleanup, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        if (value is not { } flag)
        {
            return ApiError.Invalid("value", "value must be true or false.");
        }
        return await WriteAsync(id, details, pathBase, null, () => flag ? cleanup.BlacklistAsync(id, ct) : cleanup.UnblacklistAsync(id, ct), ct);
    }

    /// <summary>Runs one of <see cref="ReviewActions"/> on the movie. An unknown action is invalid.</summary>
    public static async Task<ApiOutcome<bool>> ReviewAsync(int id, string? action, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (action is null || !ReviewActions.TryGetValue(action.Trim().ToLowerInvariant(), out var apply))
        {
            return ApiError.Invalid("action", $"action must be one of {string.Join(", ", ReviewActions.Keys)}.");
        }
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        var result = await apply(cleanup, id, ct);
        return result.Success ? ApiOutcome.Ok(true) : ApiError.Refused(result);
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
        string pathBase,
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
            await ApiMovieOperations.ToDetailAsync(movie, null, details, pathBase, ct),
            ApiMappers.RedactPaths(result.ErrorMessage)));
    }

    /// <summary>The not-found error for a version the movie doesn't have, else null.</summary>
    public static ApiError? VersionNotFound(int movieId, IEnumerable<MovieFile> files, int fileId) =>
        files.Any(f => f.Id == fileId) ? null : ApiError.NotFound($"Movie {movieId} has no version with the id {fileId}.");

    /// <summary>Applies a version edit read from a files PATCH body (see <see cref="ApiMappers.TryReadFilePatch"/>) and
    /// answers the movie's versions afterwards.</summary>
    public static async Task<ApiOutcome<IReadOnlyList<MovieVersion>>> PatchFileAsync(int id, int fileId, JsonElement body, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!ApiMappers.TryReadFilePatch(body, out var edit, out var errors))
        {
            return ApiError.Invalid(errors);
        }

        // In the metadata editor's order: content type, then VR format; then primary, which syncs the movie from it.
        if (edit.ContentType is { } contentType && await movies.SetFileContentTypeAsync(id, fileId, contentType, ct) is { Success: false } typeFailed)
        {
            return ApiError.Refused(typeFailed);
        }
        if ((edit.SetVrType || edit.DetectVr) && await movies.SetVrTypeAsync(id, fileId, edit.VrType, edit.DetectVr, ct) is { Success: false } vrFailed)
        {
            return ApiError.Refused(vrFailed);
        }
        if (edit.SetPrimary && await movies.SetPrimaryFileAsync(id, fileId, ct) is { Success: false } primaryFailed)
        {
            return ApiError.Refused(primaryFailed);
        }

        return await ApiMovieOperations.GetVersionsAsync(id, details, ct);
    }

    /// <summary>The first of <paramref name="ids"/> that names no tag at all, or null. Actor tags exist, so they pass:
    /// the service refuses those with its own reason. One primary-key read per distinct id: a bulk edit names a few
    /// tags, and listing every tag would count each one's movies and scenes.</summary>
    public static async Task<int?> FirstUnknownTagAsync(IReadOnlyCollection<int> ids, ITagService tags, CancellationToken ct)
    {
        foreach (var id in ids.Distinct())
        {
            if (await tags.GetByIdAsync(id, ct) is null) return id;
        }
        return null;
    }

    /// <summary>Runs <paramref name="write"/> on an existing movie and answers the movie afterwards. The movie is checked
    /// first, then <paramref name="secondaryNotFound"/> (an unknown actor or tag the write names), so neither unknown id
    /// reaches the service as a 422 or a no-op.</summary>
    private static async Task<ApiOutcome<MovieDetail>> WriteAsync(
        int id,
        IMovieDetailQueryService details,
        string pathBase,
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
        return result.Success ? await ApiMovieOperations.GetDetailAsync(id, details, pathBase, ct) : ApiError.Refused(result);
    }

    private static Func<Task<ApiError?>> ActorExists(int actorId, IActorService actors, CancellationToken ct) =>
        async () => await actors.ExistsAsync(actorId, ct) ? null : ApiError.ActorNotFound(actorId);

    private static Func<Task<ApiError?>> TagExists(int tagId, ITagService tags, CancellationToken ct) =>
        async () => await tags.GetByIdAsync(tagId, ct) is null ? ApiError.TagNotFound(tagId) : null;

    public static Task<ApiOutcome<MovieDetail>> AddActorAsync(int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        WriteAsync(id, details, pathBase, ActorExists(actorId, actors, ct), () => movies.AddActorToMovieAsync(id, actorId, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> RemoveActorAsync(int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        WriteAsync(id, details, pathBase, ActorExists(actorId, actors, ct), () => movies.RemoveActorFromMovieAsync(id, actorId, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> RemoveCastNameAsync(int id, string name, IMovieService movies, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        WriteAsync(id, details, pathBase, null, () => movies.RemoveActorFromMovieAsync(id, name, ct), ct);

    public static Task<ApiOutcome<MovieDetail>> AddTagAsync(int id, int tagId, ITagService tags, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        WriteAsync(id, details, pathBase, TagExists(tagId, tags, ct), async () => await tags.AddTagToMovieAsync(id, tagId, ct) is { Success: false } refused
            ? new OperationResult(false, refused.ErrorMessage) { IsConflict = refused.IsConflict }
            : new OperationResult(true), ct);

    /// <summary>Takes the tag off the movie; with <paramref name="includeClips"/>, off its scenes, highlights and
    /// apexes too.</summary>
    public static Task<ApiOutcome<MovieDetail>> RemoveTagAsync(int id, int tagId, bool includeClips, ITagService tags, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        WriteAsync(id, details, pathBase, TagExists(tagId, tags, ct), () => includeClips ? tags.RemoveTagFromMovieAndClipsAsync(id, tagId, ct) : tags.RemoveTagFromMovieAsync(id, tagId, ct), ct);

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
    /// <paramref name="handoffs"/> under the returned <c>fetchId</c>. Changes nothing.</summary>
    public static async Task<ApiOutcome<JavinizerFetch>> FetchJavinizerAsync(int id, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id);
        }

        var fetched = await movies.FetchJavinizerMetadataAsync(id, ct);
        if (fetched.NotConfigured)
        {
            return ApiError.Unavailable("javinizer-go isn't configured.");
        }
        if (!fetched.Success || fetched.Scraped is not { } scraped)
        {
            return ApiError.BadGateway(ApiMappers.RedactPaths(fetched.ErrorMessage) ?? "javinizer-go returned no metadata.");
        }

        var handoff = handoffs.Add(id, fetched);
        return ApiOutcome.Ok(ApiMappers.ToJavinizerFetch(handoff, MovieMetadataFetchDiff.Build(movie, scraped, fetched.Actresses)));
    }

    /// <summary>The error for a fetch id that's unknown, expired or another movie's.</summary>
    public static ApiError FetchGone() =>
        ApiError.Gone("That fetchId is unknown, expired (a fetch is kept for 30 minutes) or another movie's. Fetch again.");

    /// <summary>Applies <paramref name="fields"/> from the javinizer-go fetch held under <paramref name="fetchId"/> for
    /// movie <paramref name="id"/>, and answers the movie afterwards. At least one field is required.</summary>
    public static async Task<ApiOutcome<MovieDetail>> ApplyJavinizerAsync(
        int id,
        string? fetchId,
        IReadOnlyList<JavinizerField>? fields,
        IMovieService movies,
        IMovieDetailQueryService details,
        ApiHandoffCache handoffs,
        string pathBase,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(fetchId))
        {
            errors["fetchId"] = ["fetchId is required: the one /metadata/javinizer/fetch returned."];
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
        return result.Success ? await ApiMovieOperations.GetDetailAsync(id, details, pathBase, ct) : ApiError.Refused(result);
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
    public static async Task<ApiOutcome<NfoPushJob>> PushNfoAsync(NfoPushRequest? request, int maxMovies, IMovieGridQueryService grid, NfoDriftPushLauncher launcher, CancellationToken ct)
    {
        if (request is null || (request.MovieIds is null) == (request.Filter is null))
        {
            return ApiError.Invalid("", "Send either movieIds or filter, not both.");
        }
        if (request.MovieIds is { } ids && (ids.Count == 0 || ids.Count > maxMovies))
        {
            return ApiError.Invalid("movieIds", $"movieIds must hold between 1 and {maxMovies} ids; use filter for more.");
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
