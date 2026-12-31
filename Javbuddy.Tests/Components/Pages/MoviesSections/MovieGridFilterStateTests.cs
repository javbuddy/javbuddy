using System.Text.Json;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Models;
using Javbuddy.Services.Movies;

namespace Javbuddy.Tests.Components.Pages.MoviesSections;

public class MovieGridFilterStateTests
{
    [Fact]
    public void ViewState_RoundTripsTheSelection()
    {
        var state = new MovieGridFilterState { Status = MovieStatus.Got, Text = "abc", SortField = "code", SortDescending = false };
        state.Studios.Add("S1");
        state.Features.Add(MovieFeatureFilterOption.Favorites);
        state.ActorIds.Add(7);
        state.ContentTypes.Add(MovieContentType.Decensored);
        state.VrFormats.Add("VR180 SBS");
        state.Libraries.UnionWith(["/a", "/b"]);
        state.ExcludedLibraries.Add("/c");

        var restored = new MovieGridFilterState();
        restored.Apply(state.ToViewState());

        Assert.Equal(JsonSerializer.Serialize(state.ToViewState()), JsonSerializer.Serialize(restored.ToViewState()));
        Assert.Equal([MovieContentType.Decensored], restored.ContentTypes);
        Assert.Equal(["VR180 SBS"], restored.VrFormats);
        Assert.Equal(["/a", "/b"], restored.Libraries);
        Assert.Equal(["/c"], restored.ExcludedLibraries);
    }

    // A view-state cookie from when the Library filter held one library.
    [Fact]
    public void ACookieWithOneLibrary_KeepsIt()
    {
        var state = new MovieGridFilterState();

        state.Apply(JsonSerializer.Deserialize<MoviesViewState>("""{"LibraryFilter":"/jav"}""")!);

        Assert.Equal(["/jav"], state.Libraries);
    }

    // A view-state cookie from before the VR / 3D format filter; the cookie stores features as numbers.
    [Fact]
    public void ACookieFromBeforeTheVrFormats_KeepsItsVrFeature()
    {
        var cookie = JsonSerializer.Deserialize<MoviesViewState>("""{"FeatureFilter":[13]}""")!;
        var state = new MovieGridFilterState();

        state.Apply(cookie);

        Assert.Equal([MovieFeatureFilterOption.Vr], state.Features);
        Assert.Empty(state.VrFormats);
    }

    // A view-state cookie from before the title sort was removed (#626): the filters stay, the sort is the default one.
    [Fact]
    public void ACookieWithTheRemovedTitleSort_SortsByNewestAdded_AndKeepsItsFilters()
    {
        var cookie = JsonSerializer.Deserialize<MoviesViewState>("""{"SortField":"title","SortDescending":false,"TextFilter":"abc","Ranges":{"FileSizeGb":{"Min":2,"Max":5}},"ActorAttributes":{"Height":{"Min":150}}}""")!;
        var state = new MovieGridFilterState();

        state.Apply(cookie);

        Assert.Equal(("added", true), (state.SortField, state.SortDescending));
        Assert.Equal(("abc", new IntRange(2, 5), new IntRange(150, null)), (state.Text, state.Ranges.FileSizeGb, state.ActorAttributes.Height));
    }

    // A view-state cookie from before the broken B-frames mark was removed (#739); the cookie stores numbers.
    [Fact]
    public void ACookieWithTheRemovedBrokenBFramesFilter_KeepsItsOtherFeatures()
    {
        var saved = new MovieGridFilterState();
        saved.Features.UnionWith([(MovieFeatureFilterOption)6, MovieFeatureFilterOption.Favorites]);
        var state = new MovieGridFilterState();

        state.Apply(saved.ToViewState());

        Assert.Equal([MovieFeatureFilterOption.Favorites], state.Features);
    }

