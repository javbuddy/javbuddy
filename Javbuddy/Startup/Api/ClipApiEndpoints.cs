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
    public const string DefaultSort = "release";

    /// <summary>The Scenes wall's sorts the API offers. Random isn't one: its order depends on a per-session seed.</summary>
    public static readonly IReadOnlyDictionary<string, SceneWallSort> Sorts = new Dictionary<string, SceneWallSort>(StringComparer.Ordinal)
    {
        ["release"] = SceneWallSort.ReleaseDate,
        ["added"] = SceneWallSort.DateAdded,
    };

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

    public static async Task<IResult> GetMovieClipsAsync(HttpContext http, int id, IMovieDetailQueryService details, IMovieClipService clips, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"No movie has the id {id}.");
        }
        return TypedResults.Ok(ApiMappers.ToMovieClipList(movie, await clips.GetClipsWithTagsAsync(id, ct), PathBase(http)));
    }

    /// <param name="kind">scene, highlight or apex (required).</param>
    /// <param name="actorId">A tracked actor among the clip's actors (its own, else inherited).</param>
    /// <param name="tagId">A tag the clip has (a parent tag also matches its subtags): a plain tag it has itself,
    /// inherits or (scenes and highlights) rolls up; an actor tag one of its actors has.</param>
    /// <param name="movieId">Only this movie's clips.</param>
    /// <param name="favorite">true for favorites only. Leave it out for all clips.</param>
    /// <param name="sort">release (the movie's release date, newest first; the default) or added (when the movie was added, newest first). Within a movie, clips are in playback order.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static async Task<IResult> ListAsync(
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
        CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        var resolvedKind = ResolveKind(kind, errors);
        if (favorite == false)
        {
            errors["favorite"] = ["Only favorite=true is supported; leave it out to include every clip."];
        }
        var sortName = string.IsNullOrWhiteSpace(sort) ? DefaultSort : sort.Trim().ToLowerInvariant();
        if (!Sorts.TryGetValue(sortName, out var resolvedSort))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", Sorts.Keys)}."];
        }

        var filter = new SceneWallFilter(
            ActorIds: actorId is { } actor ? [actor] : null,
            FavoritesOnly: favorite == true,
            MovieIds: movieId is { } movie ? [movie] : null);
        if (tagId is { } id)
        {
            // An actor tag filters like the wall's actor-tag filter; a plain tag like its tag filter, which an apex
            // view applies to the apexes' own tags.
            if (await tags.GetByIdAsync(id, ct) is not { } tag)
            {
                errors["tagId"] = [$"No tag has the id {id}."];
            }
            else if (tag.IsActorTag)
            {
                filter = filter with { ActorTagIds = [tag.Id] };
            }
            else if (resolvedKind == ClipType.Apex)
            {
                filter = filter with { ApexTagIds = [tag.Id] };
            }
            else
            {
                filter = filter with { TagIds = [tag.Id] };
            }
        }

        if (errors.Count > 0 || resolvedKind is not { } clipKind)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var pathBase = PathBase(http);
        const int randomSeed = 1;
        IReadOnlyList<ClipSummary> items;
        int total;
        switch (clipKind)
        {
            case ClipType.Highlight:
                var highlights = await wall.GetHighlightPageAsync(filter, resolvedSort, randomSeed, resolvedSkip, resolvedTake, ct);
                (items, total) = ([.. highlights.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], highlights.TotalCount);
                break;
            case ClipType.Apex:
                var apexes = await wall.GetApexPageAsync(filter, resolvedSort, randomSeed, resolvedSkip, resolvedTake, ct);
                (items, total) = ([.. apexes.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], apexes.TotalCount);
                break;
            default:
                var scenes = await wall.GetPageAsync(filter, resolvedSort, randomSeed, resolvedSkip, resolvedTake, ct);
                (items, total) = ([.. scenes.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], scenes.TotalCount);
                break;
        }
        return TypedResults.Ok(new Page<ClipSummary>(items, total, resolvedSkip, resolvedTake));
    }

    /// <param name="kind">scene, highlight or apex (required).</param>
    public static async Task<IResult> GetOptionsAsync(string? kind, ISceneWallQueryService wall, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (ResolveKind(kind, errors) is not { } clipKind)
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

    private static ClipType? ResolveKind(string? kind, Dictionary<string, string[]> errors)
    {
        ClipType? resolved = kind?.Trim().ToLowerInvariant() switch
        {
            "scene" => ClipType.Scene,
            "highlight" => ClipType.Highlight,
            "apex" => ClipType.Apex,
            _ => null,
        };
        if (resolved is null)
        {
            errors["kind"] = ["kind is required: scene, highlight or apex."];
        }
        return resolved;
    }
}
