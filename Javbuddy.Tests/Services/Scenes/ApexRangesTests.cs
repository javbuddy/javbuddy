using System.Globalization;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Tests.Services.Scenes;

public class ApexRangesTests
{
    [Theory]
    [InlineData(0d, 100d, true)]
    [InlineData(100d, 100d, true)]
    [InlineData(50d, null, true)]
    [InlineData(-1d, 100d, false)]
    [InlineData(101d, 100d, false)]
    [InlineData(double.NaN, 100d, false)]
    [InlineData(double.PositiveInfinity, null, false)]
    public void ValidateTime_AcceptsOnlyFiniteTimesInsideTheMovie(double seconds, double? duration, bool valid) =>
        Assert.Equal(valid, ApexRanges.ValidateTime(seconds, duration) is null);

    [Theory]
    [InlineData(60, 5, 55)]
    [InlineData(5, 5, 0)]
    [InlineData(2, 5, 0)]
    [InlineData(60, 0, 60)]
    [InlineData(60, 12.5, 47.5)]
    public void StartFor_LeadsInButNotBeforeZero(double apex, double leadIn, double expected) =>
        Assert.Equal(expected, ApexRanges.StartFor(apex, leadIn));

    [Fact]
    public void StartFor_AnApex_UsesItsWindow() =>
        Assert.Equal(88d, ApexRanges.StartFor(new ApexItem(1, 1, 100, []) { Window = new(12, 3) }));

    [Theory]
    [InlineData(100, 5, 5, null, 95, 105)]
    [InlineData(100, 5, 5, 102.0, 95, 102)]
    [InlineData(2, 5, 5, 3600.0, 0, 7)]
    [InlineData(100, 5, 10, null, 95, 110)]
    [InlineData(100, 0, 3, null, 100, 103)]
    public void ClipFor_RunsFromTheLeadInToTheTailPastIt_InsideTheMovie(double apex, double leadIn, double tail, double? duration, double start, double end) =>
        Assert.Equal((start, end), ApexRanges.ClipFor(apex, new ApexWindow(leadIn, tail), duration));

    [Fact]
    public void TotalClipSeconds_SumsEachApexsClip_CutAtTheStartAndEndOfTheMovie()
    {
        var window = new ApexWindow(5, 5);
        ApexItem[] apexes = [new(1, 1, 100, []) { Window = window }, new(2, 2, 2, []) { Window = window }, new(3, 3, 118, []) { Window = window }];

        Assert.Equal(10 + 7 + 7, ApexRanges.TotalClipSeconds(apexes, 120));
        Assert.Equal(0, ApexRanges.TotalClipSeconds([], 120));
    }

    [Theory]
    [InlineData(100, 89, false, 11d)]
    [InlineData(100, 111.25, true, 11.25)]
    [InlineData(100, 100, false, 0d)]
    [InlineData(100, 100.0004, true, 0d)]
    [InlineData(100, 101, false, null)]
    [InlineData(100, 99, true, null)]
    public void OffsetFromPlayhead_IsThePlayheadsDistanceOnItsSide(double apex, double playhead, bool tail, double? expected) =>
        Assert.Equal(expected, ApexRanges.OffsetFromPlayhead(apex, playhead, tail));

    [Fact]
    public void Resolve_TakesEachOwnSide_ElseTheDefaults()
    {
        var defaults = new ApexWindow(5, 10);
        Assert.Equal(new ApexWindow(5, 10), ApexRanges.Resolve(null, null, defaults));
        Assert.Equal(new ApexWindow(2, 10), ApexRanges.Resolve(2, null, defaults));
        Assert.Equal(new ApexWindow(5, 30), ApexRanges.Resolve(null, 30, defaults));
        Assert.Equal(new ApexWindow(0, 1), ApexRanges.Resolve(0, 1, defaults));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(0d, 1d, true)]
    [InlineData(300d, 300d, true)]
    [InlineData(-1d, null, false)]
    [InlineData(301d, null, false)]
    [InlineData(double.NaN, null, false)]
    [InlineData(null, 0d, false)]
    [InlineData(null, 0.5, false)]
    [InlineData(null, 301d, false)]
    public void ValidateWindow_AcceptsLeadInsFromZero_AndTailsFromOneSecond(double? leadIn, double? tail, bool valid) =>
        Assert.Equal(valid, ApexRanges.ValidateWindow(leadIn, tail) is null);

