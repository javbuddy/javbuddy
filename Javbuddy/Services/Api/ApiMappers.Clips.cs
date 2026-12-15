using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

// Clip mapping (ApiClipContracts.cs): a movie's clips from IMovieClipService, and the Scenes wall's cards from
// ISceneWallQueryService. Media URLs are the app's own /scene-image, /highlight-image and /apex-image routes.
public static partial class ApiMappers
{
    /// <summary>A movie's clips with their tags resolved (<see cref="IMovieClipService.GetClipsWithTagsAsync"/>).
    /// <paramref name="movie"/> gives the code, title, duration (for an apex's range) and whether it can stream.</summary>
    public static MovieClipList ToMovieClipList(Movie movie, MovieClipsWithTags clips, string pathBase)
    {
        var code = movie.Code ?? "";
        var title = TitleOf(movie);
        var stream = movie.HasLocalVideo ? MovieStreamUrl(pathBase, movie.Id) : null;
        return new MovieClipList(
            movie.Id,
            code,
            [.. clips.Clips.Scenes.Select(s => new ClipSummary(
                ClipType.Scene, s.Id, movie.Id, code, title, s.DisplayTitle,
                s.StartSeconds, s.EffectiveEndSeconds, null,
                s.IsFavorite, s.IsHiddenFromOverview,
                ToClipTags(clips.SceneTags.GetValueOrDefault(s.Id)),
                ToClipActors(s.EffectiveActors.Actors), ToClipActorSource(s.EffectiveActors.Source),
                ClipMediaUrl(pathBase, ClipType.Scene, s.Id, "thumb", s.ThumbVersion),
                ClipMediaUrl(pathBase, ClipType.Scene, s.Id, "preview", s.PreviewVersion),
                stream,
                ClipWebUrl(pathBase, ClipType.Scene, code, s.Id, s.StartSeconds)))],
            [.. clips.Clips.Highlights.Select(h => new ClipSummary(
                ClipType.Highlight, h.Id, movie.Id, code, title, h.DisplayTitle,
                h.StartSeconds, h.EndSeconds, null,
                h.IsFavorite, false,
                ToClipTags(clips.HighlightTags.GetValueOrDefault(h.Id)),
                ToClipActors(h.EffectiveActors.Actors), ToClipActorSource(h.EffectiveActors.Source),
                ClipMediaUrl(pathBase, ClipType.Highlight, h.Id, "thumb", h.ThumbVersion),
                ClipMediaUrl(pathBase, ClipType.Highlight, h.Id, "preview", h.PreviewVersion),
                stream,
                ClipWebUrl(pathBase, ClipType.Highlight, code, h.Id, h.StartSeconds)))],
            [.. clips.Clips.Apexes.Select(a =>
            {
                var (start, end) = ApexRanges.ClipFor(a.Seconds, a.Window, movie.MediaDurationSeconds);
                return new ClipSummary(
                    ClipType.Apex, a.Id, movie.Id, code, title, a.DisplayLabel,
                    start, end, a.Seconds,
                    a.IsFavorite, false,
                    ToClipTags(clips.ApexTags.GetValueOrDefault(a.Id)),
                    ToClipActors(a.EffectiveActors.Actors), ToClipActorSource(a.EffectiveActors.Source),
                    ClipMediaUrl(pathBase, ClipType.Apex, a.Id, "thumb", a.ThumbVersion),
                    ClipMediaUrl(pathBase, ClipType.Apex, a.Id, "preview", a.PreviewVersion),
                    stream,
                    ClipWebUrl(pathBase, ClipType.Apex, code, a.Id, start));
            })]);
    }

    /// <summary>A Scenes wall scene card. The wall leaves hidden scenes out, so none is hidden.</summary>
    public static ClipSummary ToClipSummary(SceneWallCard card, string pathBase) => new(
        ClipType.Scene, card.SceneId, card.MovieId, card.Code, NullIfBlank(card.MovieTitle), card.DisplayTitle,
        card.StartSeconds, card.EffectiveEndSeconds, null,
        card.IsFavorite, false,
        ToClipTags(new ClipTagSet(card.Tags, card.InheritedTags, [.. card.ImplicitTags.Select(t => t.Tag)])),
        ToClipActors(card.ActorItems), ToClipActorSource(card.ActorsFrom),
        ClipMediaUrl(pathBase, ClipType.Scene, card.SceneId, "thumb", card.ThumbVersion),
        ClipMediaUrl(pathBase, ClipType.Scene, card.SceneId, "preview", card.PreviewVersion),
        card.HasLocalVideo ? MovieStreamUrl(pathBase, card.MovieId) : null,
        ClipWebUrl(pathBase, ClipType.Scene, card.Code, card.SceneId, card.StartSeconds));

