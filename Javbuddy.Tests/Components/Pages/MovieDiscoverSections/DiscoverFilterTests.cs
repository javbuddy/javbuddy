using Javbuddy.Components.Pages.MovieDiscoverSections;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Tests.Components.Pages.MovieDiscoverSections;

public class DiscoverFilterTests
{
    private static readonly DiscoveredMovieActress Tracked = new("白石透羽", 42, "Shiraishi Tou");
    private static readonly DiscoveredMovieActress OtherTracked = new("月野かすみ", 43, "Tsukino Kasumi");
    private static readonly DiscoveredMovieActress Untracked = new("逢沢みゆ", null, null);

    private static DiscoveredMovieCandidateView View(int id, string code, DateTime? released = null, int foundDay = 1, params DiscoveredMovieActress[] cast) =>
        new(new DiscoveredMovieCandidate
        {
            Id = id,
            Code = code,
            Title = $"Title of {code}",
            Studio = "Studio",
            SourceName = "Source",
            ReleaseDate = released,
            IsUpcoming = released is null,
            FirstSeenAt = new DateTime(2026, 12, foundDay),
        }, cast);

    private static DiscoveredStudioSection Section(string name, params DiscoveredMovieCandidateView[] views) => new(name, name, null, views);

    // S1: a dated release with a tracked actress, an undated one with nobody credited. Moodyz: an older one, untracked.
    private static readonly DiscoveredStudioSection[] Sections =
    [
        Section("S1", View(1, "SIVR-501", new DateTime(2026, 12, 20), 1, Untracked, Tracked), View(2, "SNOS-100", foundDay: 9)),
        Section("Moodyz", View(3, "MIDV-001", new DateTime(2026, 12, 1), 5, Untracked), View(4, "ABCD-002", new DateTime(2026, 12, 24), 3, Tracked, OtherTracked)),
    ];

    private static string[] Codes(DiscoverFilter filter) =>
        [.. filter.Apply(Sections).SelectMany(s => s.Candidates).Select(v => v.Candidate.Code)];

    [Fact]
    public void NoFilters_KeepsEverySection_NewestFirst()
    {
        var filter = new DiscoverFilter();

        Assert.False(filter.HasActiveFilters);
        Assert.Equal(["S1", "Moodyz"], filter.Apply(Sections).Select(s => s.SourceName));
        Assert.Equal(["SIVR-501", "SNOS-100", "ABCD-002", "MIDV-001"], Codes(filter));
    }

    [Theory]
    [InlineData("sivr501", "SIVR-501")]
    [InlineData("SIVR-5", "SIVR-501")]
    [InlineData("title of midv", "MIDV-001")]
    [InlineData("かすみ", "ABCD-002")] // as the studio credits her
    [InlineData("tsukino", "ABCD-002")] // as the library names her
    public void Text_MatchesCodeTitleAndActress(string text, string expected) =>
        Assert.Equal([expected], Codes(new DiscoverFilter { Text = text }));

    [Fact]
    public void Text_OfOnlyADash_DoesNotMatchEveryCode() =>
        Assert.Empty(Codes(new DiscoverFilter { Text = "--" }));

    [Fact]
    public void Release_SplitsReleasedFromUpcoming()
    {
        Assert.Equal(["SIVR-501", "ABCD-002", "MIDV-001"], Codes(new DiscoverFilter { Release = DiscoverReleaseFilter.Released }));
        Assert.Equal(["SNOS-100"], Codes(new DiscoverFilter { Release = DiscoverReleaseFilter.Upcoming }));
    }

    [Fact]
    public void MyActorsOnly_KeepsReleasesWithATrackedActress_AndCountsTheOnesWithNoCast()
    {
        var filter = new DiscoverFilter { MyActorsOnly = true };

        Assert.Equal(["SIVR-501", "ABCD-002"], Codes(filter));
        Assert.Equal(1, filter.CountHiddenWithoutCast(Sections));

        // Hidden by another filter anyway, so not by this one.
        filter.Release = DiscoverReleaseFilter.Released;
        Assert.Equal(0, filter.CountHiddenWithoutCast(Sections));
    }

