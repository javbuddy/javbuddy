using System.Text.Json;
using Javbuddy.Components.Pages.MovieScenesSections;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Tests.Components.Pages.MovieScenesSections;

public class SceneWallFilterStateTests
{
    private static readonly SceneWallOptions Offered = new(
        [new(5, "Rough"), new(6, "Soft")], [new(7, "Aika")], ["S1"], new ActorAttributeOptions { CupSizes = ["D", "E"], Height = new RangeBounds(150, 170) })
    {
        ApexTags = [new(9, "Squirt")],
        ActorTags = [new(11, "Blonde")],
        Watched = new(new(0, 9), null),
    };

    private static readonly ScenesViewState Everything = new(
        [5, 6, 50], [7, 70], ["S1", "S2"], true, "bath", SceneWallSort.Plays, true,
        new ActorAttributeSelection { CupSizes = ["E", "K"], Height = new IntRange(155, null) }, true, [9, 90], [11, 110], true, true, true,
        [MovieContentType.Uncensored], true, new WatchedSelection { Plays = new(3, 50) });

    private static SceneWallFilterState Restored(ScenesViewState state, SceneWallOptions? options = null, ExistingFilterIds? existing = null)
    {
        var filter = new SceneWallFilterState { Options = options };
        filter.Apply(state, existing);
        return filter;
    }

    private static string Json(ScenesViewState state) => JsonSerializer.Serialize(state);

    [Fact]
    public void ViewState_RoundTripsTheSelection_AlsoWhatTheViewDoesNotOffer()
    {
        var filter = Restored(Everything, Offered);

        Assert.Equal(Json(Everything), Json(filter.ToViewState()));
        Assert.Equal("bath", filter.TypedText);
    }

    [Fact]
    public void ToFilter_AppliesOnlyWhatTheViewOffers()
    {
        var applied = Restored(Everything, Offered).ToFilter(WallView.Scenes);

        Assert.Equal([5, 6], applied.TagIds);
        Assert.Equal([7], applied.ActorIds);
        Assert.Equal(["S1"], applied.Studios);
        Assert.Equal([9], applied.ApexTagIds);
        Assert.Equal([11], applied.ActorTagIds);
        Assert.Equal([MovieContentType.Uncensored], applied.ContentTypes);
        Assert.Equal(["E"], applied.ActorAttributes!.CupSizes);
        Assert.Equal(new WatchedSelection { Plays = new(3) }, applied.Watched);
        Assert.Equal((true, true, true, true, "bath"), (applied.FavoritesOnly, applied.IncludeHidden, applied.ApexOnly, applied.NeverWatched, applied.Text));
        Assert.Equal((true, true, true), (applied.MatchAllTags, applied.MatchAllActorTags, applied.MatchAllApexTags));
    }

    [Theory]
    [InlineData(WallView.Scenes, true, true, 2)]
    [InlineData(WallView.Highlights, false, true, 1)]
    [InlineData(WallView.Apexes, false, false, 0)]
    public void ShowHiddenAndApexOnly_CountAndApplyOnlyInTheViewsThatOfferThem(WallView view, bool hidden, bool apexOnly, int count)
    {
        var filter = new SceneWallFilterState { Options = Offered, ShowHidden = true, ApexOnly = true };

        Assert.Equal((hidden, apexOnly), (filter.ToFilter(view).IncludeHidden, filter.ToFilter(view).ApexOnly));
        Assert.Equal((count, count > 0), (filter.ActiveFilterCount(view), filter.HasFilters(view)));
    }

    [Fact]
    public void Text_IsAFilter_ButNotCounted_AndOnlyOnceTypingPaused()
    {
        var filter = new SceneWallFilterState { TypedText = "abc" };
        Assert.False(filter.HasFilters(WallView.Scenes));
        Assert.Null(filter.ToFilter(WallView.Scenes).Text);

        filter.Text = " abc ";
        Assert.Equal((0, true, "abc"), (filter.ActiveFilterCount(WallView.Scenes), filter.HasFilters(WallView.Scenes), filter.ToFilter(WallView.Scenes).Text));

        filter.Text = "  ";
        Assert.False(filter.HasFilters(WallView.Scenes));
        Assert.Null(filter.ToFilter(WallView.Scenes).Text);
    }

