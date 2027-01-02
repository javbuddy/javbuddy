using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/tags</c>: the library's tags (not actor tags) and the tag rules, read-only.</summary>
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

        tags.MapGet("/rules", ListRulesAsync)
            .WithSummary("The rules for tags from metadata: ignored names and replacements, one page at a time")
            .WithDescription("Metadata never adds an ignored name as a tag; POST /tags/{id}/ignore adds such a rule. For a replacement it adds the tag targetTagId instead; POST /tags/{id}/merge adds such a rule with createReplacementRule. A rule is for a whole name: matchMode exact takes it in the same case only, caseInsensitive in any case. The ignored names come first, each kind by name and then by id. A ruleId is only unique within its kind. The setting that ignores names in a non-Latin script isn't a rule and isn't listed.")
            .Produces<Page<TagRuleItem>>()
            .ProducesValidationProblem();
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

    /// <param name="kind">ignored or replacement. Leave it out for both.</param>
    /// <param name="q">Text in the rule's name, or in the name of a replacement's target tag or that tag's parent.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListRulesAsync([ApiValues(typeof(TagRuleKind))] string? kind, string? q, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, ITagRuleService rules, CancellationToken ct) =>
        ApiTagOperations.ListRulesAsync(kind, q, skip, take, rules, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> GetTreeAsync(ITagService tags, CancellationToken ct) =>
        TypedResults.Ok(new ItemList<TagTreeItem>([.. (await tags.GetTagTreeAsync(null, ct)).Select(ApiMappers.ToTagTreeItem)]));
}
