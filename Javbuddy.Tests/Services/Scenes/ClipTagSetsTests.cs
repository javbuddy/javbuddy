using Javbuddy.Services.Scenes;

namespace Javbuddy.Tests.Services.Scenes;

public class ClipTagSetsTests
{
    private static SceneTagItem Tag(int id, string name, bool passesDown = false) => new(id, name, null) { PropagatesDown = passesDown };

    private static IEnumerable<string> Names(IEnumerable<SceneTagItem> tags) => tags.Select(t => t.Name);

    // A scene [0, 100) holding a highlight [10, 20) holding an apex at 15; the movie passes "Movie" down.
    private static MovieClips Clips(
        IReadOnlyList<SceneTagItem>? sceneTags = null,
        IReadOnlyList<SceneTagItem>? highlightTags = null,
        IReadOnlyList<SceneTagItem>? apexTags = null,
        IReadOnlySet<int>? highlightExcludes = null) => new(
        [new SceneItem(1, 1, "Scene 1", null, 0, 100, 100) { Tags = sceneTags ?? [] }],
        [new HighlightItem(2, 1, "Highlight 1", null, 10, 20, false, 0) { Tags = highlightTags ?? [], ExcludedTagIds = highlightExcludes ?? new HashSet<int>() }],
        [new ApexItem(3, 1, 15, apexTags ?? [])]);

    private static readonly SceneTagItem[] MovieTags = [Tag(100, "Movie", passesDown: true)];

    [Fact]
    public void Resolve_SplitsOwnInheritedAndRolledUp()
    {
        var resolved = ClipTagSets.Resolve(
            Clips(sceneTags: [Tag(1, "Beach", passesDown: true)], highlightTags: [Tag(2, "Kiss")], apexTags: [Tag(3, "Finish")]),
            MovieTags);

        var scene = resolved.SceneTags[1];
        Assert.Equal(["Beach"], Names(scene.Own));
        Assert.Equal(["Movie"], Names(scene.Inherited));
        Assert.Equal(["Finish", "Kiss"], Names(scene.RolledUp).Order());

        var highlight = resolved.HighlightTags[2];
        Assert.Equal(["Kiss"], Names(highlight.Own));
        Assert.Equal(["Beach", "Movie"], Names(highlight.Inherited).Order());
        Assert.Equal(["Finish"], Names(highlight.RolledUp));

        var apex = resolved.ApexTags[3];
        Assert.Equal(["Finish"], Names(apex.Own));
        Assert.Equal(["Beach", "Movie"], Names(apex.Inherited).Order());
        Assert.Empty(apex.RolledUp);
    }

    [Fact]
    public void Resolve_AnOwnTag_IsNotAlsoInheritedOrRolledUp()
    {
        var resolved = ClipTagSets.Resolve(Clips(sceneTags: [Tag(100, "Movie"), Tag(3, "Finish")], apexTags: [Tag(3, "Finish")]), MovieTags);

        var scene = resolved.SceneTags[1];
        Assert.Equal(["Movie", "Finish"], Names(scene.Own));
        Assert.Empty(scene.Inherited);
        Assert.Empty(scene.RolledUp);
    }

    [Fact]
    public void Resolve_AnInheritedTag_IsNotAlsoRolledUp()
    {
        var resolved = ClipTagSets.Resolve(Clips(apexTags: [Tag(100, "Movie")]), MovieTags);

        Assert.Equal(["Movie"], Names(resolved.SceneTags[1].Inherited));
        Assert.Empty(resolved.SceneTags[1].RolledUp);
    }

    [Fact]
    public void Resolve_AnExcludedInheritedTag_IsLeftOut_ButStillRollsUpFromInside()
    {
        var excluded = ClipTagSets.Resolve(Clips(highlightExcludes: new HashSet<int> { 100 }), MovieTags);
        Assert.Empty(excluded.HighlightTags[2].Inherited);

        var rolledUp = ClipTagSets.Resolve(Clips(apexTags: [Tag(100, "Movie")], highlightExcludes: new HashSet<int> { 100 }), MovieTags);
        Assert.Empty(rolledUp.HighlightTags[2].Inherited);
        Assert.Equal(["Movie"], Names(rolledUp.HighlightTags[2].RolledUp));
    }
}
