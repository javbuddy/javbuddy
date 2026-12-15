using Javbuddy.Services.Actors;

namespace Javbuddy.Services.Api;

/// <summary>The tracked actors: the operations behind the REST actor routes and the MCP actor tools.</summary>
public static class ApiActorOperations
{
    /// <summary>The actor as the API answers it, or null when there's no such actor.</summary>
    public static async Task<ActorDetail?> ToDetailAsync(int id, IActorService actors, string pathBase, CancellationToken ct) =>
        await actors.GetByIdAsync(id, ct) is { } actor && await actors.GetActorCardAsync(id, ct) is { } card
            ? ApiMappers.ToActorDetail(actor, card, pathBase)
            : null;

    public static async Task<ApiOutcome<ActorDetail>> GetDetailAsync(int id, IActorService actors, string pathBase, CancellationToken ct) =>
        await ToDetailAsync(id, actors, pathBase, ct) is { } detail ? ApiOutcome.Ok(detail) : ApiError.ActorNotFound(id);

    /// <summary>One page of the actors by name (unidentified performers left out), optionally only favorites or those
    /// whose name, Japanese name or alias holds <paramref name="q"/>.</summary>
    public static async Task<ApiOutcome<Page<ActorSummary>>> ListAsync(string? q, bool? favorite, int? skip, int? take, IActorService actors, string pathBase, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        if (favorite == false)
        {
            errors["favorite"] = ["Only favorite=true is supported; leave it out to include every actor."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        var page = await actors.GetActorCardPageAsync(q, favorite == true, resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<ActorSummary>([.. page.Cards.Select(c => ApiMappers.ToActorSummary(c, pathBase))], page.TotalCount, resolvedSkip, resolvedTake));
    }

    public static async Task<ApiOutcome<ActorDetail>> SetFavoriteAsync(int id, bool? isFavorite, IActorService actors, string pathBase, CancellationToken ct)
    {
        if (isFavorite is not { } value)
        {
            return ApiError.Invalid("isFavorite", "isFavorite must be true or false.");
        }
        if (await actors.GetByIdAsync(id, ct) is null)
        {
            return ApiError.ActorNotFound(id);
        }
        var result = await actors.SetFavoriteAsync(id, value, ct);
        return result.Success ? await GetDetailAsync(id, actors, pathBase, ct) : ApiError.Unprocessable(result.ErrorMessage);
    }
}
