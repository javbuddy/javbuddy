using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/movies/{id}/clips</c> and <c>/api/v1/clips</c>: scenes, highlights and apexes, read-only. A
/// clip's tags and actors are resolved the way the clip editor and the Scenes wall resolve them (own, inherited from
/// the clips around it, rolled up from those inside).</summary>
public static class ClipApiEndpoints
{
    public static void MapClipApiEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/movies/{id:int}/clips", GetMovieClipsAsync)
            .WithTags("Clips")
            .WithSummary("The movie's scenes, highlights and apexes, with their ranges, tags, actors and media")
            .Produces<MovieClipList>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        var clips = api.MapGroup("/clips").WithTags("Clips");

        clips.MapGet("", ListAsync)
            .WithSummary("Clips of one kind across the library (the Scenes wall), one page at a time")
            .WithDescription("Scenes hidden from the Scenes overview are left out, as the wall leaves them out. An apex that overlaps the apexes before it and is grouped with them comes back once for the whole group.")
            .Produces<Page<ClipSummary>>()
            .ProducesValidationProblem();

        clips.MapGet("/options", GetOptionsAsync)
            .WithSummary("The tags, actor tags and actors clips of one kind use, for /clips' filters")
            .Produces<ClipOptions>()
            .ProducesValidationProblem();
    }

    private static string PathBase(HttpContext http) => http.Request.PathBase.Value ?? "";

    public static Task<IResult> GetMovieClipsAsync(HttpContext http, int id, IMovieDetailQueryService details, IMovieClipService clips, CancellationToken ct) =>
        ApiClipOperations.GetMovieClipsAsync(id, details, clips, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="kind">scene, highlight or apex (required).</param>
    /// <param name="actorId">A tracked actor among the clip's actors (its own, else inherited).</param>
    /// <param name="tagId">A tag the clip has (a parent tag also matches its subtags): a plain tag it has itself,
    /// inherits or (scenes and highlights) rolls up; an actor tag one of its actors has.</param>
    /// <param name="movieId">Only this movie's clips.</param>
    /// <param name="favorite">true for favorites only, false for the others. Leave it out for all clips.</param>
    /// <param name="sort">release (the movie's release date, newest first; the default) or added (when the movie was added, newest first). Within a movie, clips are in playback order.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListAsync(
        HttpContext http,
        string? kind,
        int? actorId,
        int? tagId,
        int? movieId,
        bool? favorite,
        string? sort,
        int? skip,
        int? take,
        ISceneWallQueryService wall,
        ITagService tags,
        CancellationToken ct) =>
        ApiClipOperations.ListAsync(new ClipListQuery(kind, actorId, tagId, movieId, favorite, sort, skip, take), wall, tags, PathBase(http), ct)
            .ToResultAsync(TypedResults.Ok);

    /// <param name="kind">scene, highlight or apex (required).</param>
    public static async Task<IResult> GetOptionsAsync(string? kind, ISceneWallQueryService wall, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (ApiClipOperations.ResolveKind(kind, errors) is not { } clipKind)
        {
            return TypedResults.ValidationProblem(errors);
        }
        var options = clipKind switch
        {
            ClipType.Highlight => await wall.GetHighlightOptionsAsync(ct),
            ClipType.Apex => await wall.GetApexOptionsAsync(ct),
            _ => await wall.GetOptionsAsync(includeHidden: false, ct),
        };
        return TypedResults.Ok(ApiMappers.ToClipOptions(options, clipKind));
    }
}
