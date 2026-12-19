using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;

namespace Javbuddy.Services.Api;

/// <summary>An actor's pictures: the photo gallery, its albums and the portrait, as the actor's page manages them. The
/// operations behind the REST <c>/actors/{id}/photos</c>, <c>/albums</c> and <c>/portrait</c> routes and the MCP
/// picture tools. An unknown actor, or a photo or album that isn't this actor's, is
/// <see cref="ApiErrorKind.NotFound"/>; an album name another of the actor's albums has is
/// <see cref="ApiErrorKind.Conflict"/> naming that album (<c>albumId</c>); a refused upload (too big, not an image)
/// or a URL that can't be fetched is <see cref="ApiErrorKind.Unprocessable"/> with the reason. Everything here lives
/// in Javbuddy's own data and image cache: nothing in the media library is touched.</summary>
public static class ApiActorPhotoOperations
{
    /// <summary>The longest album name, as the gallery allows.</summary>
    public const int MaxAlbumNameLength = 100;

    public static ApiError PhotoNotFound(int actorId, int photoId) => ApiError.NotFound($"Actor {actorId} has no photo with the id {photoId}.");

    public static ApiError AlbumNotFound(int actorId, int albumId) => ApiError.NotFound($"Actor {actorId} has no album with the id {albumId}.");

    /// <summary>An uploaded portrait over the size limit, with the upload dialog's message.</summary>
    public static ApiError PortraitTooLarge(ImageUploadSettings settings) =>
        ApiError.Unprocessable($"Image size exceeds {settings.MaxSizeMb} MB limit.");

