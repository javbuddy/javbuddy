using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Actors;

namespace Javbuddy.Services.Api;

/// <summary>The tracked actors: the operations behind the REST actor routes and the MCP actor tools. An unknown actor
/// is <see cref="ApiErrorKind.NotFound"/>, a name another actor has <see cref="ApiErrorKind.Conflict"/> naming that
/// actor (<c>actorId</c>), and a service that refuses <see cref="ApiErrorKind.Unprocessable"/> with its reason.</summary>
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
    /// <summary>The service's refusal: a conflict naming the actor that has the name (<c>actorId</c>), else its
    /// reason.</summary>
    public static ApiError Refused(ActorOperationResult result) =>
        result.DuplicateOfId is { } existingId
            ? ApiError.Conflict(result.ErrorMessage ?? "Another actor has that name.", new Dictionary<string, object?> { ["actorId"] = existingId })
            : ApiError.Unprocessable(result.ErrorMessage);

    /// <summary>Overlays a PATCH /actors/{id} body (<see cref="ActorPatch"/>) onto <paramref name="current"/>, which the
    /// caller has already found: only the fields sent change, null or "" clears one.</summary>
    public static async Task<ApiOutcome<ActorDetail>> PatchAsync(Actor current, JsonElement body, IActorService actors, string pathBase, CancellationToken ct)
    {
        if (!ApiMappers.TryReadActorPatch(body, current, out var update, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var result = await actors.UpdateAsync(update, ct);
        return result.Success ? await GetDetailAsync(current.Id, actors, pathBase, ct) : Refused(result);
    }

    /// <summary>Gives the actor another name they're credited under.</summary>
    public static async Task<ApiOutcome<ActorDetail>> AddAliasAsync(int id, string? name, IActorService actors, string pathBase, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ApiError.Invalid("name", "name is required.");
        }
        if (name.Trim().Length > ApiMappers.MaxNameLength)
        {
            return ApiError.Invalid("name", $"name can be at most {ApiMappers.MaxNameLength} characters.");
        }
        if (await actors.GetByIdAsync(id, ct) is null)
        {
            return ApiError.ActorNotFound(id);
        }
        var result = await actors.AddAliasAsync(id, name, ct);
        return result.Success ? await GetDetailAsync(id, actors, pathBase, ct) : ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>Takes one of the actor's aliases off, by the id the actor lists it with; another actor's alias is
    /// not found.</summary>
    public static async Task<ApiOutcome<ActorDetail>> RemoveAliasAsync(int id, int aliasId, IActorService actors, string pathBase, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(id, ct) is not { } actor)
        {
            return ApiError.ActorNotFound(id);
        }
        if (actor.Aliases.All(a => a.Id != aliasId))
        {
            return ApiError.NotFound($"Actor {id} has no alias with the id {aliasId}.");
        }
        var result = await actors.RemoveAliasAsync(id, aliasId, ct);
        return result.Success ? await GetDetailAsync(id, actors, pathBase, ct) : ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>Deletes the actor, as Delete on their page does: their links to movies and the pictures Javbuddy stored
    /// for them go, the movies keep the name in their cast (unmatched now), and nothing in the media library is touched.
    /// The actor's name, for a summary.</summary>
    public static async Task<ApiOutcome<string>> DeleteAsync(int id, IActorService actors, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(id, ct) is not { } actor)
        {
            return ApiError.ActorNotFound(id);
        }
        await actors.DeleteAsync(id, ct);
        return ApiOutcome.Ok(actor.DisplayName);
    }

    /// <summary>Merges actor <paramref name="id"/> into <paramref name="targetActorId"/>, as the Merge dialog does: the
    /// target keeps its own profile, fills in what it lacks from the merged actor, takes their names as aliases and
    /// their movies, and the merged actor is deleted. <paramref name="updateNfoOnDisk"/> also rewrites the name in their
    /// movies' .nfo files (never for an unidentified performer, as in the dialog). Merging into itself or into an
    /// unidentified performer is refused. The target afterwards.</summary>
    public static async Task<ApiOutcome<ActorDetail>> MergeAsync(int id, int? targetActorId, bool updateNfoOnDisk, IActorService actors, string pathBase, CancellationToken ct)
    {
        if (targetActorId is not { } targetId)
        {
            return ApiError.Invalid("targetActorId", "targetActorId is required.");
        }
        if (await actors.GetByIdAsync(id, ct) is not { } source)
        {
            return ApiError.ActorNotFound(id);
        }
        if (await actors.GetByIdAsync(targetId, ct) is null)
        {
            return ApiError.ActorNotFound(targetId);
        }
        var result = await actors.MergeAsync(id, targetId, updateNfoOnDisk && !source.IsPlaceholder, ct);
        return result.Success ? await GetDetailAsync(targetId, actors, pathBase, ct) : ApiError.Unprocessable(result.ErrorMessage);
    }
}
