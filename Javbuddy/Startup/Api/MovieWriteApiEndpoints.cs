using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/movies</c> writes that delete nothing: add, status and favorite, bulk edit, metadata and
/// version edits, review flags, cast and tags, rescan, Javinizer refresh and .nfo writes. Each acts through the same
/// service the page uses. An unknown movie (or version) in the path is a 404; a service that refuses is a 422 with its
/// reason (any server path in it replaced). Setters are idempotent, and a movie write answers with the movie as it is
/// afterwards.</summary>
public static class MovieWriteApiEndpoints
{
    public const int MaxBulkMovies = 500;
    public const int MaxCodeLength = 50;

    public static void MapMovieWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var movies = api.MapGroup("/movies").WithTags("Movies");

        movies.MapPost("", AddAsync)
            .WithSummary("Add a movie by code as wanted, looking up its metadata (local library, then javinizer-go)")
            .WithDescription("A code the library already tracks, matched as in /movies/status, is a 409 whose movieId and matchedCode name the movie. A movie added without metadata is still added.")
            .Produces<MovieDetail>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        movies.MapPost("/bulk", BulkEditAsync)
            .WithSummary("Apply one status, favorite and tag edit to up to 500 movies, with a result per movie")
            .Produces<MovieBulkEditResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPut("/{id:int}/status", SetStatusAsync)
            .WithSummary("Set the movie's status: Got or Missing")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapPut("/{id:int}/favorite", SetFavoriteAsync)
            .WithSummary("Set whether the movie is a favorite")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapPut("/{id:int}/broken-bframes", SetBrokenBFramesAsync)
            .WithSummary("Flag or unflag the movie's video as having broken B-frames")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPatch("/{id:int}/metadata", PatchMetadataAsync)
            .WithSummary("Change some of the movie's metadata: only the fields sent change, null clears one")
            .WithDescription("Saves to Javbuddy and re-checks the .nfo drift; an existing .nfo isn't rewritten (see /nfo/sync). A movie folder with no .nfo gets one, as when saving in the app.")
            .Accepts<MovieMetadataPatch>("application/json")
            .Produces<MovieMetadataPatchResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPatch("/{id:int}/files/{fileId:int}", PatchFileAsync)
            .WithSummary("Make a version primary, or set its VR format or content type; returns the movie's versions")
            .Accepts<MovieFilePatch>("application/json")
            .Produces<IReadOnlyList<MovieVersion>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        MapReview(movies, "snooze", "Leave the movie out of the Cleanup queue for 90 days", (cleanup, id, ct) => cleanup.SnoozeAsync(id, ct));
        MapReview(movies, "blacklist", "Leave the movie out of the Cleanup queue for good", (cleanup, id, ct) => cleanup.BlacklistAsync(id, ct));
        MapReview(movies, "unblacklist", "Put a blacklisted movie back in the Cleanup queue", (cleanup, id, ct) => cleanup.UnblacklistAsync(id, ct));
        MapReview(movies, "reviewed", "Stamp the movie as reviewed now, as Review mode's Next does", (cleanup, id, ct) => cleanup.StampReviewedAsync(id, ct));

