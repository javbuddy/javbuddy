using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>The filters <see cref="ApiClipOperations.ListAsync"/> takes, each as the caller sent it.</summary>
public sealed record ClipListQuery(
    string? Kind,
    int? ActorId = null,
    int? TagId = null,
    int? MovieId = null,
    bool? Favorite = null,
    string? Sort = null,
    int? Skip = null,
    int? Take = null);

/// <summary>Scenes, highlights and apexes, read: the operations behind the REST clip routes and the MCP clip tools.
/// Tags and actors are resolved as the clip editor and the Scenes wall resolve them.</summary>
public static class ApiClipOperations
{
    public const string DefaultSort = "release";

    /// <summary>The Scenes wall's sorts the API offers. Random isn't one: its order depends on a per-session seed.</summary>
    public static readonly IReadOnlyDictionary<string, SceneWallSort> Sorts = new Dictionary<string, SceneWallSort>(StringComparer.Ordinal)
    {
        ["release"] = SceneWallSort.ReleaseDate,
        ["added"] = SceneWallSort.DateAdded,
    };

    public static async Task<ApiOutcome<MovieClipList>> GetMovieClipsAsync(int id, IMovieDetailQueryService details, IMovieClipService clips, string pathBase, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id);
        }
        return ApiOutcome.Ok(ApiMappers.ToMovieClipList(movie, await clips.GetClipsWithTagsAsync(id, ct), pathBase));
    }

    /// <summary>One page of the clips of one kind matching <paramref name="query"/>, as the Scenes wall lists them. An
    /// actor, tag or movie id nothing has is invalid.</summary>
    public static async Task<ApiOutcome<Page<ClipSummary>>> ListAsync(ClipListQuery query, ISceneWallQueryService wall, IMovieDetailQueryService details, IActorService actors, ITagService tags, string pathBase, CancellationToken ct)
    {
        ApiPaging.TryResolve(query.Skip, query.Take, out var skip, out var take, out var errors);
        var kind = ResolveKind(query.Kind, errors);
        var sortName = string.IsNullOrWhiteSpace(query.Sort) ? DefaultSort : query.Sort.Trim().ToLowerInvariant();
        if (!Sorts.TryGetValue(sortName, out var sort))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", Sorts.Keys)}."];
        }

        var filter = new SceneWallFilter(
            ActorIds: query.ActorId is { } actor ? [actor] : null,
            FavoritesOnly: query.Favorite == true,
            MovieIds: query.MovieId is { } movie ? [movie] : null,
            NonFavoritesOnly: query.Favorite == false);
        if (query.ActorId is { } actorId && !await actors.ExistsAsync(actorId, ct))
        {
            errors["actorId"] = [ApiMovieOperations.UnknownIds("actor", [actorId])];
        }
        if (query.MovieId is { } movieId && !await details.ExistsAsync(movieId, ct))
        {
            errors["movieId"] = [ApiMovieOperations.UnknownIds("movie", [movieId])];
        }
        if (query.TagId is { } id)
        {
            // An actor tag filters like the wall's actor-tag filter; a plain tag like its tag filter, which an apex
            // view applies to the apexes' own tags.
            if (await tags.GetByIdAsync(id, ct) is not { } tag)
            {
                errors["tagId"] = [ApiMovieOperations.UnknownIds("tag", [id])];
            }
            else if (tag.IsActorTag)
            {
                filter = filter with { ActorTagIds = [tag.Id] };
            }
            else if (kind == ClipType.Apex)
            {
                filter = filter with { ApexTagIds = [tag.Id] };
            }
            else
            {
                filter = filter with { TagIds = [tag.Id] };
            }
        }

        if (errors.Count > 0 || kind is not { } clipKind)
        {
            return ApiError.Invalid(errors);
        }

        const int randomSeed = 1;
        IReadOnlyList<ClipSummary> items;
        int total;
        switch (clipKind)
        {
            case ClipType.Highlight:
                var highlights = await wall.GetHighlightPageAsync(filter, sort, randomSeed, skip, take, ct);
                (items, total) = ([.. highlights.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], highlights.TotalCount);
                break;
            case ClipType.Apex:
                var apexes = await wall.GetApexPageAsync(filter, sort, randomSeed, skip, take, ct);
                (items, total) = ([.. apexes.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], apexes.TotalCount);
                break;
            default:
                var scenes = await wall.GetPageAsync(filter, sort, randomSeed, skip, take, ct);
                (items, total) = ([.. scenes.Cards.Select(c => ApiMappers.ToClipSummary(c, pathBase))], scenes.TotalCount);
                break;
        }
        return ApiOutcome.Ok(new Page<ClipSummary>(items, total, skip, take));
    }

    /// <summary>The filter values the clips of one kind offer.</summary>
    public static async Task<ApiOutcome<ClipOptions>> GetOptionsAsync(string? kind, ISceneWallQueryService wall, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (ResolveKind(kind, errors) is not { } clipKind)
        {
            return ApiError.Invalid(errors);
        }
        var options = clipKind switch
        {
            ClipType.Highlight => await wall.GetHighlightOptionsAsync(ct),
            ClipType.Apex => await wall.GetApexOptionsAsync(ct),
            _ => await wall.GetOptionsAsync(includeHidden: false, ct),
        };
        return ApiOutcome.Ok(ApiMappers.ToClipOptions(options, clipKind));
    }

    /// <summary>scene, highlight or apex (any case), adding an error for anything else.</summary>
    public static ClipType? ResolveKind(string? kind, Dictionary<string, string[]> errors)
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
