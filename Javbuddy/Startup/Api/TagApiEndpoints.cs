using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/tags</c>: the library's tags (not actor tags), read-only.</summary>
public static class TagApiEndpoints
{
    public static void MapTagApiEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/tags").WithTags("Tags");

        tags.MapGet("", ListAsync)
            .WithSummary("The tags, with how many movies and scenes carry each, one page at a time")
            .Produces<Page<TagItem>>()
            .ProducesValidationProblem();

        tags.MapGet("/{id:int}", GetByIdAsync)
            .WithSummary("One tag, with how many movies and scenes carry it")
            .Produces<TagItem>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        tags.MapGet("/tree", GetTreeAsync)
            .WithSummary("The tags as a tree: each top-level tag with its subtags")
            .Produces<ItemList<TagTreeItem>>();
    }

    /// <param name="q">Text in the tag's name or its parent's.</param>
    /// <param name="needsReview">true for the tags awaiting review only, false for the others. Leave it out for all tags.</param>
    /// <param name="sort">name (A–Z, the default), mostUsed, leastUsed (by movie count) or newest.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListAsync(string? q, bool? needsReview, [ApiValues(typeof(ApiTagOperations), nameof(ApiTagOperations.Sorts)), ApiDefault(ApiTagOperations.DefaultSort)] string? sort, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.ListAsync(q, needsReview, sort, skip, take, tags, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByIdAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.GetItemAsync(id, tags, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> GetTreeAsync(ITagService tags, CancellationToken ct) =>
        TypedResults.Ok(new ItemList<TagTreeItem>([.. (await tags.GetTagTreeAsync(null, ct)).Select(ApiMappers.ToTagTreeItem)]));
}
