using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The actor picture tools that delete something: a gallery photo, an album (with the photos in it) or the
/// uploaded portrait. Each acts through the same shared operation (<see cref="ApiActorPhotoOperations"/>) as its REST
/// route. They delete only what Javbuddy stores for the actor, never a file in the media library. Offered only with
/// <c>Mcp__AllowDestructive=true</c> (<c>McpEndpoints.DestructiveToolTypes</c>).</summary>
[McpServerToolType]
public sealed class McpActorPhotoDestructiveTools(IActorService actors, IActorPhotoService photos, IActorImageCacheService images)
{
    [McpServerTool(Name = "delete_actor_photo", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDeleted))]
    [Description("Delete one of an actor's gallery photos, with the image Javbuddy stored for it. Nothing in the media library is touched.")]
    public async Task<CallToolResult> DeleteActorPhoto(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The photo's id, from get_actor_photos.")] int photoId,
        CancellationToken ct = default)
    {
        var outcome = await ApiActorPhotoOperations.DeletePhotoAsync(actorId, photoId, actors, photos, ct);
        return !outcome.IsSuccess
            ? McpToolResults.Error(outcome.Error)
            : McpToolResults.Ok(new McpDeleted("photo", photoId, outcome.Value), $"Deleted photo {photoId} of {McpSummary.Name(outcome.Value)} (actor {actorId}).");
    }

    [McpServerTool(Name = "delete_actor_album", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDeleted))]
    [Description("Delete one of an actor's photo albums as the gallery's Delete Album does: the photos in it are deleted with it, not moved out. To keep some, first move them to another album (albumId) or out of the album (removeFromAlbum: true) with move_actor_photo. Nothing in the media library is touched.")]
    public async Task<CallToolResult> DeleteActorAlbum(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The album's id, from get_actor_photos.")] int albumId,
        CancellationToken ct = default)
    {
        var outcome = await ApiActorPhotoOperations.DeleteAlbumAsync(actorId, albumId, actors, photos, ct);
        return !outcome.IsSuccess
            ? McpToolResults.Error(outcome.Error)
            : McpToolResults.Ok(
                new McpDeleted("album", albumId, outcome.Value.Name),
                $"Deleted the album {McpSummary.Name(outcome.Value.Name)} (id {albumId}) and its {McpSummary.Count(outcome.Value.PhotoCount, "photo")}.");
    }

    [McpServerTool(Name = "reset_actor_portrait", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpActorPortraitReset))]
    [Description("Remove an actor's uploaded portrait, as the portrait dialog's Revert to Library Photo does, so the picture from their movies' library folders or their metadata shows again. Without an uploaded portrait, nothing changes and changed is false.")]
    public async Task<CallToolResult> ResetActorPortrait(
        [Description("The actor's id (id in actor results).")] int actorId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorPhotoOperations.ResetPortraitAsync(actorId, actors, images, ct),
            McpMappers.ToActorPortraitReset,
            a => a.Changed == true
                ? $"Removed the uploaded portrait of {McpSummary.Name(a.Name)} (id {a.Id})."
                : $"Changed nothing: {McpSummary.Name(a.Name)} (id {a.Id}) has no uploaded portrait.");
}