    [Fact]
    public void WithinClip_KeepsApexesInsideTheClip_ShiftedToItsStart()
    {
        IReadOnlyList<ApexItem> apexes =
        [
            new(1, 1, 5, []),
            new(2, 2, 100, []),
            new(3, 3, 130, []),
            new(4, 4, 200, []),
        ];

        var inClip = ApexRanges.WithinClip(apexes, 100, 200);

        // The end is exclusive, like a scene's.
        Assert.Equal([0d, 30d], inClip.Select(a => a.Seconds));
        Assert.Equal([2, 3], inClip.Select(a => a.Id));
    }

    [Theory]
    [InlineData(0d, 10, 10)]        // exactly the length away: the countdown starts
    [InlineData(0.5d, 10, 10)]      // 9.5 s left rounds up
    [InlineData(5.2d, 10, 5)]       // 4.8 s left
    [InlineData(9.999d, 10, 1)]     // just before the apex
    [InlineData(10d, 10, null)]     // at the apex it has been reached
    [InlineData(11d, 10, null)]     // past it
    [InlineData(-5d, 10, null)]     // still farther than the length
    [InlineData(0d, 0, null)]       // off
    public void CountdownFor_ShowsCeilingOfTheSecondsLeftToTheNextApexWithinTheLength(double current, int length, int? expected) =>
        Assert.Equal(expected, ApexRanges.CountdownFor([10d], current, length));

    [Fact]
    public void CountdownFor_CountsToTheNearestApexAhead_RegardlessOfOrder_SkippingPassedOnes()
    {
        double[] apexes = [100, 30, 20];

        Assert.Equal(5, ApexRanges.CountdownFor(apexes, 25, 10));    // 30 is next; 20 has passed
        Assert.Null(ApexRanges.CountdownFor(apexes, 31, 10));        // 100 is too far
        Assert.Equal(3, ApexRanges.CountdownFor(apexes, 97, 10));
    }

    [Fact]
    public void CountdownFor_WithNoApexes_IsNull() =>
        Assert.Null(ApexRanges.CountdownFor([], 5, 10));

    private static readonly IReadOnlyList<ApexItem> Unordered =
    [
        new(3, 1, 10, []),
        new(1, 2, 50, []),
        new(4, 3, 50, []),
        new(2, 4, 90, []),
    ];

    [Theory]
    [InlineData(60d, 4)]  // latest before 60 s; the tie at 50 s goes to the newer apex
    [InlineData(50d, 3)]  // strictly before, so the apexes at 50 s don't count
    [InlineData(1000d, 2)]
    [InlineData(5d, 4)]   // none before: the most recently created
    [InlineData(null, 4)] // no time: the most recently created
    public void PreviousFor_PicksTheLatestApexBefore_ElseTheNewest(double? seconds, int expectedId) =>
        Assert.Equal(expectedId, ApexRanges.PreviousFor(Unordered, seconds)?.Id);

    [Fact]
    public void PreviousFor_NoApexes_IsNull() =>
        Assert.Null(ApexRanges.PreviousFor([], 60));

    [Theory]
    [InlineData(new string[0], new string[0], "Apex")]
    [InlineData(new[] { "Aika" }, new string[0], "Aika")]
    [InlineData(new string[0], new[] { "Kiss" }, "Kiss")]
    [InlineData(new[] { "Aika", "Bea" }, new[] { "Kiss", "Squirt" }, "Aika, Bea — Kiss, Squirt")]
    public void DisplayLabel_ListsActorsThenTags(string[] actors, string[] tags, string expected)
    {
        var apex = new ApexItem(1, 1, 10, tags.Select((t, i) => new SceneTagItem(i, t, null)).ToList())
        {
            Actors = actors.Select((a, i) => new SceneActorItem(i, a)).ToList()
        };
        Assert.Equal(expected, apex.DisplayLabel);
    }

    [Theory]
    [InlineData(0, "Kiss")]
    [InlineData(1, "Kiss")]
    [InlineData(2, "Aika — Kiss")]
    public void DisplayLabel_NamesTheActorsOnlyWhenTheCastHasSeveral(int castCount, string expected)
    {
        var apex = new ApexItem(1, 1, 10, [new SceneTagItem(1, "Kiss", null)])
        {
            Actors = [new SceneActorItem(1, "Aika")],
            CastCount = castCount,
        };
        Assert.Equal(expected, apex.DisplayLabel);
    }