    public static ClipSummary ToClipSummary(HighlightWallCard card, string pathBase) => new(
        ClipType.Highlight, card.HighlightId, card.MovieId, card.Code, NullIfBlank(card.MovieTitle), card.DisplayTitle,
        card.StartSeconds, card.EndSeconds, null,
        card.IsFavorite, false,
        ToClipTags(new ClipTagSet(card.Tags, card.InheritedTags, [.. card.ImplicitTags.Select(t => t.Tag)])),
        ToClipActors(card.ActorItems), ToClipActorSource(card.ActorsFrom),
        ClipMediaUrl(pathBase, ClipType.Highlight, card.HighlightId, "thumb", card.ThumbVersion),
        ClipMediaUrl(pathBase, ClipType.Highlight, card.HighlightId, "preview", card.PreviewVersion),
        card.HasLocalVideo ? MovieStreamUrl(pathBase, card.MovieId) : null,
        ClipWebUrl(pathBase, ClipType.Highlight, card.Code, card.HighlightId, card.StartSeconds));

    /// <summary>A Scenes wall apex card: a single apex, or a group of overlapping ones played as one range, named by
    /// its earliest apex (<c>id</c>, <c>apexSeconds</c>).</summary>
    public static ClipSummary ToClipSummary(ApexWallCard card, string pathBase)
    {
        var (start, end) = card is { StartSeconds: { } s, EndSeconds: { } e }
            ? (s, e)
            : ApexRanges.ClipFor(card.Seconds, card.Window, card.DurationSeconds);
        return new ClipSummary(
            ClipType.Apex, card.ApexId, card.MovieId, card.Code, NullIfBlank(card.MovieTitle), card.DisplayTitle,
            start, end, card.Seconds,
            card.IsFavorite, false,
            ToClipTags(new ClipTagSet(card.Tags, card.InheritedTags, [])),
            ToClipActors(card.ActorItems), ToClipActorSource(card.ActorsFrom),
            ClipMediaUrl(pathBase, ClipType.Apex, card.ApexId, "thumb", card.ThumbVersion),
            ClipMediaUrl(pathBase, ClipType.Apex, card.ApexId, "preview", card.PreviewVersion),
            card.HasLocalVideo ? MovieStreamUrl(pathBase, card.MovieId) : null,
            ClipWebUrl(pathBase, ClipType.Apex, card.Code, card.ApexId, start));
    }

    /// <summary>For an apex, the wall keeps its tags in <c>ApexTags</c> rather than <c>Tags</c>.</summary>
    public static ClipOptions ToClipOptions(SceneWallOptions options, ClipType kind) => new(
        [.. (kind == ClipType.Apex ? options.ApexTags : options.Tags).Select(o => new NamedOption(o.Id, o.Name))],
        [.. options.ActorTags.Select(o => new NamedOption(o.Id, o.Name))],
        [.. options.Actors.Select(o => new NamedOption(o.Id, o.Name))]);

    /// <summary>Own tags, then inherited, then rolled up, each in the order the service gives.</summary>
    public static IReadOnlyList<ClipTag> ToClipTags(ClipTagSet? tags) => tags is null
        ? []
        : [.. tags.Own.Select(t => ToClipTag(t, ClipTagSource.Own)),
            .. tags.Inherited.Select(t => ToClipTag(t, ClipTagSource.Inherited)),
            .. tags.RolledUp.Select(t => ToClipTag(t, ClipTagSource.RolledUp))];

    private static ClipTag ToClipTag(SceneTagItem tag, ClipTagSource source) =>
        new(tag.TagId, tag.Name, TagLabel.Format(tag.ParentName, tag.Name), source);

    private static IReadOnlyList<ClipActor> ToClipActors(IEnumerable<SceneActorItem> actors) =>
        [.. actors.Select(a => new ClipActor(a.ActorId, a.Name))];

    public static ClipActorSource? ToClipActorSource(ActorSource? source) => source switch
    {
        ActorSource.Explicit => ClipActorSource.Own,
        ActorSource.Scene => ClipActorSource.Scene,
        ActorSource.Highlight => ClipActorSource.Highlight,
        ActorSource.Cast => ClipActorSource.Cast,
        _ => null,
    };

    /// <summary>A clip's screenshot (<c>thumb</c>) or animated preview (<c>preview</c>), null while there's none; the
    /// version makes a regenerated one a new URL, as on Movie Detail.</summary>
    public static string? ClipMediaUrl(string pathBase, ClipType kind, int id, string variant, long? version)
    {
        if (version is not { } v) return null;
        var route = kind switch
        {
            ClipType.Highlight => "highlight-image",
            ClipType.Apex => "apex-image",
            _ => "scene-image",
        };
        return $"{pathBase}/{route}/{id}/{variant}?v={v}";
    }

    /// <summary>Movie Detail opened on the clip, as the Scenes wall's player links it: a scene or highlight by id, an
    /// apex (which has no link of its own) by its clip's start time.</summary>
    public static string ClipWebUrl(string pathBase, ClipType kind, string code, int id, double startSeconds) => kind switch
    {
        ClipType.Apex => $"{MovieWebUrl(pathBase, code)}?t={startSeconds.ToString("0.###", CultureInfo.InvariantCulture)}",
        ClipType.Highlight => $"{MovieWebUrl(pathBase, code)}?highlight={id}",
        _ => $"{MovieWebUrl(pathBase, code)}?scene={id}",
    };

    public static string MovieStreamUrl(string pathBase, int movieId) => $"{pathBase}{MovieStreamService.StreamUrl(movieId)}";

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
