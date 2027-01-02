using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP tools for an actor's pictures: reading the photo gallery, adding a photo, albums, moving a photo and
/// setting the portrait. Each acts through the same shared operation (<see cref="ApiActorPhotoOperations"/>) as the REST
/// route it mirrors. MCP can't send file bytes, so a new image always comes from a URL (or, for the portrait, one of
/// the actor's gallery photos). Local files go through the multipart REST upload from the client's side instead, as
/// the add_actor_photo description explains. These pictures live in Javbuddy's own data and image cache; nothing in the media library is
/// touched. Deleting a photo or an album and removing the portrait are in
/// <see cref="McpActorPhotoDestructiveTools"/>.</summary>
[McpServerToolType]
public sealed class McpActorPhotoTools(IActorService actors, IActorPhotoService photos, IActorImageCacheService images)
{
    [McpServerTool(Name = "get_actor_photos", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpActorGallery))]
    [Description("An actor's photo gallery: all their albums, and one page of their photos, newest first. An album has an id, name and photo count; a photo an id, album, upload time, aspect ratio, kind (still, animated or video) and image links.")]
    public async Task<CallToolResult> GetActorPhotos(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("How many photos to skip (default 0).")] int? skip = null,
        [Description("How many photos to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        var resolvedTake = McpPaging.ResolveTake(take);
        if (!resolvedTake.IsSuccess)
        {
            return McpToolResults.Error(resolvedTake.Error);
        }
        if (skip is < 0)
        {
            return McpToolResults.Error(ApiError.Invalid("skip", "skip must be 0 or more."));
        }
        var gallery = await ApiActorPhotoOperations.GetGalleryAsync(actorId, actors, photos, ct);
        if (!gallery.IsSuccess)
        {
            return McpToolResults.Error(gallery.Error);
        }
        var (albums, all) = (gallery.Value.Albums, gallery.Value.Photos);
        var page = new Page<ActorPhotoItem>([.. all.Skip(skip ?? 0).Take(resolvedTake.Value)], all.Count, skip ?? 0, resolvedTake.Value);
        return McpToolResults.Ok(
            new McpActorGallery(actorId, albums, page),
            $"{page.Items.Count} of {McpSummary.Count(page.Total, "photo")} (from {page.Skip}) for actor {actorId}, who has {McpSummary.Count(albums.Count, "album")}.");
    }

    [McpServerTool(Name = "add_actor_photo", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorPhotosAdded))]
    [Description("Fetch an image from a URL (a JPEG, PNG or WebP, within the upload size limit) and add it to an actor's photo gallery, into one of their albums when albumId is given. Each call adds another photo. This tool can't read local files, and no MCP tool uploads them. Files on the user's machine, such as a whole directory, are uploaded by the user: on the actor's page in the web UI, or through the JSON API's multipart route /api/v1/actors/{actorId}/photos, which needs the REST API key (Api__Key) that the user holds; it doesn't accept an MCP-only key. Tell the user these options rather than using a key from your MCP configuration on the JSON API. Returns the photo added, with its id.")]
    public async Task<CallToolResult> AddActorPhoto(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The image's http(s) URL.")] string url,
        [Description("The id of one of the actor's albums to put it in; leave out for none.")] int? albumId = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorPhotoOperations.AddPhotoFromUrlAsync(actorId, url, albumId, actors, photos, images, ct),
            added => $"Added photo {string.Join(", ", added.Photos.Select(p => p.Id))} to actor {actorId}'s gallery.");

    // Destructive: it replaces any portrait uploaded before, which can't be got back.
    [McpServerTool(Name = "set_actor_portrait", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("Set an actor's portrait (profile picture) from an image URL (a JPEG, PNG or WebP) or from one of their gallery photos by photoId; give exactly one. The whole image is used, not cropped. It replaces any portrait uploaded before. Returns the actor afterwards.")]
    public async Task<CallToolResult> SetActorPortrait(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The image's http(s) URL.")] string? url = null,
        [Description("The id of one of the actor's gallery photos, from get_actor_photos.")] int? photoId = null,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorPhotoOperations.SetPortraitAsync(actorId, url, photoId, actors, photos, images, ct),
            a => $"Set the portrait of {McpSummary.Name(a.Name)} (id {a.Id}).");

    [McpServerTool(Name = "create_actor_album", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorAlbumItem))]
    [Description("Add an empty photo album to an actor's gallery. A name another of the actor's albums has, ignoring case, is refused, naming that album's id. Returns the album.")]
    public async Task<CallToolResult> CreateActorAlbum(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The album's name, on one line (at most 100 characters).")] string name,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorPhotoOperations.CreateAlbumAsync(actorId, name, actors, photos, ct),
            a => $"Created the album {McpSummary.Name(a.Name)} (id {a.Id}).");

    [McpServerTool(Name = "rename_actor_album", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorAlbumItem))]
    [Description("Rename one of an actor's photo albums. A name another of their albums has, ignoring case, is refused, naming that album's id. Returns the album afterwards.")]
    public async Task<CallToolResult> RenameActorAlbum(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The album's id, from get_actor_photos.")] int albumId,
        [Description("The new name, on one line (at most 100 characters).")] string name,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiActorPhotoOperations.RenameAlbumAsync(actorId, albumId, name, actors, photos, ct),
            a => $"Album {a.Id} is named {McpSummary.Name(a.Name)}.");

    // An album id under a name that is almost right is refused, but under any other it is ignored and looks left out: taking
    // the photo out of its album has to be asked for, never inferred from a missing albumId.
    [McpServerTool(Name = "move_actor_photo", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorPhotoItem))]
    [Description("Move one of an actor's photos into one of their albums (send albumId), or take it out of its album and keep it in the gallery (send removeFromAlbum: true). Exactly one of the two is required: with neither or both, the call is an error and nothing changes. Returns the photo afterwards.")]
    public async Task<CallToolResult> MoveActorPhoto(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("The photo's id, from get_actor_photos.")] int photoId,
        [Description("The id of the album to move it into, from get_actor_photos. Required unless removeFromAlbum is true.")] int? albumId = null,
        [Description("true takes the photo out of its album. Required when albumId isn't given; not with albumId.")] bool? removeFromAlbum = null,
        CancellationToken ct = default)
    {
        if (albumId is null == (removeFromAlbum != true))
        {
            var problem = albumId is null ? "move_actor_photo needs albumId or removeFromAlbum: true" : "Send albumId or removeFromAlbum: true, not both";
            return McpToolResults.Error(new ApiError(
                ApiErrorKind.Invalid,
                $"{problem}. albumId moves the photo into that album; removeFromAlbum: true takes it out of its album. Nothing was changed.",
                new Dictionary<string, string[]> { ["albumId"] = [problem], ["removeFromAlbum"] = [problem] }));
        }
        return McpToolResults.From(
            await ApiActorPhotoOperations.MovePhotoAsync(actorId, photoId, albumId, actors, photos, ct),
            p => p.AlbumId is { } album ? $"Photo {p.Id} is in album {album}." : $"Photo {p.Id} isn't in an album.");
    }
}