    [Fact]
    public void Group_GoesByStoredLeader_AndMergesMembersRanges()
    {
        var window = new ApexWindow(5, 5);
        ApexItem[] apexes =
        [
            new(1, 1, 100, [new SceneTagItem(1, "Indoor", null)]) { Window = window, EffectiveActors = new([new(1, "Aika")], ActorSource.Explicit, null), CastCount = 2 },
            new(2, 2, 108, [new SceneTagItem(2, "Outdoor", null)]) { Window = window, GroupWithPrevious = true, GroupLeaderId = 1, EffectiveActors = new([new(2, "Bea")], ActorSource.Explicit, null), CastCount = 2 },
            new(3, 3, 118, []) { Window = window, GroupWithPrevious = true, GroupLeaderId = 1, IsFavorite = true, CastCount = 2 },
            new(4, 4, 122, []) { Window = window }, // overlaps 3, not grouped
            new(5, 5, 200, []) { Window = window, GroupWithPrevious = true }, // opted in, but stored as on its own
        ];

        var groups = ApexRanges.Group(apexes, 500);

        Assert.Collection(groups,
            g =>
            {
                Assert.Equal(1, g.LeaderId);
                Assert.Equal([1, 2, 3], g.Members.Select(m => m.Id));
                Assert.Equal((95d, 123d), (g.StartSeconds, g.EndSeconds));
                Assert.True(g.IsGroup);
                Assert.True(g.IsFavorite);
                Assert.Equal(["Aika", "Bea"], g.CombinedActorNames);
                Assert.Equal("3 apexes · Aika, Bea — Indoor, Outdoor", g.DisplayLabel(nameAllActors: true));
            },
            g =>
            {
                Assert.Equal(4, g.LeaderId);
                Assert.Equal([4], g.Members.Select(m => m.Id));
                Assert.Equal((117d, 127d), (g.StartSeconds, g.EndSeconds));
                Assert.False(g.IsGroup);
            },
            g =>
            {
                Assert.Equal(5, g.LeaderId);
                Assert.Equal([5], g.Members.Select(m => m.Id));
                Assert.Equal((195d, 205d), (g.StartSeconds, g.EndSeconds));
            });

        // TotalClipSeconds deduplicates grouped overlaps (28 s), while ungrouped overlaps count separately (10 + 10 s).
        Assert.Equal(28d + 10d + 10d, ApexRanges.TotalClipSeconds(apexes, 500));
    }

    [Fact]
    public void GroupDisplayLabel_LeavesActorsOutInASoloMovieUnlessAskedToNameThem()
    {
        var window = new ApexWindow(5, 5);
        ApexItem[] apexes =
        [
            new(1, 1, 100, [new SceneTagItem(1, "Indoor", null)]) { Window = window, EffectiveActors = new([new(1, "Aika")], ActorSource.Cast, "the cast"), CastCount = 1 },
            new(2, 2, 106, []) { Window = window, GroupLeaderId = 1, EffectiveActors = new([new(1, "Aika")], ActorSource.Cast, "the cast"), CastCount = 1 },
        ];

        var group = Assert.Single(ApexRanges.Group(apexes, null));

        Assert.Equal("2 apexes · Indoor", group.DisplayLabel());
        Assert.Equal("2 apexes · Aika — Indoor", group.DisplayLabel(nameAllActors: true));
    }

    [Theory]
    [InlineData(1, new string[0], "Apex")]
    [InlineData(1, new[] { "Aika" }, "Aika")]
    [InlineData(3, new string[0], "3 apexes")]
    [InlineData(3, new[] { "Aika" }, "3 apexes · Aika")]
    public void GroupFormatTitle_PrefixesTheCountForAGroup(int count, string[] actors, string expected) =>
        Assert.Equal(expected, ApexGroup.FormatTitle(count, actors, []));

    [Fact]
    public void CanGroupWithPrevious_ChecksOverlapWithPrecedingApexOrGroup()
    {
        var window = new ApexWindow(5, 5);
        ApexItem[] apexes =
        [
            new(1, 1, 100, []) { Window = new ApexWindow(5, 20) }, // [95, 120]
            new(2, 2, 106, []) { Window = window, GroupWithPrevious = true }, // [101, 111], group ends at 120
        ];

        Assert.False(ApexRanges.CanGroupWithPrevious(apexes, 100, window, 500, apexId: 1));
        Assert.True(ApexRanges.CanGroupWithPrevious(apexes, 125, window, 500)); // starts at 120 <= 120
        Assert.False(ApexRanges.CanGroupWithPrevious(apexes, 126, window, 500)); // starts at 121 > 120
    }

