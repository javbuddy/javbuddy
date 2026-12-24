using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/movies</c> writes: add, status and favorite, bulk edit, metadata and version edits, review
/// flags, cast and tags, rescan, Javinizer refresh, .nfo writes, and deleting a movie (with its library folder only
/// when asked). Each acts through the same service the page uses. An unknown movie (or version) in the path is a 404;
/// a service that refuses is a 422 with its reason (any server path in it replaced), or a 409 when the movie was
/// changed elsewhere since it was read. Setters are idempotent, and a
/// movie write answers with the movie as it is afterwards, except a delete, which answers 204.</summary>
public static class MovieWriteApiEndpoints
{
    public const int MaxBulkMovies = 500;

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
            .WithDescription("A tag id that names no tag is a 404 for the whole request, and no movie changes.")
            .Produces<MovieBulkEditResponse>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}", DeleteAsync)
            .WithSummary("Remove the movie from the library; with deleteFiles=true, also delete its library folder")
            .WithDescription("As Delete on the movie's page: the movie leaves the library and is listed in /history/deleted. deleteFiles (default false) first deletes the movie's whole folder from disk, the files /movies/{id}/delete-preview lists, and only a folder directly inside a configured library root. A folder that can't be deleted, or a library that isn't available, is a 422 and the movie is kept. No folder found isn't an error.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPut("/{id:int}/status", SetStatusAsync)
            .WithSummary("Set the movie's status: wanted or got")
            .WithDescription("A 409 means the movie kept being changed elsewhere: read it again, then retry.")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        movies.MapPut("/{id:int}/favorite", SetFavoriteAsync)
            .WithSummary("Set whether the movie is a favorite")
            .WithDescription("Favoriting a favorite keeps the time it was first favorited. A 409 means the movie kept being changed elsewhere: read it again, then retry.")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        movies.MapPut("/{id:int}/broken-bframes", SetBrokenBFramesAsync)
            .WithSummary("Flag or unflag the movie's video as having broken B-frames")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPatch("/{id:int}/metadata", PatchMetadataAsync)
            .WithSummary("Change some of the movie's metadata: only the fields sent change, null clears one")
            .WithDescription("Saves to Javbuddy and re-checks the .nfo drift; an existing .nfo isn't rewritten (see /nfo/sync). A movie folder with no .nfo gets one, as when saving in the app. A 409 means a field sent was changed elsewhere while this was saved: read the movie again, then retry.")
            .Accepts<MovieMetadataPatch>("application/json")
            .Produces<MovieMetadataPatchResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPatch("/{id:int}/files/{fileId:int}", PatchFileAsync)
            .WithSummary("Make a version primary, or set its VR format or content type; returns the movie's versions")
            .WithDescription($"vrType is null for flat video, or one of {string.Join(", ", VrFormat.All)}, spelled exactly so. Everything sent is saved together: a 409 or 422 means nothing was saved. After a 409 (the movie kept being changed elsewhere), read the movie again, then retry.")
            .Accepts<MovieFilePatch>("application/json")
            .Produces<IReadOnlyList<MovieVersion>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        MapReview(movies, "snooze", "Leave the movie out of the Cleanup queue for 90 days");
        MapReview(movies, "reviewed", "Stamp the movie as reviewed now, as Review mode's Next does");

        movies.MapPut("/{id:int}/review/blacklisted", SetBlacklistedAsync)
            .WithSummary("Set whether the movie is left out of the Cleanup queue for good (blacklisted)")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/actors", AddActorAsync)
            .WithSummary("Add a tracked actor to the movie's cast")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/actors/{actorId:int}", RemoveActorAsync)
            .WithSummary("Take a tracked actor out of the movie's cast")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/cast", RemoveCastNameAsync)
            .WithSummary("Take a name that matches no tracked actor out of the movie's cast")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/tags", AddTagAsync)
            .WithSummary("Give the movie a tag")
            .Produces<MovieDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapDelete("/{id:int}/tags/{tagId:int}", RemoveTagAsync)
            .WithSummary("Take a tag off the movie; with includeClips, off its scenes, highlights and apexes too")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/rescan", RescanAsync)
            .WithSummary("Rescan the movie now: its files and .nfo, javinizer-go metadata, actor links and Jellyfin link")
            .WithDescription("As the web UI's Rescan does, it may crop a landscape poster.jpg in the movie's library folder into portrait, in place. It writes no .nfo and deletes no file. It removes the movie's Jellyfin link when that opens another movie or an item Jellyfin no longer has.")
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
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/nfo/check", CheckNfoAsync)
            .WithSummary("Check the movie's .nfo against Javbuddy's metadata and record the drift on the movie")
            .WithDescription("Answers what GET /movies/{id}/nfo does, and also records the drift (as a metadata edit does), so nfoDrift and the Movies page's .nfo drift filter see it. Never writes the .nfo.")
            .Produces<NfoStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapPost("/{id:int}/nfo/sync", SyncNfoAsync)
            .WithSummary("Write Javbuddy's metadata into the movie's existing .nfo")
            .WithDescription("The replaced .nfo is kept in its history. Writes nothing when the movie has no .nfo, or it's read-only or can't be read (nfoDrift is then unreadable).")
            .Produces<NfoSyncResult>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/nfo/push", PushNfoAsync)
            .WithTags("Movies")
            .WithSummary("Write Javbuddy's metadata into the .nfo of many drifting movies, in the background")
            .WithDescription("Answers 202 once the push is queued, with Location pointing at the push to poll; a push already running is a 409. An actor or actor tag id in filter that nothing has is a 400, as in /movies/query. An id in movieIds that no movie has is skipped, though movieCount includes it.")
            .Produces<NfoPushJob>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("/nfo/push/{id}", GetNfoPush)
            .WithTags("Movies")
            .WithSummary("How a POST /nfo/push is doing: running, succeeded with its counts, or failed")
            .WithDescription($"The last {NfoDriftPushLauncher.KeptJobs} pushes are kept, until Javbuddy restarts; an older or unknown id is a 404.")
            .Produces<NfoPushJob>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static void MapReview(RouteGroupBuilder movies, string action, string summary) =>
        movies.MapPost($"/{{id:int}}/review/{action}", (int id, IMovieDetailQueryService details, IMovieCleanupService cleanup, CancellationToken ct) =>
            ApiMovieWriteOperations.ReviewAsync(id, action, cleanup, details, ct).ToResultAsync(_ => TypedResults.NoContent()))
            .WithSummary(summary)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    internal static IResult Invalid(string field, string message) => ApiError.Invalid(field, message).ToProblem();

    public static async Task<IResult> AddAsync(HttpContext http, MovieAddRequest? request, IMovieAddService adds, IMovieDetailQueryService details, CancellationToken ct)
    {
        var outcome = await ApiMovieWriteOperations.AddAsync(request?.Code, adds, ct);
        return outcome.IsSuccess
            ? await CreatedAsync(http, outcome.Value, details, ct)
            : outcome.Error.ToProblem();
    }

    /// <summary>201 with the movie just added, or 409 naming the movie the library already had.</summary>
    internal static async Task<IResult> CreatedAsync(HttpContext http, MovieAddOutcome outcome, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (outcome.Existing is { } existing)
        {
            return ApiMovieWriteOperations.AlreadyTracked(existing).ToProblem();
        }
        var id = outcome.Added!.Movie.Id;
        var location = $"{http.ApiPathBase()}{ApiEndpoints.Root}/movies/{id}";
        return await ApiMovieOperations.GetDetailAsync(id, details, http.ApiPathBase(), ct)
            .ToResultAsync(movie => TypedResults.Created(location, movie));
    }

    public static Task<IResult> BulkEditAsync(MovieBulkEditRequest? request, IMovieBulkEditService bulk, ITagService tags, CancellationToken ct) =>
        ApiMovieWriteOperations.BulkEditAsync(request, MaxBulkMovies, bulk, tags, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="deleteFiles">Also delete the movie's library folder from disk (default false).</param>
    public static Task<IResult> DeleteAsync(int id, bool? deleteFiles, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.DeleteAsync(id, deleteFiles == true, movies, details, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> SetStatusAsync(HttpContext http, int id, MovieStatusRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetStatusAsync(id, request?.Status, movies, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SetFavoriteAsync(HttpContext http, int id, FlagRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetFavoriteAsync(id, request?.Value, movies, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SetBrokenBFramesAsync(HttpContext http, int id, FlagRequest? request, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetBrokenBFramesAsync(id, request?.Value, cleanup, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SetBlacklistedAsync(HttpContext http, int id, FlagRequest? request, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetBlacklistedAsync(id, request?.Value, cleanup, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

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
            return ApiError.MovieNotFound(id).ToProblem();
        }
        if (await ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return NotJson();
        }
        return await ApiMovieWriteOperations.PatchMetadataAsync(current, body, createMissingNfo: true, movies, details, http.ApiPathBase(), ct)
            .ToResultAsync(TypedResults.Ok);
    }

    public static async Task<IResult> PatchFileAsync(HttpContext http, int id, int fileId, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetFilesAsync(id, ct) is not { } files)
        {
            return ApiError.MovieNotFound(id).ToProblem();
        }
        if (ApiMovieWriteOperations.VersionNotFound(id, files, fileId) is { } versionNotFound)
        {
            return versionNotFound.ToProblem();
        }
        if (await ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return NotJson();
        }
        return await ApiMovieWriteOperations.PatchFileAsync(id, fileId, body, movies, details, ct).ToResultAsync(TypedResults.Ok);
    }

    public static Task<IResult> AddActorAsync(HttpContext http, int id, MovieActorRequest? request, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        request?.ActorId is not { } actorId
            ? Task.FromResult(Invalid("actorId", "actorId is required."))
            : ApiMovieWriteOperations.AddActorAsync(id, actorId, movies, actors, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RemoveActorAsync(HttpContext http, int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RemoveActorAsync(id, actorId, movies, actors, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="name">The cast name to remove, as /movies/{id}/cast lists it.</param>
    public static Task<IResult> RemoveCastNameAsync(HttpContext http, int id, [ApiNotNull] string? name, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(name)
            ? Task.FromResult(Invalid("name", "name is required."))
            : ApiMovieWriteOperations.RemoveCastNameAsync(id, name.Trim(), movies, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> AddTagAsync(HttpContext http, int id, MovieTagRequest? request, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        request?.TagId is not { } tagId
            ? Task.FromResult(Invalid("tagId", "tagId is required."))
            : ApiMovieWriteOperations.AddTagAsync(id, tagId, tags, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="includeClips">Also take it off the movie's scenes, highlights and apexes, so a tag the movie only
    /// has through them goes too (default false).</param>
    public static Task<IResult> RemoveTagAsync(HttpContext http, int id, int tagId, bool? includeClips, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RemoveTagAsync(id, tagId, includeClips == true, tags, details, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RescanAsync(int id, IMovieRescanService rescan, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RescanAsync(id, rescan, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> FetchJavinizerAsync(int id, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiMovieWriteOperations.FetchJavinizerAsync(id, movies, details, handoffs, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> ApplyJavinizerAsync(HttpContext http, int id, JavinizerApplyRequest? request, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiMovieWriteOperations.ApplyJavinizerAsync(id, request?.FetchId, request?.Fields, movies, details, handoffs, http.ApiPathBase(), ct)
            .ToResultAsync(TypedResults.Ok);

    public static Task<IResult> CheckNfoAsync(int id, INfoSyncService nfo, CancellationToken ct) =>
        ApiMovieOperations.GetNfoStatusAsync(id, record: true, nfo, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SyncNfoAsync(int id, INfoSyncService nfo, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SyncNfoAsync(id, nfo, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> PushNfoAsync(HttpContext http, [ApiNotNull] NfoPushRequest? request, IMovieGridQueryService grid, IActorService actors, ITagService tags, NfoDriftPushLauncher launcher, CancellationToken ct) =>
        ApiMovieWriteOperations.PushNfoAsync(request, MaxBulkMovies, grid, actors, tags, launcher, ct)
            .ToResultAsync(job => TypedResults.Accepted($"{http.ApiPathBase()}{ApiEndpoints.Root}/nfo/push/{job.Id}", job));

    /// <param name="id">The id POST /nfo/push answered.</param>
    public static IResult GetNfoPush(string id, NfoDriftPushLauncher launcher) =>
        ApiMovieWriteOperations.GetNfoPush(id, launcher).ToResult(TypedResults.Ok);
}