    [Fact]
    public void ContentTypes_ReachTheQueryFilter_CountAsActive_AndClear()
    {
        var state = new MovieGridFilterState();
        state.ContentTypes.Add(MovieContentType.Uncensored);

        Assert.Equal([MovieContentType.Uncensored], state.ToFilter().ContentTypes);
        Assert.True(state.HasActiveFilters);
        Assert.True(state.ClearBesidesNavigationTargets());
        Assert.Empty(state.ContentTypes);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_WithAContentTypeTarget_KeepsOnlyThatTypeAndReportsTheChange()
    {
        var state = new MovieGridFilterState();
        state.Resolutions.Add(MovieResolutionFilterOption.Hd);
        state.ContentTypes.Add(MovieContentType.Censored);

        Assert.True(state.ClearBesidesNavigationTargets(new(ContentType: MovieContentType.Uncensored)));
        Assert.Empty(state.Resolutions);
        Assert.Equal([MovieContentType.Uncensored], state.ContentTypes);

        // Already exactly that filter and nothing else: nothing changed, so the grid needn't reload.
        Assert.False(state.ClearBesidesNavigationTargets(new(ContentType: MovieContentType.Uncensored)));
        Assert.Equal([MovieContentType.Uncensored], state.ContentTypes);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_WithAContentTypeTarget_ClearsExcludedTypesAndReportsTheChange()
    {
        var state = new MovieGridFilterState();
        state.ContentTypes.Add(MovieContentType.Uncensored);
        state.ExcludedContentTypes.Add(MovieContentType.Decensored);

        Assert.True(state.ClearBesidesNavigationTargets(new(ContentType: MovieContentType.Uncensored)));
        Assert.Empty(state.ExcludedContentTypes);
    }

    [Fact]
    public void ExcludedContentTypes_FlowIntoTheFilter_TheCount_AndTheSavedView()
    {
        var state = new MovieGridFilterState();
        state.ExcludedContentTypes.Add(MovieContentType.Decensored);

        Assert.Equal([MovieContentType.Decensored], state.ToFilter().ExcludedContentTypes);
        Assert.True(state.HasActiveFilters);

        var restored = new MovieGridFilterState();
        restored.Apply(state.ToViewState());
        Assert.Equal([MovieContentType.Decensored], restored.ExcludedContentTypes);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_WithAContentTypeTargetOnAnUnfilteredGrid_ReportsAChange()
    {
        var state = new MovieGridFilterState();

        Assert.True(state.ClearBesidesNavigationTargets(new(ContentType: MovieContentType.Decensored)));
        Assert.Equal([MovieContentType.Decensored], state.ContentTypes);
    }

    [Fact]
    public void Apply_KeepsContentTypesAnOlderCookieDoesNotCarry()
    {
        var state = new MovieGridFilterState();
        state.ContentTypes.Add(MovieContentType.Uncensored);

        state.Apply(new MoviesViewState(ContentTypeFilter: null));

        Assert.Equal([MovieContentType.Uncensored], state.ContentTypes);
    }

    [Fact]
    public void Apply_KeepsListsAnOlderCookieDoesNotCarry()
    {
        var state = new MovieGridFilterState();
        state.Genres.Add("Drama");

        state.Apply(new MoviesViewState(GenreFilter: null));

        Assert.Equal(["Drama"], state.Genres);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_KeepsTextStudioGenreAndPrefix()
    {
        var state = new MovieGridFilterState { Status = MovieStatus.Missing, Text = "abc", CodePrefix = "ABC" };
        state.Studios.Add("S1");
        state.Genres.Add("G1");
        state.Codecs.Add("hevc");
        state.VrFormats.Add("VR180 SBS");

        Assert.True(state.ClearBesidesNavigationTargets());
        Assert.Null(state.Status);
        Assert.Empty(state.Codecs);
        Assert.Empty(state.VrFormats);
        Assert.Equal(("abc", "ABC"), (state.Text, state.CodePrefix));
        Assert.NotEmpty(state.Studios);
        Assert.NotEmpty(state.Genres);
        Assert.False(state.ClearBesidesNavigationTargets());
    }

    [Fact]
    public void ClearBesidesNavigationTargets_WithAnActorTagTarget_LeavesJustThatActorTag()
    {
        var state = new MovieGridFilterState();
        state.ActorTagIds.Add(3);

        Assert.True(state.ClearBesidesNavigationTargets(new(ActorTagId: 7)));
        Assert.Equal([7], state.ActorTagIds);
        // Already exactly that target (the prerendered pass applied it): nothing changes.
        Assert.False(state.ClearBesidesNavigationTargets(new(ActorTagId: 7)));
        Assert.True(state.ClearBesidesNavigationTargets());
        Assert.Empty(state.ActorTagIds);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_WithAStatisticsTarget_LeavesJustThatFilter()
    {
        MovieFilterNavigationTarget[] targets =
        [
            new(Library: "/jav"), new(Resolution: MovieResolutionFilterOption.EightK), new(Codec: "AVC"),
            new(Label: "Label One"), new(Series: "Series One"), new(Director: "Director A"), new(ActorAge: new(20, 24)), new(Status: MovieStatus.Got, Counts: new() { Scenes = new(Min: 1) }),
            new(Feature: MovieFeatureFilterOption.HasSubtitles), new(ReleaseYear: 2020),
        ];
        var state = new MovieGridFilterState();
        foreach (var target in targets)
        {
            Assert.True(state.ClearBesidesNavigationTargets(target));
            // The interactive pass, after the prerendered one applied it.
            Assert.False(state.ClearBesidesNavigationTargets(target));

            var restored = new MovieGridFilterState();
            restored.Apply(System.Text.Json.JsonSerializer.Deserialize<MoviesViewState>(System.Text.Json.JsonSerializer.Serialize(state.ToViewState()))!);
            Assert.False(restored.ClearBesidesNavigationTargets(target));
            Assert.True(restored.HasActiveFilters);
        }
        Assert.Equal(new IntRange(2020, 2020), state.ToFilter().Ranges!.ReleaseYear);
        Assert.Empty(state.ToFilter().Directors!);
        state.Clear();
        Assert.False(state.HasActiveFilters);
    }

    [Fact]
    public void ALibraryTarget_ReplacesTheLibrariesAndClearsTheExcludedOnes()
    {
        var state = new MovieGridFilterState();
        state.Libraries.Add("/a");
        state.ExcludedLibraries.Add("/b");

        Assert.True(state.ClearBesidesNavigationTargets(new(Library: "/b")));

        Assert.Equal(["/b"], state.Libraries);
        Assert.Empty(state.ExcludedLibraries);
    }

    [Fact]
    public void Clear_ResetsEveryFilterButKeepsTheSort()
    {
        var state = new MovieGridFilterState { Text = "abc", CodePrefix = "ABC", SortField = "code" };
        state.Studios.Add("S1");
        Assert.True(state.HasActiveFilters);

        state.Clear();

        Assert.False(state.HasActiveFilters);
        Assert.Equal("code", state.SortField);
    }

    [Fact]
    public void MatchAllGenres_FlowsToFilter_RoundTripsThroughViewState_AndClears()
    {
        var state = new MovieGridFilterState { MatchAllGenres = true, MatchAllActorTags = true };
        state.Genres.Add("A");
        state.Genres.Add("B");
        state.ActorTagIds.UnionWith([1, 2]);
        Assert.True(state.ToFilter().MatchAllGenres);
        Assert.True(state.ToFilter().MatchAllActorTags);

        var restored = new MovieGridFilterState();
        restored.Apply(System.Text.Json.JsonSerializer.Deserialize<MoviesViewState>(System.Text.Json.JsonSerializer.Serialize(state.ToViewState()))!);
        Assert.True(restored.MatchAllGenres);
        Assert.True(restored.MatchAllActorTags);

        restored.Clear();
        Assert.False(restored.MatchAllGenres);
        Assert.False(restored.MatchAllActorTags);
    }

    [Fact]
    public void DropLoneMatchAll_TurnsOffMatchAllBelowTwoSelected()
    {
        var state = new MovieGridFilterState { MatchAllGenres = true, MatchAllActorTags = true };
        state.Genres.UnionWith(["A", "B"]);
        state.ActorTagIds.Add(1);

        state.DropLoneMatchAll();

        Assert.True(state.MatchAllGenres);
        Assert.False(state.MatchAllActorTags);
        state.Genres.Remove("B");
        state.DropLoneMatchAll();
        Assert.False(state.MatchAllGenres);
    }

    [Fact]
    public void ClearBesidesNavigationTargets_ResetsGenreMatchAll()
    {
        var state = new MovieGridFilterState { MatchAllGenres = true };
        state.Genres.UnionWith(["A", "B"]);

        state.ClearBesidesNavigationTargets();

        Assert.False(state.MatchAllGenres);
    }

    [Fact]
    public void ViewState_CatalogFilter_RoundTripsThroughTheCookieJson()
    {
        var state = new MoviesViewState(BrowseReleases: true, CatalogFilter: new Javbuddy.Services.R18Dev.R18DevCatalogFilter
        {
            Genres = ["Creampie"],
            MatchAllGenres = true,
            YearFrom = 2020,
            Vr = Javbuddy.Services.R18Dev.R18DevCatalogFlag.Exclude,
            CastSizes = [Javbuddy.Services.R18Dev.R18DevCastSize.Solo],
            Label = new Javbuddy.Services.R18Dev.R18DevCatalogRef(10, "Label B"),
            Status = Javbuddy.Services.R18Dev.R18DevCatalogStatus.Got,
            HidePreviouslyDeleted = false,
        });

        var json = System.Text.Json.JsonSerializer.Serialize(state);
        var restored = System.Text.Json.JsonSerializer.Deserialize<MoviesViewState>(json)!;

        Assert.True(restored.BrowseReleases);
        Assert.Equal(state.CatalogFilter!.Key, restored.CatalogFilter!.Key);
        Assert.DoesNotContain("\"Key\"", json);
    }

    [Fact]
    public void SelectAll_IncludesTheValuesAndTakesThemOutOfTheExcludedSet_AndSelectNoneClearsBoth()
    {
        HashSet<string> included = new(StringComparer.OrdinalIgnoreCase) { "A" };
        HashSet<string> excluded = new(StringComparer.OrdinalIgnoreCase) { "B", "C" };

        MovieGridFilterState.SelectAll(included, excluded, new[] { "b", "D" });

        Assert.Equal(new[] { "A", "b", "D" }, included.Order());
        Assert.Equal(new[] { "C" }, excluded);

        MovieGridFilterState.SelectNone(included, excluded);

        Assert.Empty(included);
        Assert.Empty(excluded);
    }
}
