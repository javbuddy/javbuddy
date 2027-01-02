using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/actors</c> writes: add, profile edit, favorite, refresh from the library, aliases, and merging
/// and deleting an actor. Each acts through the same service the actor pages use and the shared
/// <see cref="ApiActorOperations"/> the MCP tools use. An unknown actor (or alias) in the path is a 404, a name another
/// actor already has a 409 naming that actor, an edit that kept losing to changes made elsewhere a 409 too, and a
/// service that refuses a 422 with its reason. Each answers with the actor as it is afterwards (a merge with the actor merged into), except a delete, which answers 204.</summary>
public static class ActorWriteApiEndpoints
{
    public static void MapActorWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var actors = api.MapGroup("/actors").WithTags("Actors");

        actors.MapPost("", CreateAsync)
            .WithSummary("Add an actor by name")
            .WithDescription("Movies whose cast already credits the name are linked to the new actor; linkedMovies says how many. A name another actor has, as their name or an alias and in either order, is a 409 whose actorId names that actor. A name with a comma or a semicolon is a 422.")
            .Produces<ActorDetail>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPatch("/{id:int}", PatchAsync)
            .WithSummary("Change some of the actor's profile: only the fields sent change, null clears one")
            .WithDescription("cupSize is a capital letter A–K. A new name keeps the old one as an alias and updates the cast of the actor's movies in Javbuddy; an .nfo is only rewritten when automatic .nfo drift resolution is set to Always. A name another actor has, as their name or an alias, is a 409 whose actorId names that actor. A new first or last name with a comma or a semicolon is a 422.")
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
            .WithDescription("As Refresh on the actor's page: it reads the .nfo files and actor pictures of the actor's movies in the local library, keeps every field that already has a value, and writes nothing to the library. An alias another actor already has isn't added but listed in skippedAliases. Finding nothing is a 422.")
            .Produces<ActorRefresh>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway);

        actors.MapPost("/{id:int}/aliases", AddAliasAsync)
            .WithSummary("Give the actor another name they're credited under")
            .WithDescription("Movies whose cast credits the alias are linked to the actor, and their cast then shows the actor's own name; removing the alias doesn't undo this. linkedMovies says how many movies weren't linked to the actor before. Another actor's name or alias is a 409 whose actorId names that actor. A name that's already this actor's is a 422, and one with a comma, a semicolon, a line break or a control character a 400.")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/{id:int}/aliases/{aliasId:int}", RemoveAliasAsync)
            .WithSummary("Take an alias off the actor")
            .WithDescription("Movies already linked to the actor stay linked, and their cast keeps the actor's own name. To take the actor out of a movie, use DELETE /movies/{id}/actors/{actorId}.")
            .Produces<ActorDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPost("/{id:int}/merge", MergeAsync)
            .WithSummary("Merge the actor into another one; answers the actor merged into")
            .WithDescription("As the Merge dialog does: the target keeps its profile, fills in what it lacks from this actor, and takes this actor's names as aliases, their movies and their photos; this actor is deleted. The target is also marked as a favorite, retired or transgender if this actor was, as both are the same person. An unidentified performer's name, profile and marks aren't taken over. updateNfoOnDisk (default false) also rewrites the name in their movies' .nfo files. Merging an actor into itself, or into an unidentified performer, is a 422; an unknown target a 404.")
            .Accepts<ActorMergeRequest>("application/json")
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/{id:int}", DeleteAsync)
            .WithSummary("Delete the actor")
            .WithDescription("As Delete on the actor's page: their links to movies and their pictures go, and the movies keep the name in their cast, unmatched. No file in the library is touched.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    public static Task<IResult> CreateAsync(ActorCreateRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.CreateAsync(request?.FirstName, request?.LastName, actors, ct)
            .ToResultAsync(actor => TypedResults.Created($"{ApiEndpoints.Root}/actors/{actor.Id}", actor));

    public static async Task<IResult> PatchAsync(HttpContext http, int id, IActorService actors, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(id, ct) is not { } current)
        {
            return ApiError.ActorNotFound(id).ToProblem();
        }
        return await ApiPatchBody.ApplyAsync(http, body => ApiActorOperations.PatchAsync(current, body, actors, ct).ToResultAsync(TypedResults.Ok), ct);
    }

    public static Task<IResult> SetFavoriteAsync(int id, FlagRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.SetFavoriteAsync(id, request?.Value, actors, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RefreshAsync(int id, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.RefreshAsync(id, actors, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> AddAliasAsync(int id, ActorAliasRequest? request, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.AddAliasAsync(id, request?.Name, actors, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RemoveAliasAsync(int id, int aliasId, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.RemoveAliasAsync(id, aliasId, actors, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> MergeAsync(int id, ActorMergeRequest? request, IActorService actors, IActorMergeService merges, CancellationToken ct) =>
        ApiActorOperations.MergeAsync(id, request?.TargetActorId, request?.UpdateNfoOnDisk ?? ApiActorOperations.UpdateNfoOnDiskByDefault, actors, merges, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> DeleteAsync(int id, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.DeleteAsync(id, actors, ct).ToResultAsync(_ => TypedResults.NoContent());
}