    /// <summary>The actor's gallery, or not found when there's no such actor (the service answers an empty gallery for
    /// one).</summary>
    private static async Task<ApiOutcome<ActorPhotoGalleryData>> LoadGalleryAsync(int actorId, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        await actors.GetByIdAsync(actorId, ct) is null
            ? ApiError.ActorNotFound(actorId)
            : ApiOutcome.Ok(await photos.GetGalleryAsync(actorId, ct));

    private static ApiError? AlbumMissing(int actorId, int? albumId, ActorPhotoGalleryData gallery) =>
        albumId is { } id && gallery.Albums.All(a => a.Id != id) ? AlbumNotFound(actorId, id) : null;

    private static ApiError? ValidateAlbumName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ApiError.Invalid("name", "name is required.");
        }
        return name.Trim().Length > MaxAlbumNameLength
            ? ApiError.Invalid("name", $"name can be at most {MaxAlbumNameLength} characters.")
            : null;
    }

    public static async Task<ApiOutcome<ActorGallery>> GetGalleryAsync(int actorId, IActorService actors, IActorPhotoService photos, string pathBase, CancellationToken ct)
    {
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        return gallery.Error is { } error ? error : ApiOutcome.Ok(ApiMappers.ToActorGallery(actorId, gallery.Value!, pathBase));
    }

    /// <summary>Adds the uploaded images and clips to the actor's gallery, into <paramref name="albumId"/> when given,
    /// as the gallery's Upload does: an image is held to the upload size limit, a clip isn't, and a batch is at most
    /// <see cref="ImageUploadSettings.MaxBatchFiles"/> files. One refused file refuses the whole batch. The photos
    /// added.</summary>
    public static async Task<ApiOutcome<ActorPhotosAdded>> AddPhotosAsync(
        int actorId,
        IReadOnlyList<ActorPhotoUploadItem> items,
        int? albumId,
        IActorService actors,
        IActorPhotoService photos,
        string pathBase,
        CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return ApiError.Invalid("files", "Send at least one image or clip.");
        }
        var before = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (before.Error is { } error)
        {
            return error;
        }
        return AlbumMissing(actorId, albumId, before.Value!) is { } missing
            ? missing
            : await UploadAsync(actorId, items, albumId, before.Value!, photos, pathBase, ct);
    }

    /// <summary>Fetches one image from <paramref name="url"/> (a JPEG, PNG or WebP, within the upload size limit,
    /// through the same downloader as the portrait dialog's "from URL") and adds it to the actor's gallery, into
    /// <paramref name="albumId"/> when given. The photo added.</summary>
    public static async Task<ApiOutcome<ActorPhotosAdded>> AddPhotoFromUrlAsync(
        int actorId,
        string? url,
        int? albumId,
        IActorService actors,
        IActorPhotoService photos,
        IActorImageCacheService images,
        string pathBase,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return ApiError.Invalid("url", "url is required.");
        }
        var before = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (before.Error is { } error)
        {
            return error;
        }
        if (AlbumMissing(actorId, albumId, before.Value!) is { } missing)
        {
            return missing;
        }
        var download = await images.DownloadImageFromUrlAsync(url, ct);
        if (!download.Success || download.Bytes is not { } bytes)
        {
            return ApiError.Unprocessable(download.ErrorMessage ?? "The image couldn't be downloaded.");
        }
        return await UploadAsync(actorId, [bytes], albumId, before.Value!, photos, pathBase, ct);
    }

    private static async Task<ApiOutcome<ActorPhotosAdded>> UploadAsync(
        int actorId,
        IReadOnlyList<ActorPhotoUploadItem> items,
        int? albumId,
        ActorPhotoGalleryData before,
        IActorPhotoService photos,
        string pathBase,
        CancellationToken ct)
    {
        var result = await photos.UploadAsync(actorId, items, albumId, null, ct);
        if (!result.Success)
        {
            return ApiError.Unprocessable(result.ErrorMessage);
        }
        // The service doesn't say which rows it made, so they're the photos the gallery didn't have before.
        var existing = before.Photos.Select(p => p.Id).ToHashSet();
        var after = await photos.GetGalleryAsync(actorId, ct);
        return ApiOutcome.Ok(new ActorPhotosAdded([.. after.Photos.Where(p => !existing.Contains(p.Id)).Select(p => ApiMappers.ToActorPhotoItem(p, pathBase))]));
    }

    /// <summary>Reads a PATCH /actors/{id}/photos/{photoId} body (<see cref="ActorPhotoMoveRequest"/>): <c>albumId</c>
    /// is required, as an album id or null (out of any album), so that <c>{}</c> doesn't silently take the photo out of
    /// its album. An unknown field is refused.</summary>
    public static ApiOutcome<int?> ReadMoveBody(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return ApiError.Invalid("", "The body must be a JSON object.");
        }
        int? albumId = null;
        var found = false;
        foreach (var property in body.EnumerateObject())
        {
            if (!string.Equals(property.Name, "albumId", StringComparison.OrdinalIgnoreCase))
            {
                return ApiError.Invalid(property.Name, "Unknown field. The only field is albumId.");
            }
            found = true;
            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                albumId = null;
            }
            else if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var id))
            {
                albumId = id;
            }
            else
            {
                return ApiError.Invalid("albumId", "albumId must be an album id, or null to take the photo out of its album.");
            }
        }
        return found ? ApiOutcome.Ok(albumId) : ApiError.Invalid("albumId", "albumId is required: an album id, or null to take the photo out of its album.");
    }

    /// <summary>Moves one of the actor's photos into another of their albums, or out of any album with a null
    /// <paramref name="albumId"/>. The photo afterwards.</summary>
    public static async Task<ApiOutcome<ActorPhotoItem>> MovePhotoAsync(int actorId, int photoId, int? albumId, IActorService actors, IActorPhotoService photos, string pathBase, CancellationToken ct)
    {
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (gallery.Error is { } error)
        {
            return error;
        }
        if (gallery.Value!.Photos.All(p => p.Id != photoId))
        {
            return PhotoNotFound(actorId, photoId);
        }
        if (AlbumMissing(actorId, albumId, gallery.Value) is { } missing)
        {
            return missing;
        }
        var result = await photos.MovePhotoAsync(actorId, photoId, albumId, ct);
        if (!result.Success)
        {
            return ApiError.Unprocessable(result.ErrorMessage);
        }
        return (await photos.GetGalleryAsync(actorId, ct)).Photos.FirstOrDefault(p => p.Id == photoId) is { } moved
            ? ApiOutcome.Ok(ApiMappers.ToActorPhotoItem(moved, pathBase))
            : PhotoNotFound(actorId, photoId);
    }

    /// <summary>Deletes one of the actor's photos and its stored files. The actor's name, for a summary.</summary>
    public static async Task<ApiOutcome<string>> DeletePhotoAsync(int actorId, int photoId, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(actorId, ct) is not { } actor)
        {
            return ApiError.ActorNotFound(actorId);
        }
        if ((await photos.GetGalleryAsync(actorId, ct)).Photos.All(p => p.Id != photoId))
        {
            return PhotoNotFound(actorId, photoId);
        }
        var result = await photos.DeletePhotoAsync(actorId, photoId, ct);
        return result.Success ? ApiOutcome.Ok(actor.DisplayName) : ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>Adds an empty album to the actor's gallery.</summary>
    public static async Task<ApiOutcome<ActorAlbumItem>> CreateAlbumAsync(int actorId, string? name, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        if (ValidateAlbumName(name) is { } invalid)
        {
            return invalid;
        }
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (gallery.Error is { } error)
        {
            return error;
        }
        if (NameTaken(gallery.Value!, name!, exceptAlbumId: null) is { } taken)
        {
            return taken;
        }
        var (result, album) = await photos.CreateAlbumAsync(actorId, name!, ct);
        return result.Success && album is not null ? ApiOutcome.Ok(ApiMappers.ToActorAlbumItem(album)) : ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>Renames one of the actor's albums. The album afterwards.</summary>
    public static async Task<ApiOutcome<ActorAlbumItem>> RenameAlbumAsync(int actorId, int albumId, string? name, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        if (ValidateAlbumName(name) is { } invalid)
        {
            return invalid;
        }
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (gallery.Error is { } error)
        {
            return error;
        }
        if (gallery.Value!.Albums.FirstOrDefault(a => a.Id == albumId) is not { } album)
        {
            return AlbumNotFound(actorId, albumId);
        }
        if (NameTaken(gallery.Value, name!, exceptAlbumId: albumId) is { } taken)
        {
            return taken;
        }
        var result = await photos.RenameAlbumAsync(actorId, albumId, name!, ct);
        return result.Success
            ? ApiOutcome.Ok(new ActorAlbumItem(album.Id, name!.Trim(), album.PhotoCount))
            : ApiError.Unprocessable(result.ErrorMessage);
    }

    // The service compares the trimmed name exactly, as SQLite's = does.
    private static ApiError? NameTaken(ActorPhotoGalleryData gallery, string name, int? exceptAlbumId) =>
        gallery.Albums.FirstOrDefault(a => a.Id != exceptAlbumId && string.Equals(a.Name, name.Trim(), StringComparison.Ordinal)) is { } other
            ? ApiError.Conflict("The actor already has an album with this name.", new Dictionary<string, object?> { ["albumId"] = other.Id })
            : null;

    /// <summary>Deletes one of the actor's albums as the gallery's Delete Album does: the photos in it are deleted
    /// with it, files and all. The album as it was, with how many photos went with it.</summary>
    public static async Task<ApiOutcome<ActorAlbumItem>> DeleteAlbumAsync(int actorId, int albumId, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (gallery.Error is { } error)
        {
            return error;
        }
        if (gallery.Value!.Albums.FirstOrDefault(a => a.Id == albumId) is not { } album)
        {
            return AlbumNotFound(actorId, albumId);
        }
        var result = await photos.DeleteAlbumAsync(actorId, albumId, ct);
        return result.Success ? ApiOutcome.Ok(ApiMappers.ToActorAlbumItem(album)) : ApiError.Unprocessable(result.ErrorMessage);
    }

    /// <summary>Makes uploaded image bytes the actor's portrait, whole (no crop). They must be a JPEG, PNG or WebP
    /// within the upload size limit, as the portrait dialog takes. The actor afterwards.</summary>
    public static async Task<ApiOutcome<ActorDetail>> SetPortraitAsync(
        int actorId,
        byte[] imageBytes,
        IActorService actors,
        IActorImageCacheService images,
        ImageUploadSettings settings,
        string pathBase,
        CancellationToken ct)
    {
        if (await actors.GetByIdAsync(actorId, ct) is null)
        {
            return ApiError.ActorNotFound(actorId);
        }
        if (imageBytes.LongLength > settings.MaxSizeBytes)
        {
            return PortraitTooLarge(settings);
        }
        var check = ActorImageCacheService.CheckPortraitImage(imageBytes);
        return check.Success
            ? await SavePortraitAsync(actorId, imageBytes, actors, images, pathBase, ct)
            : ApiError.Unprocessable(check.ErrorMessage);
    }

    /// <summary>Makes the actor's portrait from an image fetched from <paramref name="url"/>, or from one of their
    /// gallery photos by <paramref name="photoId"/> (an animation or a clip gives its still), whole (no crop). Exactly
    /// one of the two. The actor afterwards.</summary>
    public static async Task<ApiOutcome<ActorDetail>> SetPortraitAsync(
        int actorId,
        string? url,
        int? photoId,
        IActorService actors,
        IActorPhotoService photos,
        IActorImageCacheService images,
        string pathBase,
        CancellationToken ct)
    {
        var hasUrl = !string.IsNullOrWhiteSpace(url);
        if (hasUrl == photoId.HasValue)
        {
            return ApiError.Invalid(hasUrl ? "photoId" : "url", hasUrl ? "Send url or photoId, not both." : "Send url or photoId.");
        }
        var gallery = await LoadGalleryAsync(actorId, actors, photos, ct);
        if (gallery.Error is { } error)
        {
            return error;
        }

        byte[] imageBytes;
        if (photoId is { } id)
        {
            if (gallery.Value!.Photos.All(p => p.Id != id))
            {
                return PhotoNotFound(actorId, id);
            }
            if (await photos.GetPhotoBytesAsync(actorId, id, ct) is not { } photoBytes)
            {
                return ApiError.Unprocessable("The photo's image file is missing.");
            }
            imageBytes = photoBytes;
        }
        else
        {
            var download = await images.DownloadImageFromUrlAsync(url!, ct);
            if (!download.Success || download.Bytes is not { } downloaded)
            {
                return ApiError.Unprocessable(download.ErrorMessage ?? "The image couldn't be downloaded.");
            }
            imageBytes = downloaded;
        }
        return await SavePortraitAsync(actorId, imageBytes, actors, images, pathBase, ct);
    }

    private static async Task<ApiOutcome<ActorDetail>> SavePortraitAsync(int actorId, byte[] imageBytes, IActorService actors, IActorImageCacheService images, string pathBase, CancellationToken ct)
    {
        try
        {
            var (thumbPath, _) = await images.SaveCustomImageAsync(actorId, imageBytes, cropRect: null, ct);
            if (thumbPath is null)
            {
                return ApiError.ActorNotFound(actorId);
            }
        }
        catch (InvalidOperationException)
        {
            // The converter throws this on bytes it can't decode; the portrait dialog shows it as a failed save. Any
            // other failure (disk, database) is the server's, so it isn't blamed on the image.
            return ApiError.Unprocessable("The image couldn't be made into a portrait.");
        }
        return await ApiActorOperations.GetDetailAsync(actorId, actors, pathBase, ct);
    }

    /// <summary>Removes the actor's uploaded portrait, as the portrait dialog's Revert to Library Photo does, so the
    /// picture from their movies' library folders or their metadata shows again. Without an uploaded portrait, nothing
    /// changes. The actor afterwards.</summary>
    public static async Task<ApiOutcome<ActorDetail>> ResetPortraitAsync(int actorId, IActorService actors, IActorImageCacheService images, string pathBase, CancellationToken ct)
    {
        if (await actors.GetByIdAsync(actorId, ct) is null)
        {
            return ApiError.ActorNotFound(actorId);
        }
        await images.DeleteCustomImageAsync(actorId, ct);
        return await ApiActorOperations.GetDetailAsync(actorId, actors, pathBase, ct);
    }
}
