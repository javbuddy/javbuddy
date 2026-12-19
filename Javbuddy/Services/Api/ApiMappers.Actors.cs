using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

// Actor and tag mapping (ApiActorContracts.cs, and the gallery in ApiActorPhotoContracts.cs). An actor's image is
// linked through /actor-image and a gallery photo through /actor-photo, never by its source path.
public static partial class ApiMappers
{
    public static ActorSummary ToActorSummary(ActorCardModel card, string pathBase) => new(
        card.Id,
        card.DisplayName,
        card.JapaneseNameKanji ?? card.JapaneseNameKana,
        card.IsFavorite,
        card.IsRetired,
        card.MovieCount,
        card.OwnedCount,
        card.HasImage ? ActorThumbUrl(pathBase, card.Id) : null,
        ActorWebUrl(pathBase, card.DisplayName));

    /// <summary>The profile from <paramref name="actor"/> (read with its aliases), the counts and image from its
    /// <paramref name="card"/>.</summary>
    public static ActorDetail ToActorDetail(Actor actor, ActorCardModel card, string pathBase) => new(
        actor.Id,
        actor.DisplayName,
        actor.FirstName,
        actor.LastName,
        actor.JapaneseNameKanji,
        actor.JapaneseNameKana,
        [.. actor.Aliases.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(a => new ActorAliasItem(a.Id, a.Name))],
        actor.IsFavorite,
        actor.IsRetired,
        actor.IsTransgender,
        actor.IsPlaceholder,
        DateOf(actor.BirthDate),
        card.Age,
        actor.HeightCm,
        actor.CupSize,
        actor.Bust,
        actor.Waist,
        actor.Hips,
        card.MovieCount,
        card.OwnedCount,
        card.MissingCount,
        Utc(actor.CreatedAt),
        card.HasImage ? ActorThumbUrl(pathBase, actor.Id) : null,
        ActorWebUrl(pathBase, actor.DisplayName),
        $"{ActorWebUrl(pathBase, actor.DisplayName)}/missing");

    public static ActorGallery ToActorGallery(int actorId, ActorPhotoGalleryData gallery, string pathBase) => new(
        actorId,
        [.. gallery.Albums.Select(ToActorAlbumItem)],
        [.. gallery.Photos.Select(p => ToActorPhotoItem(p, pathBase))]);

    public static ActorAlbumItem ToActorAlbumItem(ActorPhotoAlbumSummary album) => new(album.Id, album.Name, album.PhotoCount);

    public static ActorPhotoItem ToActorPhotoItem(ActorPhotoSummary photo, string pathBase) => new(
        photo.Id,
        photo.AlbumId,
        Utc(photo.UploadedAt),
        photo.AspectRatio,
        photo.MediaKind switch
        {
            ActorPhotoMediaKind.AnimatedImage => ActorPhotoKind.Animated,
            ActorPhotoMediaKind.Video => ActorPhotoKind.Video,
            _ => ActorPhotoKind.Still,
        },
        ActorPhotoUrl(pathBase, photo.Id, ActorImageCacheService.VariantThumb),
        ActorPhotoUrl(pathBase, photo.Id, ActorImageCacheService.VariantFull),
        photo.HasOriginal ? ActorPhotoUrl(pathBase, photo.Id, ActorPhotoService.VariantOriginal) : null);

    public static TagItem ToTagItem(TagListItem tag) => new(
        tag.Id,
        tag.Name,
        TagLabel.Format(tag.ParentTagName, tag.Name),
        tag.ParentTagId,
        tag.ParentTagName,
        tag.MovieCount,
        tag.SceneCount,
        tag.SubtagCount,
        tag.NeedsReview,
        Utc(tag.CreatedAt));

    public static TagTreeItem ToTagTreeItem(TagTreeNode node) => new(
        node.Id,
        node.Name,
        node.DirectMovieCount,
        node.TotalMovieCount,
        node.NeedsReview,
        Utc(node.CreatedAt),
        [.. node.Subtags.Select(s => new TagTreeItem(s.Id, s.Name, s.MovieCount, s.MovieCount, s.NeedsReview, Utc(s.CreatedAt), []))]);
}
