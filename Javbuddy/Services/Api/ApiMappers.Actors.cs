using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

// Actor and tag mapping (ApiActorContracts.cs, and the gallery in ApiActorPhotoContracts.cs). An actor's image is
// linked through /actor-image and a gallery photo through /actor-photo, never by its source path.
public static partial class ApiMappers
{
    public static ActorSummary ToActorSummary(ActorCardModel card) => new(
        card.Id,
        card.DisplayName,
        card.JapaneseNameKanji ?? card.JapaneseNameKana,
        card.IsFavorite,
        card.IsRetired,
        card.MovieCount,
        card.OwnedCount,
        card.HasImage ? ActorThumbUrl(card.Id) : null,
        ActorWebUrl(card.DisplayName));

    /// <summary>The profile from <paramref name="actor"/> (read with its aliases), the counts and image from its
    /// <paramref name="card"/>.</summary>
    public static ActorDetail ToActorDetail(Actor actor, ActorCardModel card) => new(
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
        card.HasImage ? ActorThumbUrl(actor.Id) : null,
        card.HasUploadedPortrait,
        ActorWebUrl(actor.DisplayName),
        $"{ActorWebUrl(actor.DisplayName)}/missing");

    public static ActorGallery ToActorGallery(int actorId, ActorPhotoGalleryData gallery) => new(
        actorId,
        [.. gallery.Albums.Select(ToActorAlbumItem)],
        [.. gallery.Photos.Select(p => ToActorPhotoItem(p))]);

    public static ActorAlbumItem ToActorAlbumItem(ActorPhotoAlbumSummary album) => new(album.Id, album.Name, album.PhotoCount);

    public static ActorPhotoItem ToActorPhotoItem(ActorPhotoSummary photo) => new(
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
        ActorPhotoUrl(photo.Id, ActorImageCacheService.VariantThumb),
        ActorPhotoUrl(photo.Id, ActorImageCacheService.VariantFull),
        photo.HasOriginal ? ActorPhotoUrl(photo.Id, ActorPhotoService.VariantOriginal) : null);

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

    /// <summary>A tag that was ignored or deleted, with the movies that had it themselves.</summary>
    public static TagTakenOffItem ToTagTakenOffItem(TagTakenOff tag) => ToMergedTagItem(tag) with { MovieIds = tag.OwnMovieIds };

    /// <summary>A tag that was merged away: without the movies, which have the target now.</summary>
    public static TagTakenOffItem ToMergedTagItem(TagTakenOff tag) => new(tag.Id, tag.Name, tag.MovieCount, tag.SceneCount);

    public static TagMergeResult ToTagMergeResult(TagItem target, TagTakenOff merged) => new(
        target.Id,
        target.Name,
        target.Label,
        target.ParentTagId,
        target.ParentName,
        target.MovieCount,
        target.SceneCount,
        target.SubtagCount,
        target.NeedsReview,
        target.AddedAt,
        ToMergedTagItem(merged));

    public static ActorTagItem ToActorTagItem(TagListItem tag) => new(
        tag.Id,
        tag.Name,
        TagLabel.Format(tag.ParentTagName, tag.Name),
        tag.ParentTagId,
        tag.ParentTagName,
        tag.MovieCount,
        tag.SubtagCount,
        Utc(tag.CreatedAt));

    public static TagRuleItem ToTagRuleItem(TagRuleRow rule) => new(
        rule.Target is null ? TagRuleKind.Ignored : TagRuleKind.Replacement,
        rule.Id,
        rule.Value,
        ToTagRuleMatchMode(rule.MatchMode),
        rule.Target?.TagId,
        rule.Target is { } target ? TagLabel.Format(target.ParentName, target.Name) : null);

    public static TagRuleMatchMode ToTagRuleMatchMode(TagMatchMode mode) => mode switch
    {
        TagMatchMode.Exact => TagRuleMatchMode.Exact,
        _ => TagRuleMatchMode.CaseInsensitive,
    };

    public static TagTreeItem ToTagTreeItem(TagTreeNode node) => new(
        node.Id,
        node.Name,
        node.DirectMovieCount,
        node.TotalMovieCount,
        node.NeedsReview,
        Utc(node.CreatedAt),
        [.. node.Subtags.Select(s => new TagTreeItem(s.Id, s.Name, s.MovieCount, s.MovieCount, s.NeedsReview, Utc(s.CreatedAt), []))]);
}
