using System.Text.Json.Serialization;

namespace Javbuddy.Services.Api;

// The /api/v1/actors/{id} picture contracts: the photo gallery, its albums and the portrait (see ApiContracts.cs for
// the conventions). Each image is linked through /actor-photo or /actor-image, never by where it's stored. A request
// field the route needs is nullable here so that leaving it out is a 400 ValidationProblem rather than a silent
// default.

/// <summary>GET /actors/{id}/photos: the actor's albums by name and their photos, newest first.</summary>
public sealed record ActorGallery(int ActorId, IReadOnlyList<ActorAlbumItem> Albums, IReadOnlyList<ActorPhotoItem> Photos);

/// <summary>One of an actor's photo albums, with how many photos it holds.</summary>
public sealed record ActorAlbumItem(int Id, string Name, int PhotoCount);

/// <summary>What an actor photo is: a still image, an animated GIF or WebP, or a short MP4 or WebM clip.</summary>
[JsonConverter(typeof(ApiEnumConverter<ActorPhotoKind>))]
public enum ActorPhotoKind
{
    [JsonStringEnumMemberName("still")] Still,
    [JsonStringEnumMemberName("animated")] Animated,
    [JsonStringEnumMemberName("video")] Video,
}

/// <summary>One photo in an actor's gallery. <c>albumId</c> is null for a photo in no album. <c>aspectRatio</c> is
/// width / height. <c>thumbUrl</c> and <c>fullUrl</c> are WebP stills (an animation's first frame, a clip's poster
/// frame); <c>originalUrl</c>, when Javbuddy kept the uploaded file, serves it as uploaded (the animation or the
/// clip itself).</summary>
public sealed record ActorPhotoItem(
    int Id,
    int? AlbumId,
    DateTime UploadedAt,
    double AspectRatio,
    ActorPhotoKind Kind,
    string ThumbUrl,
    string FullUrl,
    string? OriginalUrl);

/// <summary>POST /actors/{id}/photos: the photos this call added, in the gallery's order (newest first).</summary>
public sealed record ActorPhotosAdded(IReadOnlyList<ActorPhotoItem> Photos);

/// <summary>POST /actors/{id}/photos as JSON: one image fetched from <c>url</c> (a JPEG, PNG or WebP), into the album
/// <c>albumId</c> when given.</summary>
public sealed record ActorPhotoUrlRequest([ApiNotNull] string? Url, int? AlbumId = null);

/// <summary>PATCH /actors/{id}/photos/{photoId} (this record documents the body; the route reads it field by field):
/// <c>albumId</c> moves the photo into that album of the actor's, or <c>null</c> out of any album. It's
/// required.</summary>
public sealed record ActorPhotoMoveRequest(int? AlbumId);

/// <summary>POST /actors/{id}/albums and PATCH /actors/{id}/albums/{albumId}: the album's name (at most 100
/// characters, unique among the actor's albums).</summary>
public sealed record ActorAlbumRequest([ApiNotNull, ApiLimits(Max = ApiActorPhotoOperations.MaxAlbumNameLength)] string? Name);

/// <summary>PUT /actors/{id}/portrait as JSON: the image to make the actor's portrait, either fetched from
/// <c>url</c> (a JPEG, PNG or WebP) or one of the actor's gallery photos by <c>photoId</c> (an animation or a clip
/// gives its still). Send one of the two.</summary>
public sealed record ActorPortraitRequest(string? Url = null, int? PhotoId = null);
