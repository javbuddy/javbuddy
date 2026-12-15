using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/tags</c>: the library's tags (not actor tags), read-only.</summary>
public static class TagApiEndpoints
{
    /// <summary>The Tags page's sorts.</summary>
    public static readonly IReadOnlyDictionary<string, TagSortOrder> Sorts = new Dictionary<string, TagSortOrder>(StringComparer.Ordinal)
    {
        ["name"] = TagSortOrder.NameAsc,
        ["most-used"] = TagSortOrder.UsageDesc,
        ["least-used"] = TagSortOrder.UsageAsc,
        ["newest"] = TagSortOrder.DateAddedDesc,
    };

    public static void MapTagApiEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/tags").WithTags("Tags");

        tags.MapGet("", ListAsync)
            .WithSummary("Every tag, with how many movies and scenes carry it")
            .Produces<IReadOnlyList<TagItem>>()
            .ProducesValidationProblem();

        tags.MapGet("/tree", GetTreeAsync)
            .WithSummary("The tags as a tree: each top-level tag with its subtags")
            .Produces<IReadOnlyList<TagTreeItem>>();
    }

    /// <param name="q">Text in the tag's name or its parent's.</param>
    /// <param name="sort">name (A–Z, the default), most-used, least-used (by movie count) or newest.</param>
    public static async Task<IResult> ListAsync(string? q, string? sort, ITagService tags, CancellationToken ct)
    {
        var sortName = string.IsNullOrWhiteSpace(sort) ? "name" : sort.Trim().ToLowerInvariant();
        if (!Sorts.TryGetValue(sortName, out var order))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sort"] = [$"sort must be one of {string.Join(", ", Sorts.Keys)}."],
            });
        }
        var list = await tags.GetTagsAsync(string.IsNullOrWhiteSpace(q) ? null : q.Trim(), order, ct);
        return TypedResults.Ok(list.Select(ApiMappers.ToTagItem).ToList());
    }

    public static async Task<IResult> GetTreeAsync(ITagService tags, CancellationToken ct) =>
        TypedResults.Ok((await tags.GetTagTreeAsync(null, ct)).Select(ApiMappers.ToTagTreeItem).ToList());
}
