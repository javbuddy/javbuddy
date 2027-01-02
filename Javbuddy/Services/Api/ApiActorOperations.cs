using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Api;

/// <summary>The tracked actors: the operations behind the REST actor routes and the MCP actor tools. An unknown actor
/// is <see cref="ApiErrorKind.NotFound"/>, a name or alias another actor has <see cref="ApiErrorKind.Conflict"/> naming that
/// actor (<c>actorId</c>), an edit that kept losing to changes made elsewhere also a conflict, and a service that refuses
/// <see cref="ApiErrorKind.Unprocessable"/> with its reason.</summary>
public static class ApiActorOperations
{
    public const bool UpdateNfoOnDiskByDefault = false;

    /// <summary>The actor as the API answers it, or null when there's no such actor.</summary>
    public static async Task<ActorDetail?> ToDetailAsync(int id, IActorService actors, CancellationToken ct) =>
        await actors.GetByIdAsync(id, ct) is { } actor && await actors.GetActorCardAsync(id, ct) is { } card
            ? ApiMappers.ToActorDetail(actor, card)
            : null;

    public static async Task<ApiOutcome<ActorDetail>> GetDetailAsync(int id, IActorService actors, CancellationToken ct) =>
        await ToDetailAsync(id, actors, ct) is { } detail ? ApiOutcome.Ok(detail) : ApiError.ActorNotFound(id);

    /// <summary>One page of the actors by name (unidentified performers left out), optionally only favorites
    /// (<paramref name="favorite"/> true), only the others (false), or those whose name, Japanese name or alias holds
    /// <paramref name="q"/>.</summary>
    public static async Task<ApiOutcome<Page<ActorSummary>>> ListAsync(string? q, bool? favorite, int? skip, int? take, IActorService actors, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        var page = await actors.GetActorCardPageAsync(q, favorite, resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<ActorSummary>([.. page.Cards.Select(c => ApiMappers.ToActorSummary(c))], page.TotalCount, resolvedSkip, resolvedTake));
    }

