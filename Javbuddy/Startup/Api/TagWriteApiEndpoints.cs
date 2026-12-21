using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/tags</c> writes: add, rename and nest, approve, ignore, merge and delete (one, or many with
/// /bulk). Each acts through the same service the Tags page uses and the shared <see cref="ApiTagOperations"/> the MCP
/// tools use. Ignoring, merging and deleting take the tag off every movie and scene and delete it; the movies' genres are
/// updated in Javbuddy and no .nfo is rewritten. An unknown tag, or an actor tag (which /tags doesn't list), is a 404; a
/// name another tag has is a 409 naming that tag, and a service that refuses a 422 with its reason. Each answers with
/// the tag as it is afterwards (a merge with the tag merged into), except ignore and delete, which answer 204.</summary>
public static class TagWriteApiEndpoints
{
    public const int MaxBulkTags = 500;

    public static void MapTagWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var tags = api.MapGroup("/tags").WithTags("Tags");

        tags.MapPost("", CreateAsync)
            .WithSummary("Add a tag, approved; with parentTagId, as a subtag")
            .WithDescription("A name another tag has is a 409 whose tagId names that tag. The parent must be an approved top-level tag (not an actor tag), else 422.")
            .Produces<TagItem>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tags.MapPatch("/{id:int}", PatchAsync)
            .WithSummary("Rename the tag or change its parent: only the fields sent change")
            .WithDescription("Renaming also approves the tag. parentTagId null makes it a top-level tag. The movies carrying the tag get their genres updated in Javbuddy, and their .nfo drift is re-checked in the background; no .nfo is rewritten.")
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
            .WithDescription("approve counts only the tags that were awaiting review. ignore skips (and doesn't count) a tag with subtags. merge needs targetTagId and skips the target if it's among tagIds; merging only the target into itself is a 422. For ignore and merge every id must name a tag /tags lists, else 404 and nothing changes.")
            .Produces<TagBulkResult>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult TagNotFound(int id) => ApiError.TagNotFound(id).ToProblem();

    public static Task<IResult> CreateAsync(HttpContext http, TagCreateRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.CreateAsync(request?.Name, request?.ParentTagId, tags, ct)
            .ToResultAsync(item => TypedResults.Created($"{MovieApiEndpoints.PathBase(http)}{ApiEndpoints.Root}/tags/{item.Id}", item));

    public static async Task<IResult> PatchAsync(HttpContext http, int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is not { } current)
        {
            return TagNotFound(id);
        }
        if (await MovieWriteApiEndpoints.ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return MovieWriteApiEndpoints.NotJson();
        }
        return await ApiTagOperations.PatchAsync(current, body, tags, ct).ToResultAsync(TypedResults.Ok);
    }

    public static async Task<IResult> ApproveAsync(int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is null)
        {
            return TagNotFound(id);
        }
        var result = await tags.ApproveAsync(id, ct);
        return result.Success
            ? await ApiTagOperations.GetItemAsync(id, tags, ct).ToResultAsync(TypedResults.Ok)
            : ApiTagOperations.Refused(result).ToProblem();
    }

    public static Task<IResult> IgnoreAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.IgnoreAsync(id, tags, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> MergeAsync(int id, TagMergeRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.MergeAsync(id, request?.TargetTagId, request?.CreateReplacementRule == true, tags, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> DeleteAsync(int id, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.DeleteAsync(id, tags, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> BulkAsync(TagBulkRequest? request, ITagService tags, CancellationToken ct) =>
        ApiTagOperations.BulkAsync(request, MaxBulkTags, tags, ct).ToResultAsync(TypedResults.Ok);
}
