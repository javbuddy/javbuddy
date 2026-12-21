using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/actors</c> writes: add, profile edit, favorite, refresh from the library, aliases, and merging
/// and deleting an actor. Each acts through the same service the actor pages use and the shared
/// <see cref="ApiActorOperations"/> the MCP tools use. An unknown actor (or alias) in the path is a 404, a name another
/// actor already has a 409 naming that actor, and a service that refuses a 422 with its reason. Each answers with the
/// actor as it is afterwards (a merge with the actor merged into), except a delete, which answers 204.</summary>
public static class ActorWriteApiEndpoints
{
    public static void MapActorWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var actors = api.MapGroup("/actors").WithTags("Actors");

        actors.MapPost("", CreateAsync)
            .WithSummary("Add an actor by name")
            .WithDescription("Movies whose cast already credits the name are linked to the new actor. A name another actor has is a 409 whose actorId names that actor.")
            .Produces<ActorDetail>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPatch("/{id:int}", PatchAsync)
            .WithSummary("Change some of the actor's profile: only the fields sent change, null clears one")
            .WithDescription("A new name keeps the old one as an alias and updates the cast of the actor's movies in Javbuddy; no .nfo is rewritten. A name another actor has is a 409 whose actorId names that actor.")
            .Accepts<ActorPatch>("application/json")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPut("/{id:int}/favorite", SetFavoriteAsync)
            .WithSummary("Set whether the actor is a favorite")
            .WithDescription("Favoriting a favorite keeps the time it was first favorited. An unidentified performer can't be a favorite (422).")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPost("/{id:int}/refresh", RefreshAsync)
            .WithSummary("Fill in the actor's missing profile fields, aliases and picture from the library's .nfo files")
            .WithDescription("As Refresh on the actor's page: it reads the .nfo files and actor pictures of the actor's movies in the local library, keeps every field that already has a value, and writes nothing to the library. Finding nothing is a 422.")
            .Produces<ActorRefresh>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        actors.MapPost("/{id:int}/aliases", AddAliasAsync)
            .WithSummary("Give the actor another name they're credited under")
            .WithDescription("Movies whose cast credits the alias are linked to the actor. A name that's already this actor's, or another actor's name or alias, is a 422.")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/{id:int}/aliases/{aliasId:int}", RemoveAliasAsync)
            .WithSummary("Take an alias off the actor")
            .WithDescription("Movies credited only under that alias are no longer linked to the actor.")
            .Produces<ActorDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPost("/{id:int}/merge", MergeAsync)
            .WithSummary("Merge the actor into another one; answers the actor merged into")
            .WithDescription("As the Merge dialog does: the target keeps its profile and fills in what it lacks from this actor, takes this actor's names as aliases and their movies, and this actor is deleted. updateNfoOnDisk (default false) also rewrites the name in their movies' .nfo files. Merging an actor into itself, or into an unidentified performer, is a 422; an unknown target a 404.")
            .Accepts<ActorMergeRequest>("application/json")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/{id:int}", DeleteAsync)
            .WithSummary("Delete the actor")
            .WithDescription("As Delete on the actor's page: their links to movies and their pictures go, and the movies keep the name in their cast, unmatched. No file in the library is touched.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static string PathBase(HttpContext http) => MovieApiEndpoints.PathBase(http);

    public static async Task<IResult> CreateAsync(HttpContext http, ActorCreateRequest? request, IActorService actors, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request?.FirstName))
        {
            errors["firstName"] = ["firstName is required."];
        }
        else if (request.FirstName.Trim().Length > ApiMappers.MaxNameLength)
        {
            errors["firstName"] = [$"firstName can be at most {ApiMappers.MaxNameLength} characters."];
        }
        if (request?.LastName?.Trim().Length > ApiMappers.MaxNameLength)
        {
            errors["lastName"] = [$"lastName can be at most {ApiMappers.MaxNameLength} characters."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await actors.CreateAsync(request!.FirstName!, request.LastName, ct);
        if (!result.Success || result.Actor is not { } actor)
        {
            return ApiActorOperations.Refused(result).ToProblem();
        }
        if (await ActorApiEndpoints.ToDetailAsync(http, actor.Id, actors, ct) is not { } detail)
        {
            return ActorApiEndpoints.ActorNotFound(actor.Id);
        }
        return TypedResults.Created($"{MovieApiEndpoints.PathBase(http)}{ApiEndpoints.Root}/actors/{actor.Id}", detail);
    }

    public static async Task<IResult> PatchAsync(HttpContext http, int id, IActorService actors, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(id, ct) is not { } current)
        {
            return ActorApiEndpoints.ActorNotFound(id);
        }
        if (await MovieWriteApiEndpoints.ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return MovieWriteApiEndpoints.NotJson();
        }
        return await ApiActorOperations.PatchAsync(current, body, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);
    }

    public static Task<IResult> SetFavoriteAsync(HttpContext http, int id, FlagRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.SetFavoriteAsync(id, request?.Value, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> RefreshAsync(HttpContext http, int id, IActorService actors, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(id, ct) is null)
        {
            return ActorApiEndpoints.ActorNotFound(id);
        }

        var result = await actors.RefreshMetadataAsync(id, ct);
        if (result.Blocked)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status502BadGateway,
                detail: ApiMappers.RedactPaths(result.ErrorMessage) ?? "A metadata source refused the request.");
        }
        if (!result.Success)
        {
            return MovieWriteApiEndpoints.Failed(result.ErrorMessage);
        }
        return await ActorApiEndpoints.ToDetailAsync(http, id, actors, ct) is { } detail
            ? TypedResults.Ok(ApiMappers.ToActorRefresh(detail, result))
            : ActorApiEndpoints.ActorNotFound(id);
    }

    public static Task<IResult> AddAliasAsync(HttpContext http, int id, ActorAliasRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.AddAliasAsync(id, request?.Name, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RemoveAliasAsync(HttpContext http, int id, int aliasId, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.RemoveAliasAsync(id, aliasId, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> MergeAsync(HttpContext http, int id, ActorMergeRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.MergeAsync(id, request?.TargetActorId, request?.UpdateNfoOnDisk == true, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> DeleteAsync(int id, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.DeleteAsync(id, actors, ct).ToResultAsync(_ => TypedResults.NoContent());
}
