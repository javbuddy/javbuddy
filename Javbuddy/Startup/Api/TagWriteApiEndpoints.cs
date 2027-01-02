using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/tags</c> writes: add, rename and nest, approve, ignore, merge and delete (one, or many with
/// /bulk). Each acts through the same service the Tags page uses and the shared <see cref="ApiTagOperations"/> the MCP
/// tools use. Ignoring, merging and deleting take the tag off every movie and scene and delete it; the movies' genres are
/// updated in Javbuddy; no .nfo is rewritten by the request itself. An unknown tag, or an actor tag (which /tags doesn't list), is a 404; a
/// name another tag has is a 409 naming that tag, and a service that refuses a 422 with its reason. Each answers with
/// the tag as it is afterwards (a merge with the tag merged into), except ignore and delete, which answer 204.</summary>
public static class TagWriteApiEndpoints
{
    public static void MapTagWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/tags").WithTags("Tags");

        tags.MapPost("", CreateAsync)
            .WithSummary("Add a tag, approved; with parentTagId, as a subtag")
            .WithDescription("A name with ##, ›, a line break or a control character is a 400: make a subtag with parentTagId. If the name was on the ignore list, it is taken off it and the response has ignoreLifted; warning says why metadata still won't add the tag, when it won't. A name another tag has is a 409 whose tagId names that tag. An unknown parentTagId, or an actor tag's, is a 404; a parent that is a subtag or still awaiting review a 422.")
            .Produces<TagItem>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPatch("/{id:int}", PatchAsync)
            .WithSummary("Rename the tag or change its parent: only the fields sent change")
            .WithDescription("Renaming also approves the tag. A new name with ##, ›, a line break or a control character is a 400; the name the tag already has is fine. parentTagId null makes it a top-level tag; an unknown one, or an actor tag's, is a 404, and nothing changes. The movies carrying the tag get their genres updated in Javbuddy, and their .nfo drift is re-checked in the background; an .nfo is only rewritten when automatic .nfo drift resolution is set to Always.")
            .Accepts<TagPatch>("application/json")
            .Produces<TagItem>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPost("/{id:int}/approve", ApproveAsync)
            .WithSummary("Approve a tag metadata added, so it's no longer awaiting review")
            .Produces<TagItem>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPost("/{id:int}/ignore", IgnoreAsync)
            .WithSummary("Ignore the tag: delete it and keep metadata from adding it again")
            .WithDescription("As Ignore on the Tags page: the tag comes off every movie and scene and is deleted, and metadata naming it no longer adds it. A tag with subtags is a 422.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPost("/{id:int}/merge", MergeAsync)
            .WithSummary("Merge the tag into another one; answers the tag merged into")
            .WithDescription("As the Merge dialog does: the tag's movies and scenes get the target instead, its subtags move to the target, and it's deleted. createReplacementRule (default false) also makes metadata naming it add the target from now on. Merging a tag into itself is a 422; an unknown target, or an actor tag, a 404.")
            .Accepts<TagMergeRequest>("application/json")
            .Produces<TagItem>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapDelete("/{id:int}", DeleteAsync)
            .WithSummary("Delete the tag")
            .WithDescription("As Delete on the Tags page: the tag comes off every movie and scene and is deleted. Metadata naming it can add it again (ignore it to stop that). A tag with subtags is a 422.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPost("/bulk", BulkAsync)
            .WithSummary("Apply one action to up to 500 tags: approve, ignore or merge")
            .WithDescription("approve counts only the tags that were awaiting review. ignore skips a tag with subtags: it isn't counted, and skipped lists it with the reason. merge needs targetTagId and skips the target if it's among tagIds; merging only the target into itself is a 422. Every id must name a tag /tags lists, else 404 and nothing changes.")
            .Produces<TagBulkResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    public static Task<IResult> CreateAsync(TagCreateRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.CreateAsync(request?.Name, request?.ParentTagId, tags, ct)
            .ToResultAsync(item => TypedResults.Created($"{ApiEndpoints.Root}/tags/{item.Id}", item));

    public static async Task<IResult> PatchAsync(HttpContext http, int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is not { } current)
        {
            return ApiError.TagNotFound(id).ToProblem();
        }
        return await ApiPatchBody.ApplyAsync(http, body => ApiTagOperations.PatchAsync(current, body, tags, ct).ToResultAsync(TypedResults.Ok), ct);
    }

    public static Task<IResult> ApproveAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.ApproveAsync(id, tags, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> IgnoreAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.IgnoreAsync(id, tags, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> MergeAsync(int id, TagMergeRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.MergeAsync(id, request?.TargetTagId, request?.CreateReplacementRule ?? ApiTagOperations.CreateReplacementRuleByDefault, tags, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> DeleteAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.DeleteAsync(id, tags, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> BulkAsync(TagBulkRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.BulkAsync(request, ApiTagOperations.MaxBulkTags, tags, ct).ToResultAsync(TypedResults.Ok);
}