        movies.MapPost("/{id:int}/actors", AddActorAsync)
            .WithSummary("Add a tracked actor to the movie's cast")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/actors/{actorId:int}", RemoveActorAsync)
            .WithSummary("Take a tracked actor out of the movie's cast")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/cast", RemoveCastNameAsync)
            .WithSummary("Take a name that matches no tracked actor out of the movie's cast")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/tags", AddTagAsync)
            .WithSummary("Give the movie a tag")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/tags/{tagId:int}", RemoveTagAsync)
            .WithSummary("Take a tag off the movie; with includeClips, off its scenes, highlights and apexes too")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/rescan", RescanAsync)
            .WithSummary("Rescan the movie now: its files and .nfo, javinizer-go metadata, actor links and Jellyfin link")
            .Produces<MovieRescan>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/metadata/javinizer/fetch", FetchJavinizerAsync)
            .WithSummary("Scrape the movie with javinizer-go and compare it field by field. Changes nothing")
            .WithDescription("The scrape is held for 30 minutes under fetchId, for /metadata/javinizer/apply on this movie.")
            .Produces<JavinizerFetch>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        movies.MapPost("/{id:int}/metadata/javinizer/apply", ApplyJavinizerAsync)
            .WithSummary("Apply chosen fields from a javinizer-go fetch to the movie")
            .WithDescription("A fetchId that's unknown, older than 30 minutes or another movie's is a 410: fetch again.")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/nfo/sync", SyncNfoAsync)
            .WithSummary("Write Javbuddy's metadata into the movie's existing .nfo")
            .WithDescription("The replaced .nfo is kept in its history. Writes nothing when the movie has no .nfo or it's read-only.")
            .Produces<NfoSyncResult>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/nfo/push", PushNfoAsync)
            .WithTags("Movies")
            .WithSummary("Write Javbuddy's metadata into the .nfo of many drifting movies, in the background")
            .WithDescription("Answers 202 once the push is queued; a push already running is a 409. It reports in the app's activity list.")
            .Produces<NfoPushAccepted>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static void MapReview(RouteGroupBuilder movies, string action, string summary, Func<IMovieCleanupService, int, CancellationToken, Task<OperationResult>> apply) =>
        movies.MapPost($"/{{id:int}}/review/{action}", async (int id, IMovieDetailQueryService details, IMovieCleanupService cleanup, CancellationToken ct) =>
            await details.GetByIdAsync(id, ct) is null ? MovieApiEndpoints.MovieNotFound(id)
            : await apply(cleanup, id, ct) is { Success: false } failed ? Failed(failed.ErrorMessage)
            : TypedResults.NoContent())
            .WithSummary(summary)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    /// <summary>422: the service refused, with its reason and no server path.</summary>
    internal static IResult Failed(string? error) =>
        TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, detail: ApiMappers.RedactPaths(error) ?? "The change couldn't be made.");

    internal static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static async Task<IResult> DetailAsync(HttpContext http, int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? TypedResults.Ok(await MovieApiEndpoints.ToDetailAsync(http, movie, null, details, ct))
            : MovieApiEndpoints.MovieNotFound(id);

    public static async Task<IResult> AddAsync(HttpContext http, MovieAddRequest? request, IMovieAddService adds, IMovieDetailQueryService details, CancellationToken ct)
    {
        var code = request?.Code?.Trim();
        if (string.IsNullOrEmpty(code))
        {
            return Invalid("code", "code is required.");
        }
        if (code.Length > MaxCodeLength)
        {
            return Invalid("code", $"code can be at most {MaxCodeLength} characters.");
        }
        if (!code.Any(char.IsLetterOrDigit))
        {
            return Invalid("code", $"\"{code}\" isn't a release code.");
        }

        var outcome = await adds.AddIfNotTrackedAsync(code, ct);
        if (outcome.Existing is { } existing)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: $"The library already has {existing.Code}.",
                extensions: new Dictionary<string, object?> { ["movieId"] = existing.Id, ["matchedCode"] = existing.Code });
        }

        var id = outcome.Added!.Movie.Id;
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var location = $"{MovieApiEndpoints.PathBase(http)}{ApiEndpoints.Root}/movies/{id}";
        return TypedResults.Created(location, await MovieApiEndpoints.ToDetailAsync(http, movie, null, details, ct));
    }

    public static async Task<IResult> BulkEditAsync(MovieBulkEditRequest? request, IMovieBulkEditService bulk, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request?.MovieIds is not { Count: > 0 } ids || ids.Count > MaxBulkMovies)
        {
            errors["movieIds"] = [$"movieIds must hold between 1 and {MaxBulkMovies} ids."];
        }
        if (request?.Status is { } status && !Enum.IsDefined(status))
        {
            errors["status"] = ["status must be Got or Missing."];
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
            return TypedResults.ValidationProblem(errors);
        }

        var outcome = await bulk.ApplyAsync(
            request!.MovieIds!,
            new MovieBulkEdit(request.Status, request.IsFavorite, request.AddTagIds, request.RemoveTagIds),
            ct);
        return outcome.ErrorMessage is { } error ? Failed(error) : TypedResults.Ok(ApiMappers.ToMovieBulkEditResponse(outcome));
    }

    public static async Task<IResult> SetStatusAsync(HttpContext http, int id, MovieStatusRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (request?.Status is not { } status || !Enum.IsDefined(status))
        {
            return Invalid("status", "status must be Got or Missing.");
        }
        return await movies.SetStatusAsync(id, status, ct)
            ? await DetailAsync(http, id, details, ct)
            : MovieApiEndpoints.MovieNotFound(id);
    }

    public static async Task<IResult> SetFavoriteAsync(HttpContext http, int id, MovieFavoriteRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (request?.IsFavorite is not { } isFavorite)
        {
            return Invalid("isFavorite", "isFavorite must be true or false.");
        }
        return await movies.SetFavoriteAsync(id, isFavorite, ct)
            ? await DetailAsync(http, id, details, ct)
            : MovieApiEndpoints.MovieNotFound(id);
    }

    public static async Task<IResult> SetBrokenBFramesAsync(HttpContext http, int id, BrokenBFramesRequest? request, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (request?.Value is not { } value)
        {
            return Invalid("value", "value must be true or false.");
        }
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = value ? await cleanup.MarkBrokenBFrameAsync(id, ct) : await cleanup.UnmarkBrokenBFrameAsync(id, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    /// <summary>The request's JSON body, or null when it isn't JSON. A PATCH body is read here rather than bound, so
    /// a field left out and a field sent as null differ, and the route's <c>Accepts</c> stays its documented schema.</summary>
    internal static async Task<JsonElement?> ReadJsonBodyAsync(HttpContext http, CancellationToken ct)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static IResult NotJson() => Invalid("", "The body must be a JSON object.");

    public static async Task<IResult> PatchMetadataAsync(HttpContext http, int id, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } current)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        if (await ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return NotJson();
        }
        if (!ApiMappers.TryReadMetadataPatch(body, current, out var update, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await movies.UpdateMetadataAsync(id, update, ct);
        if (!result.Success)
        {
            return Failed(result.ErrorMessage);
        }
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        // A success's message is a warning: the edits are saved.
        return TypedResults.Ok(new MovieMetadataPatchResult(
            await MovieApiEndpoints.ToDetailAsync(http, movie, null, details, ct),
            ApiMappers.RedactPaths(result.ErrorMessage)));
    }

    public static async Task<IResult> PatchFileAsync(HttpContext http, int id, int fileId, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        if (movie.MovieFiles.All(f => f.Id != fileId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"Movie {id} has no version with the id {fileId}.");
        }
        if (await ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return NotJson();
        }
        if (!ApiMappers.TryReadFilePatch(body, out var edit, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        // In the metadata editor's order: content type, then VR format; then primary, which syncs the movie from it.
        if (edit.ContentType is { } contentType && await movies.SetFileContentTypeAsync(id, fileId, contentType, ct) is { Success: false } typeFailed)
        {
            return Failed(typeFailed.ErrorMessage);
        }
        if ((edit.SetVrType || edit.DetectVr) && await movies.SetVrTypeAsync(id, fileId, edit.VrType, edit.DetectVr, ct) is { Success: false } vrFailed)
        {
            return Failed(vrFailed.ErrorMessage);
        }
        if (edit.SetPrimary && await movies.SetPrimaryFileAsync(id, fileId, ct) is { Success: false } primaryFailed)
        {
            return Failed(primaryFailed.ErrorMessage);
        }

        return await details.GetByIdAsync(id, ct) is { } updated
            ? TypedResults.Ok(ApiMappers.ToMovieVersions(updated.MovieFiles))
            : MovieApiEndpoints.MovieNotFound(id);
    }

    public static async Task<IResult> AddActorAsync(HttpContext http, int id, MovieActorRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (request?.ActorId is not { } actorId)
        {
            return Invalid("actorId", "actorId is required.");
        }
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = await movies.AddActorToMovieAsync(id, actorId, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    public static async Task<IResult> RemoveActorAsync(HttpContext http, int id, int actorId, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = await movies.RemoveActorFromMovieAsync(id, actorId, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    /// <param name="name">The cast name to remove, as /movies/{id}/cast lists it.</param>
    public static async Task<IResult> RemoveCastNameAsync(HttpContext http, int id, string? name, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Invalid("name", "name is required.");
        }
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = await movies.RemoveActorFromMovieAsync(id, name.Trim(), ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    public static async Task<IResult> AddTagAsync(HttpContext http, int id, MovieTagRequest? request, ITagService tags, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (request?.TagId is not { } tagId)
        {
            return Invalid("tagId", "tagId is required.");
        }
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = await tags.AddTagToMovieAsync(id, tagId, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    /// <param name="includeClips">Also take it off the movie's scenes, highlights and apexes, so a tag the movie only
    /// has through them goes too (default false).</param>
    public static async Task<IResult> RemoveTagAsync(HttpContext http, int id, int tagId, bool? includeClips, ITagService tags, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = includeClips == true
            ? await tags.RemoveTagFromMovieAndClipsAsync(id, tagId, ct)
            : await tags.RemoveTagFromMovieAsync(id, tagId, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    public static async Task<IResult> RescanAsync(int id, IMovieRescanService rescan, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var result = await rescan.RescanAsync(id, ct);
        return result.Success ? TypedResults.Ok(ApiMappers.ToMovieRescan(id, result)) : Failed(result.Message);
    }

    public static async Task<IResult> FetchJavinizerAsync(int id, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }

        var fetched = await movies.FetchJavinizerMetadataAsync(id, ct);
        if (fetched.NotConfigured)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: "javinizer-go isn't configured.");
        }
        if (!fetched.Success || fetched.Scraped is not { } scraped)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status502BadGateway,
                detail: ApiMappers.RedactPaths(fetched.ErrorMessage) ?? "javinizer-go returned no metadata.");
        }

        var handoff = handoffs.Add(id, fetched);
        return TypedResults.Ok(ApiMappers.ToJavinizerFetch(handoff, MovieMetadataFetchDiff.Build(movie, scraped, fetched.Actresses)));
    }

    public static async Task<IResult> ApplyJavinizerAsync(HttpContext http, int id, JavinizerApplyRequest? request, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request?.FetchId))
        {
            errors["fetchId"] = ["fetchId is required: the one /metadata/javinizer/fetch returned."];
        }
        if (request?.Fields is not { Count: > 0 } fields || fields.Any(f => !Enum.IsDefined(f)))
        {
            errors["fields"] = ["fields must name at least one of title, originalTitle, releaseDate, studio, label, series, director, runtime, description, cast, genres, cover."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        if (handoffs.Find<MovieMetadataFetchResult>(request!.FetchId, id) is not { Scraped: { } scraped })
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status410Gone,
                detail: "That fetchId is unknown, expired (a fetch is kept for 30 minutes) or another movie's. Fetch again.");
        }

        var options = MovieMetadataFetchDiff.ToImportOptions(request.Fields!.Select(ApiMappers.ToMovieMetadataField));
        var result = await movies.ApplyJavinizerMetadataAsync(id, scraped, options, ct);
        return result.Success ? await DetailAsync(http, id, details, ct) : Failed(result.ErrorMessage);
    }

    public static async Task<IResult> SyncNfoAsync(int id, INfoSyncService nfo, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var written = await nfo.SyncMovieMetadataToNfoAsync(id, ct);
        return await details.GetByIdAsync(id, ct) is { } movie
            ? TypedResults.Ok(new NfoSyncResult(id, written, movie.NfoDriftKind))
            : MovieApiEndpoints.MovieNotFound(id);
    }

    public static async Task<IResult> PushNfoAsync(NfoPushRequest? request, IMovieGridQueryService grid, NfoDriftPushLauncher launcher, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request is null || (request.MovieIds is null) == (request.Filter is null))
        {
            errors[""] = ["Send either movieIds or filter, not both."];
        }
        else if (request.MovieIds is { } ids && (ids.Count == 0 || ids.Count > MaxBulkMovies))
        {
            errors["movieIds"] = [$"movieIds must hold between 1 and {MaxBulkMovies} ids; use filter for more."];
        }
        MovieApiEndpoints.ValidateFilter(request?.Filter, errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // As the Movies page's push: Javbuddy-changed drift, plus outside edits when asked. Explicit ids are checked
        // against the same directions by the push itself.
        NfoDriftKind[] kinds = request!.IncludeExternal
            ? [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit, NfoDriftKind.BothChanged]
            : [NfoDriftKind.JavbuddyChanged];
        IReadOnlyList<int> movieIds = request.MovieIds is { } given
            ? [.. given.Distinct()]
            : await grid.GetNfoDriftMovieIdsAsync(ApiMappers.ToGridFilter(request.Filter), kinds, ct);

        if (launcher.TryQueue(movieIds, request.IncludeExternal) is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: "A write to .nfo files is already running.");
        }
        return TypedResults.Accepted((string?)null, new NfoPushAccepted(movieIds.Count, request.IncludeExternal));
    }
}
