using Javbuddy.Services.SceneRemoval;

namespace Javbuddy.Tests.Services.SceneRemoval;

public class SceneKeepChoicesTests
{
    private const int Hana = 1, Sora = 2, Outdoor = 5, Everywhere = 6;

    private static readonly Dictionary<int, string> Cast = new() { [Hana] = "Hana", [Sora] = "Sora" };
    private static readonly Dictionary<int, SceneKeepTag> Tags = new() { [Outdoor] = new("Outdoor"), [Everywhere] = new("Everywhere") };
    private static readonly SceneRemovalPart[] Parts =
        [new(null, "No scene", 0, 20), new(1, "a", 20, 50), new(2, "b", 50, 80), new(3, "unset", 80, 100), new(4, "c", 100, 130)];

    private static SceneKeepClip Clip(double start, double end, bool favorite = false, int[]? actors = null, int[]? tags = null) => new(start, end, favorite, actors ?? [], tags ?? []);

    private static readonly Dictionary<int, SceneKeepClip> Scenes = new()
    {
        [1] = Clip(20, 50, actors: [Hana], tags: [Everywhere]),
        [2] = Clip(50, 80, actors: [Sora], tags: [Everywhere, Outdoor]),
        [3] = Clip(80, 100, tags: [Everywhere]),
        [4] = Clip(100, 130, favorite: true, actors: [Sora], tags: [Everywhere]),
    };

    private static string[] Removed(SceneKeepChoices keep, params string[] picked) =>
        [.. keep.Preselect(Parts, [.. keep.Choices.Where(c => picked.Contains(c.Label))]).Remove.Select(p => p.Title)];

    [Fact]
    public void Choices_LeaveOutWhatNoSceneOrEverySceneHas()
    {
        var keep = SceneKeepChoices.Compute(Scenes, [], Cast, Tags);

        Assert.Equal(["Sora 2", "Hana 1", "Favorites 1", "Outdoor 1"], keep.Choices.Select(c => $"{c.Label} {c.SceneIds.Count}"));
    }

    [Fact]
    public void Preselect_RemovesScenesMatchingNoneOfThePicked_ButNeverGaps()
    {
        var keep = SceneKeepChoices.Compute(Scenes, [], Cast, Tags);

        Assert.Empty(Removed(keep));
        Assert.Equal(["a", "b", "unset"], Removed(keep, "Favorites"));
        Assert.Equal(["a", "unset"], Removed(keep, "Favorites", "Outdoor"));
    }

    [Fact]
    public void Preselect_ByActor_KeepsScenesWhoseActorsArentSet_AndCountsThem()
    {
        var keep = SceneKeepChoices.Compute(Scenes, [], Cast, Tags);

        var (remove, withoutActors) = keep.Preselect(Parts, [keep.Choices.Single(c => c.Label == "Hana")]);

        Assert.Equal(["b", "c"], remove.Select(p => p.Title));
        Assert.Equal(1, withoutActors);
    }

    [Fact]
    public void WhatHighlightsAndApexesHave_CountsForTheirScene()
    {
        // The highlight reaches from scene 1 into 2 and ends where 3 starts; the apex is on the boundary, so in scene 4.
        var keep = SceneKeepChoices.Compute(Scenes, [Clip(45, 80, actors: [Hana]), Clip(100, 100, favorite: true, actors: [Hana])], Cast, Tags);

        Assert.Equal([1, 2, 4], keep.Choices.Single(c => c.Label == "Hana").SceneIds.Order());
        Assert.Equal([1, 2, 4], keep.Choices.Single(c => c.Kind == SceneKeepKind.Marked).SceneIds.Order());
        Assert.Equal([4], keep.Choices.Single(c => c.Kind == SceneKeepKind.Favorites).SceneIds);
    }

    [Fact]
    public void ParentTag_AlsoKeepsScenesWithOnlyASubtag()
    {
        const int Beach = 7;
        var scenes = new Dictionary<int, SceneKeepClip>(Scenes) { [1] = Clip(20, 50, tags: [Beach]) };
        var tags = new Dictionary<int, SceneKeepTag>(Tags) { [Beach] = new("Beach", Outdoor) };

        var keep = SceneKeepChoices.Compute(scenes, [Clip(110, 110, tags: [Beach])], Cast, tags);

        Assert.Equal(["unset"], Removed(keep, "Outdoor"));
        Assert.Equal(["b", "unset"], Removed(keep, "Beach"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Actors_AreOnlyOfferedWhenThereIsAChoice(bool onlyOneInCast)
    {
        var scenes = Scenes.ToDictionary(s => s.Key, s => onlyOneInCast ? s.Value : s.Value with { ActorIds = [] });
        var cast = onlyOneInCast ? new Dictionary<int, string> { [Hana] = "Hana" } : Cast;

        Assert.False(SceneKeepChoices.Compute(scenes, [], cast, Tags).ByActor);
    }
}
