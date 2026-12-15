using System.Text.Json;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Tests.Services.Api;

public class ApiClipMappersTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static SceneTagItem Tag(int id, string name, string? parent = null) => new(id, name, parent);

    private static MovieClipsWithTags Clips()
    {
        var mei = new SceneActorItem(5, "Mei");
        var scene = new SceneItem(1, 1, "Intro", "Intro", 0, null, null)
        {
            Tags = [Tag(10, "Beach")],
            EffectiveActors = new EffectiveActors([mei], ActorSource.Explicit, null),
            ThumbVersion = 7,
            IsHiddenFromOverview = true,
        };
        var highlight = new HighlightItem(2, 1, "Highlight 1", null, 10, 20, true, 0)
        {
            EffectiveActors = new EffectiveActors([mei], ActorSource.Scene, "scene 1"),
            PreviewVersion = 9,
        };
        var apex = new ApexItem(3, 1, 15, [Tag(30, "Finish")]) { EffectiveActors = new EffectiveActors([mei], ActorSource.Highlight, "highlight 1") };
        return ClipTagSets.Resolve(new MovieClips([scene], [highlight], [apex]), [Tag(40, "Movie", "Genre") with { PropagatesDown = true }]);
    }

    [Fact]
    public void ToMovieClipList_MapsEachKind_WithPathBaseUrls()
    {
        var movie = new Movie { Id = 42, Code = "ABP-1", MetaTitle = "Title", MediaDurationSeconds = 600, LocalFileSizeBytes = 1 };

        var list = ApiMappers.ToMovieClipList(movie, Clips(), "/jb");

        var scene = Assert.Single(list.Scenes);
        Assert.Equal(ClipType.Scene, scene.Kind);
        Assert.Null(scene.EndSeconds);
        Assert.True(scene.IsHidden);
        Assert.Equal([new ClipTag(10, "Beach", "Beach", ClipTagSource.Own), new ClipTag(40, "Movie", "Genre › Movie", ClipTagSource.Inherited), new ClipTag(30, "Finish", "Finish", ClipTagSource.RolledUp)], scene.Tags);
        Assert.Equal([new ClipActor(5, "Mei")], scene.Actors);
        Assert.Equal(ClipActorSource.Own, scene.ActorsFrom);
        Assert.Equal("/jb/scene-image/1/thumb?v=7", scene.ThumbUrl);
        Assert.Null(scene.PreviewUrl);
        Assert.Equal("/jb/stream/movies/42", scene.StreamUrl);
        Assert.Equal("/jb/movies/ABP-1?scene=1", scene.WebUrl);

        var highlight = Assert.Single(list.Highlights);
        Assert.Equal((10d, 20d), (highlight.StartSeconds, highlight.EndSeconds!.Value));
        Assert.Equal(ClipActorSource.Scene, highlight.ActorsFrom);
        Assert.Equal("/jb/highlight-image/2/preview?v=9", highlight.PreviewUrl);
        Assert.Equal("/jb/movies/ABP-1?highlight=2", highlight.WebUrl);

        var apex = Assert.Single(list.Apexes);
        var (start, end) = ApexRanges.ClipFor(15, ApexWindow.Default, 600);
        Assert.Equal((start, end), (apex.StartSeconds, apex.EndSeconds!.Value));
        Assert.Equal(15, apex.ApexSeconds);
        Assert.Equal(ClipActorSource.Highlight, apex.ActorsFrom);
        Assert.Equal([ClipTagSource.Own, ClipTagSource.Inherited], apex.Tags.Select(t => t.Source));
    }

    [Fact]
    public void ToMovieClipList_AMovieWithoutLocalVideo_HasNoStreamUrl()
    {
        var list = ApiMappers.ToMovieClipList(new Movie { Id = 1, Code = "ABP-1" }, Clips(), "");

        Assert.All(list.Scenes.Concat(list.Highlights).Concat(list.Apexes), c => Assert.Null(c.StreamUrl));
    }

    [Fact]
    public void ToClipSummary_ApexCard_UsesTheGroupsRange_AndNamesItsLeader()
    {
        var card = new ApexWallCard(3, 42, "ABP-1", "Title", "2 apexes · Mei", 15, ["Mei"], [Tag(30, "Finish")], true, 4)
        {
            StartSeconds = 5,
            EndSeconds = 40,
            ThumbVersion = 2,
            HasLocalVideo = true,
            ActorItems = [new SceneActorItem(5, "Mei")],
            ActorsFrom = null,
            InheritedTags = [Tag(40, "Movie")],
        };

        var clip = ApiMappers.ToClipSummary(card, "");

        Assert.Equal((5d, 40d), (clip.StartSeconds, clip.EndSeconds!.Value));
        Assert.Equal(15, clip.ApexSeconds);
        Assert.Null(clip.ActorsFrom);
        Assert.Equal("/apex-image/3/thumb?v=2", clip.ThumbUrl);
        Assert.Equal("/apex-image/3/preview?v=4", clip.PreviewUrl);
        Assert.Equal("/stream/movies/42", clip.StreamUrl);
        Assert.Equal([ClipTagSource.Own, ClipTagSource.Inherited], clip.Tags.Select(t => t.Source));
        Assert.Equal(PlayerClip.FromApex(card).EditUrl, clip.WebUrl);
    }

    [Fact]
    public void ToClipSummary_SceneAndHighlightCards_LinkAsTheWallsPlayerDoes()
    {
        var scene = new SceneWallCard(1, 42, "ABP-1", "", "Scene 1", 0, 100, ["Mei"], [], false, null, null)
        {
            ImplicitTags = [new ImplicitTag(Tag(30, "Finish"), ["apex 1"])],
            ActorItems = [new SceneActorItem(5, "Mei")],
            ActorsFrom = ActorSource.Cast,
        };
        var highlight = new HighlightWallCard(2, 42, "ABP-1", "Title", "Highlight 1", 10, 20, [], [], true, 3, null);

        var sceneClip = ApiMappers.ToClipSummary(scene, "");
        var highlightClip = ApiMappers.ToClipSummary(highlight, "");

        Assert.Equal(PlayerClip.FromScene(scene).EditUrl, sceneClip.WebUrl);
        Assert.Equal(PlayerClip.FromHighlight(highlight).EditUrl, highlightClip.WebUrl);
        Assert.Null(sceneClip.MovieTitle);
        Assert.Null(sceneClip.StreamUrl);
        Assert.Equal(ClipActorSource.Cast, sceneClip.ActorsFrom);
        Assert.Equal(new ClipTag(30, "Finish", "Finish", ClipTagSource.RolledUp), Assert.Single(sceneClip.Tags));
        Assert.Equal("/highlight-image/2/thumb?v=3", highlightClip.ThumbUrl);
        Assert.Empty(highlightClip.Actors);
    }

    [Fact]
    public void ToClipOptions_TakesAnApexViewsTagsFromApexTags()
    {
        var options = new SceneWallOptions([new SceneWallOption(1, "Scene tag")], [new SceneWallOption(5, "Mei")], [], ActorAttributeOptions.None)
        {
            ApexTags = [new SceneWallOption(2, "Apex tag")],
            ActorTags = [new SceneWallOption(3, "Hair › Black")],
        };

        Assert.Equal([new NamedOption(1, "Scene tag")], ApiMappers.ToClipOptions(options, ClipType.Scene).Tags);
        Assert.Equal([new NamedOption(2, "Apex tag")], ApiMappers.ToClipOptions(options, ClipType.Apex).Tags);
        Assert.Equal([new NamedOption(3, "Hair › Black")], ApiMappers.ToClipOptions(options, ClipType.Apex).ActorTags);
        Assert.Equal([new NamedOption(5, "Mei")], ApiMappers.ToClipOptions(options, ClipType.Highlight).Actors);
    }

    [Fact]
    public void ClipSummary_SerializesKindsAndSourcesAsTheirNames()
    {
        var clip = ApiMappers.ToMovieClipList(new Movie { Id = 1, Code = "ABP-1" }, Clips(), "").Scenes[0];

        var json = JsonSerializer.Serialize(clip, WebJson);

        Assert.Contains("\"kind\":\"scene\"", json);
        Assert.Contains("\"actorsFrom\":\"own\"", json);
        Assert.Contains("\"source\":\"rolledUp\"", json);
    }
}