    [Fact]
    public void BeforeTheOptionsLoad_NoSelectionFromThemApplies()
    {
        var applied = Restored(Everything).ToFilter(WallView.Scenes);

        Assert.Null(applied.TagIds);
        Assert.Null(applied.Studios);
        Assert.Null(applied.ActorAttributes);
        Assert.Null(applied.Watched);
    }

    [Fact]
    public void Apply_DropsTagsAndActorsThatAreGone_AndKeepsThemWithoutAnAnswer()
    {
        var state = new ScenesViewState([5, 6, 50], [7, 70], ["Gone"], ApexTagIds: [9], ActorTagIds: [50], MatchAllTags: true);

        var known = Restored(state, existing: new ExistingFilterIds(new HashSet<int> { 5, 9 }, new HashSet<int> { 7 }));
        Assert.Equal([5], known.TagIds);
        Assert.Equal([9], known.ApexTagIds);
        Assert.Empty(known.ActorTagIds);
        Assert.Equal([7], known.ActorIds);
        Assert.Equal(["Gone"], known.Studios);
        Assert.False(known.MatchAllTags);

        var unknown = Restored(state);
        Assert.Equal([5, 6, 50], unknown.TagIds);
        Assert.Equal([7, 70], unknown.ActorIds);
        Assert.True(unknown.MatchAllTags);
    }

    // Written before most filters existed, by a version with a rating sort (2), and with values no version knows.
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"MinRating":4,"Sort":2,"ContentTypes":[999],"Text":null}""")]
    public void AnOldOrOddCookie_FallsBackToTheDefaults(string cookie)
    {
        var filter = Restored(JsonCookieState.TryParse<ScenesViewState>(cookie)!, Offered);

        Assert.False(filter.HasFilters(WallView.Scenes));
        Assert.Equal(SceneWallSort.ReleaseDate, filter.Sort);
        Assert.Equal("", filter.TypedText);
    }

    [Fact]
    public void Reset_ClearsWhatTheViewOffers_AndKeepsTheRestAndTheSort()
    {
        var filter = Restored(Everything, Offered);

        Assert.True(filter.Reset(WallView.Scenes));
        filter.DropLoneMatchAll();

        Assert.False(filter.HasFilters(WallView.Scenes));
        Assert.Equal(Json(new ScenesViewState([50], [70], ["S2"], Sort: SceneWallSort.Plays,
            ActorAttributes: new ActorAttributeSelection { CupSizes = ["K"] }, ApexTagIds: [90], ActorTagIds: [110], ContentTypes: [], Watched: WatchedSelection.Empty)),
            Json(filter.ToViewState()));
    }

    [Theory]
    [InlineData(WallView.Highlights, false)]
    [InlineData(WallView.Apexes, true)]
    public void Reset_KeepsTheTogglesTheViewDoesNotOffer(WallView view, bool keepsApexOnly)
    {
        var filter = new SceneWallFilterState { Options = Offered, ShowHidden = true, ApexOnly = true };

        Assert.False(filter.Reset(view));

        Assert.Equal((true, keepsApexOnly), (filter.ShowHidden, filter.ApexOnly));
    }

    [Fact]
    public void Edits_KeepWhatTheViewDoesNotOffer()
    {
        var filter = Restored(Everything, Offered);

        filter.EditActorAttributes(new ActorAttributeSelection { CupSizes = ["D"] });
        filter.EditWatched(WatchedSelection.Empty);

        Assert.Equal(["D"], filter.AppliedActorAttributes.CupSizes);
        Assert.Equal(["K", "D"], filter.ToViewState().ActorAttributes!.CupSizes);
        Assert.True(filter.AppliedWatched.IsEmpty);
    }

    [Fact]
    public void ToFit_LeavesOutTheLongestPartsFirst_AndOnlyAsManyAsItHasTo()
    {
        // Random, or the compression would make them fit.
        var random = new Random(1);
        List<int> Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => random.Next())];
        var state = new ScenesViewState([5], Ids(4000), ["S1"], FavoritesOnly: true, ApexTagIds: Ids(2000), ActorTagIds: [11]);

        var fitting = state.ToFit();

        Assert.True(JsonCookieState.Fits(fitting));
        Assert.Equal(Json(state with { ActorIds = null, ApexTagIds = null }), Json(fitting));
        Assert.Same(fitting, fitting.ToFit());
    }
}