    [Fact]
    public void ComputeGroupAssignments_ChainsOptedInOverlaps_AndLeavesTheRestOnTheirOwn()
    {
        var window = new ApexWindow(5, 5);
        ApexGroupInput[] inputs =
        [
            new(10, 100, window, true),  // first apex can't group
            new(20, 108, window, true),  // overlaps 10 -> leader 10
            new(30, 118, window, true),  // touching edge: 113 == 113 -> leader 10
            new(40, 122, window, false), // overlaps 30, not opted in -> own group
            new(50, 200, window, true),  // opted in, doesn't overlap 40 -> on its own, opt-in kept by the caller
        ];

        var assignments = ApexRanges.ComputeGroupAssignments(inputs, 500);

        Assert.Equal(
            [
                new ApexGroupAssignment(10, null, false),
                new ApexGroupAssignment(20, 10, true),
                new ApexGroupAssignment(30, 10, true),
                new ApexGroupAssignment(40, null, true),
                new ApexGroupAssignment(50, null, false),
            ],
            assignments);
    }

    [Fact]
    public void CanGroupWithPrevious_PlacesANewApexAfterOnesAtTheSameTime_AsItsSavedIdWill()
    {
        var window = new ApexWindow(5, 5);
        ApexItem[] apexes = [new(1, 1, 100, []) { Window = window }];

        // A new apex at 100 is saved with a higher Id, so it follows apex 1 and overlaps it.
        Assert.True(ApexRanges.CanGroupWithPrevious(apexes, 100, window, 500));
        var saved = apexes.Append(new ApexItem(2, 2, 100, []) { Window = window });
        Assert.True(ApexRanges.ComputeGroupAssignments(saved, 500).Single(a => a.Id == 2).OverlapsPrevious);
    }

    [Fact]
    public void ComputeGroupAssignments_AMiddleApexOptingOut_SplitsTheChain_AndTheNextJoinsIt()
    {
        var window = new ApexWindow(5, 5);
        ApexGroupInput[] inputs =
        [
            new(10, 100, window, false),
            new(20, 106, window, false), // overlaps 10 but opted out: starts a new group
            new(30, 112, window, true),  // overlaps 20 -> leader 20
        ];

        Assert.Equal(
            [new ApexGroupAssignment(10, null, false), new ApexGroupAssignment(20, null, true), new ApexGroupAssignment(30, 20, true)],
            ApexRanges.ComputeGroupAssignments(inputs, 500));
    }

    private static ApexItem ApexWith(int id, double seconds, ActorSource source, params SceneActorItem[] actors) =>
        new(id, id, seconds, []) { EffectiveActors = new EffectiveActors(actors, source, null) };

    [Fact]
    public void Group_CombinedActors_AreTheMembersDistinctActorsByName_WithTheirSourceWhenShared()
    {
        var mei = new SceneActorItem(1, "Mei");
        var aika = new SceneActorItem(2, "Aika");
        var single = new ApexGroup(1, [ApexWith(1, 10, ActorSource.Cast, mei)], 0, 20);
        var shared = new ApexGroup(1, [ApexWith(1, 10, ActorSource.Scene, mei), ApexWith(2, 12, ActorSource.Scene, aika, mei)], 0, 20);
        var mixed = new ApexGroup(1, [ApexWith(1, 10, ActorSource.Explicit, mei), ApexWith(2, 12, ActorSource.Cast, aika)], 0, 20);

        Assert.Equal([mei], single.CombinedActors);
        Assert.Equal(ActorSource.Cast, single.CombinedActorsFrom);
        Assert.Equal([aika, mei], shared.CombinedActors);
        Assert.Equal(ActorSource.Scene, shared.CombinedActorsFrom);
        Assert.Null(mixed.CombinedActorsFrom);
    }

    // English sorts "Ä" next to "A"; a clip's tags sort the same whatever the server's language is.
    [Fact]
    public void CombinedTags_OrderDoesNotDependOnTheServersLanguage()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var group = Assert.Single(ApexRanges.Group(
                [
                    new ApexItem(1, 1, 100, [new SceneTagItem(1, "Ägypten", null)]),
                    new ApexItem(2, 2, 101, [new SceneTagItem(2, "Zoom", null)]) { GroupLeaderId = 1 },
                ], 600));

            Assert.Equal(["Zoom", "Ägypten"], group.CombinedTags.Select(t => t.Name));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
