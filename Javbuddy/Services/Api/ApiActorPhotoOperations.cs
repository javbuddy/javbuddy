using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;

namespace Javbuddy.Services.Api;

/// <summary>An actor's pictures: the photo gallery, its albums and the portrait, as the actor's page manages them. The
/// operations behind the REST <c>/actors/{id}/photos</c>, <c>/albums</c> and <c>/portrait</c> routes and the MCP
/// picture tools. An unknown actor, or a photo or album that isn't this actor's, is
/// <see cref="ApiErrorKind.NotFound"/>; an album name another of the actor's albums has is
/// <see cref="ApiErrorKind.Conflict"/> naming that album (<c>albumId</c>); an upload or a file in it over a size limit is
/// <see cref="ApiErrorKind.TooLarge"/>; one refused for another reason (not an image, too many files) or a URL that can't be
/// fetched is <see cref="ApiErrorKind.Unprocessable"/> with the reason. Everything here lives in Javbuddy's own data and
/// image cache: nothing in the media library is touched.</summary>
public static class ApiActorPhotoOperations
{
    /// <summary>The longest album name, as the gallery allows.</summary>
    public const int MaxAlbumNameLength = 100;

    public static ApiError PhotoNotFound(int actorId, int photoId) => ApiError.NotFound($"Actor {actorId} has no photo with the id {photoId}.");

    public static ApiError AlbumNotFound(int actorId, int albumId) => ApiError.NotFound($"Actor {actorId} has no album with the id {albumId}.");

    /// <summary>An uploaded portrait over the size limit, with the upload dialog's message.</summary>
    public static ApiError PortraitTooLarge(ImageUploadSettings settings) =>
        ApiError.TooLarge($"Image size exceeds {settings.MaxSizeMb} MB limit.");

    /// <summary>The largest photo upload request accepted when the batch and image limits work out to less, so a small
    /// batch limit still leaves room for a clip (which has no size limit of its own).</summary>
    public const long MinPhotosRequestLimit = 4L * 1024 * 1024 * 1024;

    /// <summary>Room for the multipart framing (boundaries, headers, the album id) around the uploaded files.</summary>
    public const long FormOverheadBytes = 1024 * 1024;

    /// <summary>The most a photo upload's request may hold: a full batch of images at the size limit, and at least
    /// <see cref="MinPhotosRequestLimit"/>. A clip counts toward it, though it isn't held to the image limit.</summary>
    public static long PhotosRequestLimit(ImageUploadSettings settings) =>
        Math.Max(settings.MaxBatchFiles * (decimal)settings.MaxSizeBytes, MinPhotosRequestLimit) is var bytes && bytes < long.MaxValue / 2
            ? (long)bytes + FormOverheadBytes
            : long.MaxValue / 2;

    public static ApiError PhotosTooLarge(ImageUploadSettings settings) =>
        ApiError.TooLarge($"The upload is too large: one request can hold at most {PhotosRequestLimit(settings) / (1024 * 1024)} MB. Send the files in smaller batches.");

    public static ApiError TooManyPhotos(ImageUploadSettings settings) =>
        ApiError.Unprocessable($"You can upload at most {settings.MaxBatchFiles} photos at a time.");

    /// <summary>Whether a photo upload of <paramref name="contentLength"/> bytes may be read at all: refused when it's
    /// over <see cref="PhotosRequestLimit"/>, or when the volume the form is buffered on has <paramref name="freeBytes"/>
    /// free, too little to hold it. An unknown length passes; the caller caps it with
    /// <see cref="UnknownLengthLimit"/>.</summary>
    public static ApiError? CheckUploadSize(long? contentLength, long freeBytes, ImageUploadSettings settings)
    {
        if (contentLength > PhotosRequestLimit(settings))
        {
            return PhotosTooLarge(settings);
        }
        return contentLength > Usable(freeBytes)
            ? NoSpaceForUpload()
            : null;
    }

    private static ApiError NoSpaceForUpload() =>
        ApiError.TooLarge("There isn't enough free space on the server to receive this upload.");

    /// <summary>Why reading an upload stopped at its size limit: the request limit, or for one that didn't say its length
    /// the free space, when <see cref="UnknownLengthLimit"/> was that.</summary>
    public static ApiError UploadCutOff(long? contentLength, long freeBytes, ImageUploadSettings settings) =>
        contentLength is null && UnknownLengthLimit(freeBytes, settings) < PhotosRequestLimit(settings)
            ? NoSpaceForUpload()
            : PhotosTooLarge(settings);

    /// <summary>The most to read of a photo upload that doesn't say its length: the request limit, or what the volume can
    /// hold when that's less.</summary>
    public static long UnknownLengthLimit(long freeBytes, ImageUploadSettings settings) =>
        Math.Min(PhotosRequestLimit(settings), Usable(freeBytes));

    // The same 5% DiskSpaceGuard leaves.
    private static long Usable(long freeBytes) => freeBytes - freeBytes / 20;

