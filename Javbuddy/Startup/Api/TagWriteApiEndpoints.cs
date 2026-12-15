using Javbuddy.Services.Api;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/tags</c> writes that delete no tag: add, rename and nest, and approve (one or many).
/// Ignoring and merging aren't here: both delete the tag and take it off every movie and scene. Each acts through the
/// same service the Tags page uses. An unknown tag in the path, or an actor tag (which /tags doesn't list), is a 404; a
/// name another tag has is a 409 naming that tag, and a service that refuses a 422 with its reason. Each answers with
/// the tag as it is afterwards.</summary>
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

        tags.MapPost("/bulk", BulkAsync)
            .WithSummary("Apply one action to up to 500 tags: approve")
            .Produces<TagBulkResult>()
            .ProducesValidationProblem();
    }

    private static IResult TagNotFound(int id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"No tag has the id {id}.");

    /// <summary>409 for a name another tag has (with that tag's id), else 422 with the service's reason.</summary>
    private static IResult Refused(TagOperationResult result) =>
        result.DuplicateOfId is { } existingId
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: result.ErrorMessage,
                extensions: new Dictionary<string, object?> { ["tagId"] = existingId })
            : MovieWriteApiEndpoints.Failed(result.ErrorMessage);

    private static async Task<IResult> ItemAsync(int id, ITagService tags, CancellationToken ct) =>
        await tags.GetTagItemAsync(id, ct) is { } item ? TypedResults.Ok(ApiMappers.ToTagItem(item)) : TagNotFound(id);

    public static async Task<IResult> CreateAsync(TagCreateRequest? request, ITagService tags, CancellationToken ct)
    {
        if (ApiMappers.ValidateTagName(request?.Name) is { } nameError)
        {
            return MovieWriteApiEndpoints.Invalid("name", nameError);
        }

        var result = await tags.CreateTagAsync(request!.Name!, request.ParentTagId, ct);
        if (!result.Success || result.Tag is not { } tag)
        {
            return Refused(result);
        }
        return await tags.GetTagItemAsync(tag.Id, ct) is { } item
            ? TypedResults.Created((string?)null, ApiMappers.ToTagItem(item))
            : TagNotFound(tag.Id);
    }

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
        if (!ApiMappers.TryReadTagPatch(body, out var edit, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }

        // The parent first: a refused parent then leaves the name alone too. A part that changes nothing isn't sent,
        // so an unchanged name doesn't approve the tag and an unchanged parent doesn't resync genres.
        if (edit.SetParent && edit.ParentTagId != current.ParentTagId
            && await tags.SetParentAsync(id, edit.ParentTagId, ct) is { Success: false } parentRefused)
        {
            return Refused(parentRefused);
        }
        if (edit.SetName && !string.Equals(edit.Name, current.Name, StringComparison.Ordinal)
            && await tags.RenameAsync(id, edit.Name!, ct) is { Success: false } renameRefused)
        {
            return Refused(renameRefused);
        }
        return await ItemAsync(id, tags, ct);
    }

    public static async Task<IResult> ApproveAsync(int id, ITagService tags, CancellationToken ct)
    {
        if (await tags.GetTagItemAsync(id, ct) is null)
        {
            return TagNotFound(id);
        }
        var result = await tags.ApproveAsync(id, ct);
        return result.Success ? await ItemAsync(id, tags, ct) : Refused(result);
    }

    public static async Task<IResult> BulkAsync(TagBulkRequest? request, ITagService tags, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request?.TagIds is not { Count: > 0 } ids || ids.Count > MaxBulkTags)
        {
            errors["tagIds"] = [$"tagIds must hold between 1 and {MaxBulkTags} ids."];
        }
        if (request?.Action is not { } action || !Enum.IsDefined(action))
        {
            errors["action"] = ["action must be approve."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var updated = await tags.ApproveManyAsync([.. request!.TagIds!.Distinct()], ct);
        return TypedResults.Ok(new TagBulkResult(TagBulkAction.Approve, updated));
    }
}
