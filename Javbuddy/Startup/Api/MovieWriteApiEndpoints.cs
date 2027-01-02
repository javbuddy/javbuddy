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
    public static void MapMovieWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var movies = api.MapGroup("/movies").WithTags("Movies");

        movies.MapPost("", AddAsync)
            .WithSummary("Add a movie by code, looking up its metadata (local library, then javinizer-go)")
            .WithDescription("The movie is added as wanted, or as got when its library folder already has a video of it. A code the library already tracks, matched as in /movies/status, is a 409 whose movieId and matchedCode name the movie. If another request is just adding that movie, the 409 comes once its lookup has ended, or after 30 seconds with a warning that it is still running. The movie gets the code in its standard form (hrbp511 becomes HRBP-511), so read it from the answer. Other text that isn't a release code is a 400. A movie added without metadata is still added; metadataFound, metadataSource and metadataError say what was found. A movie that had been deleted from the library is added too: deletedAt then says when that was, and its entry leaves GET /history/deleted.")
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
            .WithDescription("As Delete on the movie's page: the movie leaves the library and is listed in /history/deleted. The downloads grabbed for it leave /queue and /history too, running ones included and also for the other movies of a pack; their torrents stay in qBittorrent, but Javbuddy no longer tracks, sorts or deletes them, and a sort already running may still move its files into the library. deleteFiles (default false) first deletes the movie's whole folder from disk, the files /movies/{id}/delete-preview lists, and only a folder directly inside a configured library root. This one call is enough: there is no confirmation step, so read the preview first if you are unsure. The preview leaves out symbolic links in the folder; of those only the link is removed, never what it points at. A folder that can't be deleted, or a library that isn't available, is a 422 and the movie is kept. No folder found isn't an error.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPut("/{id:int}/status", SetStatusAsync)
            .WithSummary("Set the movie's status: wanted or got")
            .WithDescription("A library rescan goes by the files: it can set a movie without files back to wanted, and sets one with files back to got. POST /movies/bulk returns a warning when it would. A 409 means the movie kept being changed elsewhere: read it again, then retry.")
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

        movies.MapPatch("/{id:int}/metadata", PatchMetadataAsync)
            .WithSummary("Change some of the movie's metadata: only the fields sent change, null clears one")
            .WithDescription("Saves to Javbuddy and re-checks the .nfo drift; an existing .nfo isn't rewritten (see /nfo/sync), unless automatic .nfo drift resolution is set to Always. A movie folder with no .nfo gets one, as when saving in the app. A new text over its limit is a 400, and so is one with a control character or, in any field but the description, a line break. The text the movie already has is always fine. A 409 means a field sent was changed elsewhere while this was saved: read the movie again, then retry.")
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
            .Produces<ItemList<MovieVersion>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        MapReview(movies, "snooze", "Leave the movie out of the Cleanup queue for 90 days");
        MapReview(movies, "unsnooze", "End the movie's snooze, so it can come up in the Cleanup queue again");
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
            .WithDescription("What javinizer-go finds only fills fields that are empty, and gives a movie without genres or cast those; to replace a value, use /metadata/javinizer/fetch and /metadata/javinizer/apply. A Wanted movie whose files are found takes its .nfo's metadata instead. As the web UI's Rescan does, it may crop a landscape poster.jpg in the movie's library folder into portrait, in place. It deletes no file, and writes the .nfo only if the setting Resolve .nfo drift automatically allows it. It removes the movie's Jellyfin link when that opens another movie or an item Jellyfin no longer has.")
            .Produces<MovieRescan>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        movies.MapPost("/{id:int}/metadata/javinizer/fetch", FetchJavinizerAsync)
            .WithSummary("Scrape the movie with javinizer-go and compare it field by field. Changes nothing")
            .WithDescription("The scrape is held for 30 minutes under fetchId, for /metadata/javinizer/apply on this movie. 404 means no movie has the id; a release javinizer-go doesn't know is a 422, and a javinizer-go that can't be reached or fails is a 502.")
            .Produces<JavinizerFetch>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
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
            .WithDescription("Answers what GET /movies/{id}/nfo does, and also records the drift (as a metadata edit does), so nfoDrift and the Movies page's .nfo drift filter see it. Doesn't write the .nfo, unless automatic .nfo drift resolution is set to Always and only Javbuddy's side changed.")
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
            .WithDescription("Answers 202 once the push is queued, with Location pointing at the push to poll; a push already running is a 409. filter takes what /movies/query takes, release dates (releasedFrom, releasedTo) included. An actor or actor tag id in it that nothing has, a range out of bounds, or a release date that isn't a date or is blank, is a 400, as there. An id in movieIds that no movie has is skipped, though movieCount includes it.")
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
            ApiMovieWriteOperations.ReviewAsync(id, action, cleanup, details, ct).ToResultAsync(TypedResults.Ok))
            .WithSummary(summary)
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    internal static IResult Invalid(string field, string message) => ApiError.Invalid(field, message).ToProblem();

    public static async Task<IResult> AddAsync(MovieAddRequest? request, IMovieAddService adds, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct)
    {
        var outcome = await ApiMovieWriteOperations.AddAsync(request?.Code, adds, matcher, ct);
        return outcome.IsSuccess
            ? await CreatedAsync(outcome.Value, details, ct)
            : outcome.Error.ToProblem();
    }

    /// <summary>201 with the movie just added, or 409 naming the movie the library already had.</summary>
    internal static async Task<IResult> CreatedAsync(MovieAddOutcome outcome, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (outcome.Existing is { } existing)
        {
            return ApiMovieWriteOperations.AlreadyTracked(existing, outcome.Warning).ToProblem();
        }
        var id = outcome.Added!.Movie.Id;
        var location = $"{ApiEndpoints.Root}/movies/{id}";
        var metadata = ApiMappers.ToAddedMetadata(outcome.Added);
        return await ApiMovieOperations.GetDetailAsync(id, details, ct)
            .ToResultAsync(movie => TypedResults.Created(
                location,
                movie with { MetadataFound = metadata.Found, MetadataSource = metadata.Source, MetadataError = metadata.Error, DeletedAt = ApiMappers.Utc(outcome.Added.DeletedAt) }));
    }

    public static Task<IResult> BulkEditAsync(MovieBulkEditRequest? request, IMovieBulkEditService bulk, ITagService tags, CancellationToken ct) =>
        ApiMovieWriteOperations.BulkEditAsync(request, ApiMovieWriteOperations.MaxBulkMovies, bulk, tags, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="deleteFiles">Also delete the movie's library folder from disk (default false).</param>
    public static Task<IResult> DeleteAsync(int id, [ApiDefault(ApiMovieWriteOperations.DeleteFilesByDefault)] bool? deleteFiles, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.DeleteAsync(id, deleteFiles ?? ApiMovieWriteOperations.DeleteFilesByDefault, movies, details, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> SetStatusAsync(int id, MovieStatusRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetStatusAsync(id, request?.Status, movies, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SetFavoriteAsync(int id, FlagRequest? request, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetFavoriteAsync(id, request?.Value, movies, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SetBlacklistedAsync(int id, FlagRequest? request, IMovieCleanupService cleanup, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SetBlacklistedAsync(id, request?.Value, cleanup, details, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> PatchMetadataAsync(HttpContext http, int id, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } current)
        {
            return ApiError.MovieNotFound(id).ToProblem();
        }
        return await ApiPatchBody.ApplyAsync(
            http,
            body => ApiMovieWriteOperations.PatchMetadataAsync(current, body, createMissingNfo: true, movies, details, ct).ToResultAsync(TypedResults.Ok),
            ct);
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
        return await ApiPatchBody.ApplyAsync(
            http,
            body => ApiMovieWriteOperations.PatchFileAsync(id, fileId, body, movies, details, ct).ToResultAsync(TypedResults.Ok),
            ct);
    }

    public static Task<IResult> AddActorAsync(int id, MovieActorRequest? request, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        request?.ActorId is not { } actorId
            ? Task.FromResult(Invalid("actorId", "actorId is required."))
            : ApiMovieWriteOperations.AddActorAsync(id, actorId, movies, actors, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RemoveActorAsync(int id, int actorId, IMovieService movies, IActorService actors, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RemoveActorAsync(id, actorId, movies, actors, details, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="name">The cast name to remove, as /movies/{id}/cast lists it.</param>
    public static Task<IResult> RemoveCastNameAsync(int id, [ApiNotNull] string? name, IMovieService movies, IMovieDetailQueryService details, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(name)
            ? Task.FromResult(Invalid("name", "name is required."))
            : ApiMovieWriteOperations.RemoveCastNameAsync(id, name.Trim(), movies, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> AddTagAsync(int id, MovieTagRequest? request, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        request?.TagId is not { } tagId
            ? Task.FromResult(Invalid("tagId", "tagId is required."))
            : ApiMovieWriteOperations.AddTagAsync(id, tagId, tags, details, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="includeClips">Also take it off the movie's scenes, highlights and apexes, so a tag the movie only
    /// has through them goes too (default false).</param>
    public static Task<IResult> RemoveTagAsync(int id, int tagId, [ApiDefault(ApiMovieWriteOperations.IncludeClipsByDefault)] bool? includeClips, ITagService tags, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RemoveTagAsync(id, tagId, includeClips ?? ApiMovieWriteOperations.IncludeClipsByDefault, tags, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RescanAsync(int id, IMovieRescanService rescan, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.RescanAsync(id, rescan, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> FetchJavinizerAsync(int id, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiMovieWriteOperations.FetchJavinizerAsync(id, movies, details, handoffs, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> ApplyJavinizerAsync(int id, JavinizerApplyRequest? request, IMovieService movies, IMovieDetailQueryService details, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiMovieWriteOperations.ApplyJavinizerAsync(id, request?.FetchId, request?.Fields, movies, details, handoffs, ct)
            .ToResultAsync(applied => TypedResults.Ok(applied.Movie));

    public static Task<IResult> CheckNfoAsync(int id, INfoSyncService nfo, CancellationToken ct) =>
        ApiMovieOperations.GetNfoStatusAsync(id, record: true, nfo, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> SyncNfoAsync(int id, INfoSyncService nfo, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieWriteOperations.SyncNfoAsync(id, nfo, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> PushNfoAsync([ApiNotNull] NfoPushRequest? request, IMovieGridQueryService grid, IActorService actors, ITagService tags, NfoDriftPushLauncher launcher, CancellationToken ct) =>
        ApiMovieWriteOperations.PushNfoAsync(request, ApiMovieWriteOperations.MaxBulkMovies, grid, actors, tags, launcher, ct)
            .ToResultAsync(job => TypedResults.Accepted($"{ApiEndpoints.Root}/nfo/push/{job.Id}", job));

    /// <param name="id">The id POST /nfo/push answered.</param>
    public static IResult GetNfoPush(string id, NfoDriftPushLauncher launcher) =>
        ApiMovieWriteOperations.GetNfoPush(id, launcher).ToResult(TypedResults.Ok);
}