    /// <summary>Not found when there's no such actor, or when <paramref name="albumId"/> or <paramref name="photoId"/> is
    /// given and isn't one of theirs; else null.</summary>
    private static async Task<ApiError?> FindMissingAsync(int actorId, IActorService actors, IActorPhotoService photos, CancellationToken ct, int? albumId = null, int? photoId = null)
    {
        if (!await actors.ExistsAsync(actorId, ct))
        {
            return ApiError.ActorNotFound(actorId);
        }
        if (photoId is { } photo && !await photos.OwnsPhotoAsync(actorId, photo, ct))
        {
            return PhotoNotFound(actorId, photo);
        }
        return albumId is { } album && !await photos.OwnsAlbumAsync(actorId, album, ct) ? AlbumNotFound(actorId, album) : null;
    }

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
        // The service answers an empty gallery for an unknown actor.
        return await FindMissingAsync(actorId, actors, photos, ct) is { } missing
            ? missing
            : ApiOutcome.Ok(ApiMappers.ToActorGallery(actorId, await photos.GetGalleryAsync(actorId, ct), pathBase));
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
        return await FindMissingAsync(actorId, actors, photos, ct, albumId) is { } missing
            ? missing
            : await UploadAsync(actorId, items, albumId, photos, pathBase, ct);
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
        if (await FindMissingAsync(actorId, actors, photos, ct, albumId) is { } missing)
        {
            return missing;
        }
        var download = await images.DownloadImageFromUrlAsync(url, ct);
        if (!download.Success || download.Bytes is not { } bytes)
        {
            return ApiError.Unprocessable(download.ErrorMessage ?? "The image couldn't be downloaded.");
        }
        return await UploadAsync(actorId, [bytes], albumId, photos, pathBase, ct);
    }

    private static async Task<ApiOutcome<ActorPhotosAdded>> UploadAsync(
        int actorId,
        IReadOnlyList<ActorPhotoUploadItem> items,
        int? albumId,
        IActorPhotoService photos,
        string pathBase,
        CancellationToken ct)
    {
        var result = await photos.UploadAsync(actorId, items, albumId, null, ct);
        if (!result.Success)
        {
            return result is { IsTooLarge: true, ErrorMessage: { } message } ? ApiError.TooLarge(message) : ApiError.Unprocessable(result.ErrorMessage);
        }
        var added = await photos.GetPhotosAsync(actorId, result.PhotoIds, ct);
        return ApiOutcome.Ok(new ActorPhotosAdded([.. added.Select(p => ApiMappers.ToActorPhotoItem(p, pathBase))]));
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
        if (await FindMissingAsync(actorId, actors, photos, ct, albumId, photoId) is { } missing)
        {
            return missing;
        }
        var result = await photos.MovePhotoAsync(actorId, photoId, albumId, ct);
        if (!result.Success)
        {
            return ApiError.Unprocessable(result.ErrorMessage);
        }
        return (await photos.GetPhotosAsync(actorId, [photoId], ct)).FirstOrDefault() is { } moved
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
        if (!await photos.OwnsPhotoAsync(actorId, photoId, ct))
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
        if (await FindMissingAsync(actorId, actors, photos, ct) is { } missing)
        {
            return missing;
        }
        var albums = await photos.GetAlbumsAsync(actorId, ct);
        if (NameTaken(albums, name!, exceptAlbumId: null) is { } taken)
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
        if (await FindMissingAsync(actorId, actors, photos, ct) is { } missing)
        {
            return missing;
        }
        var albums = await photos.GetAlbumsAsync(actorId, ct);
        if (albums.FirstOrDefault(a => a.Id == albumId) is not { } album)
        {
            return AlbumNotFound(actorId, albumId);
        }
        if (NameTaken(albums, name!, exceptAlbumId: albumId) is { } taken)
        {
            return taken;
        }
        var result = await photos.RenameAlbumAsync(actorId, albumId, name!, ct);
        return result.Success
            ? ApiOutcome.Ok(new ActorAlbumItem(album.Id, name!.Trim(), album.PhotoCount))
            : ApiError.Unprocessable(result.ErrorMessage);
    }

    // The service compares the trimmed name exactly, as SQLite's = does.
    private static ApiError? NameTaken(IReadOnlyList<ActorPhotoAlbumSummary> albums, string name, int? exceptAlbumId) =>
        albums.FirstOrDefault(a => a.Id != exceptAlbumId && string.Equals(a.Name, name.Trim(), StringComparison.Ordinal)) is { } other
            ? ApiError.Conflict("The actor already has an album with this name.", new Dictionary<string, object?> { ["albumId"] = other.Id })
            : null;

    /// <summary>Deletes one of the actor's albums as the gallery's Delete Album does: the photos in it are deleted
    /// with it, files and all. The album as it was, with how many photos went with it.</summary>
    public static async Task<ApiOutcome<ActorAlbumItem>> DeleteAlbumAsync(int actorId, int albumId, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        if (await FindMissingAsync(actorId, actors, photos, ct) is { } missing)
        {
            return missing;
        }
        var albums = await photos.GetAlbumsAsync(actorId, ct);
        if (albums.FirstOrDefault(a => a.Id == albumId) is not { } album)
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
        if (!await actors.ExistsAsync(actorId, ct))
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
        if (await FindMissingAsync(actorId, actors, photos, ct, photoId: photoId) is { } missing)
        {
            return missing;
        }

        byte[] imageBytes;
        if (photoId is { } id)
        {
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
        if (!await actors.ExistsAsync(actorId, ct))
        {
            return ApiError.ActorNotFound(actorId);
        }
        await images.DeleteCustomImageAsync(actorId, ct);
        return await ApiActorOperations.GetDetailAsync(actorId, actors, pathBase, ct);
    }
}