    public static async Task<ApiOutcome<ActorDetail>> SetFavoriteAsync(int id, bool? isFavorite, IActorService actors, CancellationToken ct)
    {
        if (isFavorite is not { } value)
        {
            return ApiError.FlagRequired();
        }
        if (!await actors.ExistsAsync(id, ct))
        {
            return ApiError.ActorNotFound(id);
        }
        var result = await actors.SetFavoriteAsync(id, value, ct);
        if (result.Success) return await GetDetailAsync(id, actors, ct);
        return await FindGoneAsync([id], actors, ct) ?? ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>One page of the library's movies the actor is in.</summary>
    public static async Task<ApiOutcome<Page<MovieSummary>>> GetMoviesAsync(int id, string? sort, bool? desc, int? skip, int? take, IActorService actors, IMovieGridQueryService grid, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        ApiMovieOperations.ResolveSort(sort, desc, errors, out var gridSort);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (!await actors.ExistsAsync(id, ct))
        {
            return ApiError.ActorNotFound(id);
        }
        return ApiOutcome.Ok(await ApiMovieOperations.PageAsync(grid, new MovieGridFilter(ActorIds: [id]), gridSort, resolvedSkip, resolvedTake, ct));
    }

    /// <summary>Adds an actor by name. The actor added, with <see cref="ActorDetail.LinkedMovies"/>.</summary>
    public static async Task<ApiOutcome<ActorDetail>> CreateAsync(string? firstName, string? lastName, IActorService actors, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(firstName))
        {
            errors["firstName"] = ["firstName is required."];
        }
        else if (firstName.Trim().Length > ApiMappers.MaxNameLength)
        {
            errors["firstName"] = [$"firstName can be at most {ApiMappers.MaxNameLength} characters."];
        }
        if (lastName?.Trim().Length > ApiMappers.MaxNameLength)
        {
            errors["lastName"] = [$"lastName can be at most {ApiMappers.MaxNameLength} characters."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        var result = await actors.CreateAsync(firstName!, lastName, ct);
        if (!result.Success || result.Actor is not { } actor)
        {
            return Refused(result);
        }
        return await ToDetailAsync(actor.Id, actors, ct) is { } detail
            ? ApiOutcome.Ok(detail with { LinkedMovies = result.LinkedMovies })
            : ApiError.ActorNotFound(actor.Id);
    }

    /// <summary>Fills in the actor's missing profile fields from the library, as Refresh on their page does. A metadata
    /// source that blocks the request is <see cref="ApiErrorKind.BadGateway"/>; finding nothing is
    /// <see cref="ApiErrorKind.Unprocessable"/>.</summary>
    public static async Task<ApiOutcome<ActorRefresh>> RefreshAsync(int id, IActorService actors, CancellationToken ct)
    {
        if (!await actors.ExistsAsync(id, ct))
        {
            return ApiError.ActorNotFound(id);
        }

        var result = await actors.RefreshMetadataAsync(id, ct);
        if (result.Blocked)
        {
            return ApiError.BadGateway(result.ErrorMessage ?? "A metadata source refused the request.");
        }
        if (!result.Success)
        {
            return ApiError.Unprocessable(result.ErrorMessage);
        }
        return await ToDetailAsync(id, actors, ct) is { } detail
            ? ApiOutcome.Ok(ApiMappers.ToActorRefresh(detail, result))
            : ApiError.ActorNotFound(id);
    }

    /// <summary>The service's refusal: a conflict naming the actor that has the name (<c>actorId</c>) or because the actor
    /// kept being changed elsewhere, else its reason.</summary>
    public static ApiError Refused(ActorOperationResult result) =>
        result.DuplicateOfId is { } existingId
            ? ApiError.Conflict(result.ErrorMessage ?? "Another actor has that name.", new Dictionary<string, object?> { ["actorId"] = existingId })
            : ApiError.RefusedWithNames(new OperationResult(false, result.ErrorMessage) { IsConflict = result.IsConflict });

    /// <summary><see cref="Refused"/>, or not found when one of <paramref name="ids"/> was deleted or merged away while the
    /// request waited for another edit.</summary>
    private static async Task<ApiError> RefusedAsync(ActorOperationResult result, int[] ids, IActorService actors, CancellationToken ct) =>
        result.DuplicateOfId is null && !result.IsConflict && await FindGoneAsync(ids, actors, ct) is { } gone ? gone : Refused(result);

    private static async Task<ApiError?> FindGoneAsync(int[] ids, IActorService actors, CancellationToken ct) =>
        await actors.GetUnknownIdsAsync(ids, ct) is [var id, ..] ? ApiError.ActorNotFound(id) : null;

    /// <summary>Changes the actor <paramref name="current"/>, which the caller has already found, by a PATCH /actors/{id} body
    /// (<see cref="ActorPatch"/>): only the fields sent change, null or "" clears one. The others keep what they have when it
    /// is saved, not what <paramref name="current"/> holds.</summary>
    public static async Task<ApiOutcome<ActorDetail>> PatchAsync(Actor current, JsonElement body, IActorService actors, CancellationToken ct)
    {
        // Whether the body is valid doesn't depend on the actor, so it is refused before anything is changed or waited for.
        if (!ApiMappers.TryReadActorPatch(body, current, out _, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var result = await actors.UpdateAsync(current.Id, actor =>
        {
            ApiMappers.TryReadActorPatch(body, actor, out var update, out _);
            return update;
        }, ct);
        return result.Success ? await GetDetailAsync(current.Id, actors, ct) : await RefusedAsync(result, [current.Id], actors, ct);
    }

    /// <summary>Gives the actor another name they're credited under. The actor afterwards, with
    /// <see cref="ActorDetail.LinkedMovies"/>.</summary>
    public static async Task<ApiOutcome<ActorDetail>> AddAliasAsync(int id, string? name, IActorService actors, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ApiError.Invalid("name", "name is required.");
        }
        if (name.Trim().Length > ApiMappers.MaxNameLength)
        {
            return ApiError.Invalid("name", $"name can be at most {ApiMappers.MaxNameLength} characters.");
        }
        if (ActorDisplayName.RefuseAlias(name.Trim()) is { } refusal)
        {
            return ApiError.Invalid("name", refusal);
        }
        if (!await actors.ExistsAsync(id, ct))
        {
            return ApiError.ActorNotFound(id);
        }
        var result = await actors.AddAliasAsync(id, name, ct);
        if (!result.Success)
        {
            return await RefusedAsync(result, [id], actors, ct);
        }
        return await ToDetailAsync(id, actors, ct) is { } detail
            ? ApiOutcome.Ok(detail with { LinkedMovies = result.LinkedMovies })
            : ApiError.ActorNotFound(id);
    }

    /// <summary>Takes one of the actor's aliases off, by the id the actor lists it with; another actor's alias is
    /// not found.</summary>
    public static async Task<ApiOutcome<ActorDetail>> RemoveAliasAsync(int id, int aliasId, IActorService actors, CancellationToken ct)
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
        return result.Success ? await GetDetailAsync(id, actors, ct) : await RefusedAsync(result, [id], actors, ct);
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
    /// target keeps its own profile, fills in what it lacks from the merged actor, is a favorite, retired or transgender when
    /// either of them was, takes their names as aliases and their movies, and the merged actor is deleted.
    /// <paramref name="updateNfoOnDisk"/> also rewrites the name in their movies' .nfo files (never for an unidentified performer, as in the dialog). Merging into itself or into an
    /// unidentified performer is refused. The target afterwards.</summary>
    public static async Task<ApiOutcome<ActorDetail>> MergeAsync(int id, int? targetActorId, bool updateNfoOnDisk, IActorService actors, IActorMergeService merges, CancellationToken ct)
    {
        var outcome = await MergeWithChangesAsync(id, targetActorId, updateNfoOnDisk, actors, merges, ct);
        return outcome.IsSuccess ? ApiOutcome.Ok(outcome.Value.Target) : outcome.Error;
    }

    /// <summary><see cref="MergeAsync"/>, what the target is marked as now that it wasn't before, and which of its empty profile
    /// fields the merge filled (<see cref="ActorOperationResult.FilledFields"/>).</summary>
    public static async Task<ApiOutcome<(ActorDetail Target, ActorMarks NewMarks, IReadOnlyList<string> FilledFields)>> MergeWithChangesAsync(
        int id, int? targetActorId, bool updateNfoOnDisk, IActorService actors, IActorMergeService merges, CancellationToken ct)
    {
        if (targetActorId is not { } targetId)
        {
            return ApiError.Invalid("targetActorId", "targetActorId is required.");
        }
        if (await actors.GetByIdAsync(id, ct) is not { } source)
        {
            return ApiError.ActorNotFound(id);
        }
        if (!await actors.ExistsAsync(targetId, ct))
        {
            return ApiError.ActorNotFound(targetId);
        }
        var result = await merges.MergeAsync(id, targetId, updateNfoOnDisk && !source.IsPlaceholder, ct);
        if (!result.Success) return await RefusedAsync(result, [id, targetId], actors, ct);
        var target = await GetDetailAsync(targetId, actors, ct);
        return target.IsSuccess ? ApiOutcome.Ok((target.Value, result.NewMarks, result.FilledFields)) : target.Error;
    }
}