    [Fact]
    public void CountHiddenWithoutCast_IsZero_WhileMyActorsIsOff() =>
        Assert.Equal(0, new DiscoverFilter().CountHiddenWithoutCast(Sections));

    [Fact]
    public void Studios_KeepsOnlyThoseSections()
    {
        var filter = new DiscoverFilter();
        filter.Studios.Add("moodyz");

        Assert.Equal("Moodyz", Assert.Single(filter.Apply(Sections)).SourceName);
    }

    [Fact]
    public void Ungrouped_IsOneSectionSortedAcrossStudios_WithUndatedLastEitherWay()
    {
        var filter = new DiscoverFilter { GroupByStudio = false };

        Assert.Single(filter.Apply(Sections));
        Assert.Equal(["ABCD-002", "SIVR-501", "MIDV-001", "SNOS-100"], Codes(filter));

        filter.SetSort(DiscoverSort.ReleaseDate);
        Assert.False(filter.SortDescending);
        Assert.Equal(["MIDV-001", "SIVR-501", "ABCD-002", "SNOS-100"], Codes(filter));
    }

    [Theory]
    [InlineData(DiscoverSort.Found, new[] { "SNOS-100", "MIDV-001", "ABCD-002", "SIVR-501" })]
    [InlineData(DiscoverSort.Code, new[] { "ABCD-002", "MIDV-001", "SIVR-501", "SNOS-100" })]
    [InlineData(DiscoverSort.MyActors, new[] { "ABCD-002", "SIVR-501", "MIDV-001", "SNOS-100" })]
    public void ANewSort_StartsInItsUsefulDirection(DiscoverSort sort, string[] expected)
    {
        var filter = new DiscoverFilter { GroupByStudio = false };

        filter.SetSort(sort);

        Assert.Equal(expected, Codes(filter));
    }

    [Fact]
    public void Ungrouped_WithNothingLeft_HasNoSection() =>
        Assert.Empty(new DiscoverFilter { GroupByStudio = false, Text = "nothing" }.Apply(Sections));

    [Fact]
    public void ViewState_RoundTrips_AndClearKeepsSortAndGrouping()
    {
        var filter = new DiscoverFilter { Text = "x", Release = DiscoverReleaseFilter.Upcoming, MyActorsOnly = true, GroupByStudio = false, LogosExpanded = true };
        filter.Studios.Add("S1");
        filter.SetSort(DiscoverSort.Code);

        var restored = new DiscoverFilter();
        restored.Restore(filter.ToViewState());
        Assert.Equivalent(filter.ToViewState(), restored.ToViewState());

        restored.Clear();
        Assert.False(restored.HasActiveFilters);
        Assert.Equal((DiscoverSort.Code, false, false), (restored.Sort, restored.SortDescending, restored.GroupByStudio));
    }

    [Fact]
    public void ApplyUngrouped_SortsAcrossStudios_WithoutLosingTheGrouping()
    {
        var filter = new DiscoverFilter { MyActorsOnly = true };

        Assert.Equal(["ABCD-002", "SIVR-501"], filter.ApplyUngrouped(Sections).Select(v => v.Candidate.Code));
        Assert.Equal(2, filter.Apply(Sections).Count);
    }

    [Fact]
    public void TheView_IsKept_AndACookieFromBeforeItHasNone()
    {
        var filter = new DiscoverFilter { View = DiscoverView.Swipe };
        var restored = new DiscoverFilter();
        restored.Restore(filter.ToViewState());
        restored.Clear();
        Assert.Equal(DiscoverView.Swipe, restored.View);

        var old = JsonCookieState.TryParse<DiscoverViewState>("""{"Text":"x","Sort":2,"GroupByStudio":false}""");
        Assert.Equal((null, DiscoverSort.Code), (old!.View, old.Sort));
    }
}
