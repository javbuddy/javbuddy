using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Scenes;

public class ApexGroupingTests
{
    private static async Task<(int MovieId, int TagA, int TagB, int ActorA, int ActorB)> SeedMovieWithCastAndTagsAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "GRP-001", Title = "Group Test", MediaDurationSeconds = 600, LocalFileSizeBytes = 1024 };
        var tagA = new Tag { Name = "Indoor" };
        var tagB = new Tag { Name = "Outdoor" };
        var actorA = new Actor { FirstName = "Aika" };
        var actorB = new Actor { FirstName = "Bea" };
        db.Movies.Add(movie);
        db.Tags.AddRange(tagA, tagB);
        db.Actors.AddRange(actorA, actorB);
        await db.SaveChangesAsync();

        db.MovieActors.AddRange(
            new MovieActor { MovieId = movie.Id, ActorId = actorA.Id },
            new MovieActor { MovieId = movie.Id, ActorId = actorB.Id });
        await db.SaveChangesAsync();
        return (movie.Id, tagA.Id, tagB.Id, actorA.Id, actorB.Id);
    }

    [Fact]
    public async Task SetGroupWithPrevious_GroupsOverlappingApexes_AndSplitsOnMoveOrDelete_KeepingTheOptIn()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);

        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 106, [], groupWithPrevious: true)).ApexId!.Value;
        var a3 = (await service.AddApexAsync(movieId, 112, [], groupWithPrevious: true)).ApexId!.Value;

        var grouped = await service.GetApexesAsync(movieId);
        Assert.Equal([(a1, false, (int?)null), (a2, true, a1), (a3, true, a1)],
            grouped.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));

        // Deleting the leader promotes a2 to leader while keeping a3 grouped with it; a2's own opt-in stays
        // (with nothing before it, it just has no group to join).
        await service.DeleteApexAsync(a1);
        var afterDelete = await service.GetApexesAsync(movieId);
        Assert.Equal([(a2, true, (int?)null), (a3, true, a2)],
            afterDelete.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));

        // Moving a3 past overlap takes it out of the group but keeps its opt-in...
        await service.UpdateApexAsync(a3, 200, []);
        var afterMove = await service.GetApexesAsync(movieId);
        Assert.Equal([(a2, true, (int?)null), (a3, true, (int?)null)],
            afterMove.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));

        // ...so moving it back regroups it.
        await service.UpdateApexAsync(a3, 112, []);
        var afterMoveBack = await service.GetApexesAsync(movieId);
        Assert.Equal([(a2, true, (int?)null), (a3, true, a2)],
            afterMoveBack.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));
    }

    [Fact]
    public async Task Grouping_GivesTheLeaderThePlaysOfItsMembers_OnceEach()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);
        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 106, [])).ApexId!.Value;
        var a3 = (await service.AddApexAsync(movieId, 112, [])).ApexId!.Value;
        async Task PlayAsync(params int[] apexIds)
        {
            var playback = new MoviePlayback { MovieId = movieId, MovieCode = "GRP-001", Kind = PlaybackKind.Apex, ClipSeconds = 10, SecondsPlayed = 10, StartedAt = DateTime.UtcNow };
            foreach (var id in apexIds) playback.Apexes.Add(new MoviePlaybackApex { ApexId = id });
            await factory.AddAsync(playback);
        }
        async Task<Dictionary<int, int>> PlaysAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            return await db.MoviePlaybackApexes.GroupBy(l => l.ApexId).ToDictionaryAsync(g => g.Key, g => g.Count());
        }
        await PlayAsync(a2);
        await PlayAsync(a2, a3);

        // On its own, a1 was never played.
        await service.SetGroupWithPreviousAsync(a2, true);
        Assert.Equal(new() { [a1] = 2, [a2] = 2, [a3] = 1 }, await PlaysAsync());
        await PlayAsync(a3);
        await service.SetGroupWithPreviousAsync(a3, true);
        Assert.Equal(new() { [a1] = 3, [a2] = 2, [a3] = 2 }, await PlaysAsync());

        var stats = await TestServices.LibraryStatisticsService(factory, NSubstitute.Substitute.For<Javbuddy.Services.LocalLibrary.ILibraryFolderResolver>()).GetWatchedAsync();
        Assert.Equal([(a1, 3)], stats.Clips.Apexes.Select(c => (c.Id, c.Plays)));

        // The next one leads the rest of the group, with all the group was played.
        await service.DeleteApexAsync(a1);
        Assert.Equal(new() { [a2] = 3, [a3] = 2 }, await PlaysAsync());
    }

    [Fact]
    public async Task SetGroupWithPrevious_FailsWithoutChangingAnything_WhenTheApexDoesNotOverlap()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);
        await service.AddApexAsync(movieId, 100, []);
        var far = (await service.AddApexAsync(movieId, 200, [])).ApexId!.Value;

        var result = await service.SetGroupWithPreviousAsync(far, true);

        Assert.False(result.Success);
        Assert.NotNull(result.ErrorMessage);
        var apex = (await service.GetApexesAsync(movieId)).Single(a => a.Id == far);
        Assert.False(apex.GroupWithPrevious);
        Assert.Null(apex.GroupLeaderId);
    }

    [Fact]
    public async Task ShrinkingDefaultPlaybackWindow_SplitsGroupsThatNoLongerOverlap_AndRestoringItRegroupsThem()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var config = TestConfig.Empty;
        var settings = new ApexPlaybackSettingsService(factory, config);
        var service = TestServices.MovieApexService(factory, playbackSettings: settings);

        // Default is 5s/5s: 100 [95,105] and 109 [104,114] overlap.
        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 109, [], groupWithPrevious: true)).ApexId!.Value;
        Assert.Equal(a1, (await service.GetApexesAsync(movieId))[1].GroupLeaderId);

        // Shrink default to 2s/2s: 100 [98,102] and 109 [107,111] no longer overlap.
        var error = await settings.SaveAsync(leadInSeconds: 2, tailSeconds: 2);
        Assert.Null(error);

        var apexes = await service.GetApexesAsync(movieId);
        Assert.All(apexes, a => Assert.Null(a.GroupLeaderId));
        Assert.True(apexes.Single(a => a.Id == a2).GroupWithPrevious); // the opt-in survives

        // Back to 5s/5s: the kept opt-in groups them again.
        Assert.Null(await settings.SaveAsync(leadInSeconds: 5, tailSeconds: 5));
        Assert.Equal(a1, (await service.GetApexesAsync(movieId)).Single(a => a.Id == a2).GroupLeaderId);
    }

    [Fact]
    public async Task RecomputeApexGroups_FollowsAnEnvironmentOverrideChangedBetweenRuns()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);
        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 109, [], groupWithPrevious: true)).ApexId!.Value;
        Assert.Equal(a1, (await service.GetApexesAsync(movieId)).Single(a => a.Id == a2).GroupLeaderId);

        // As at startup with ApexPlayback__LeadInSeconds / __TailSeconds now set to 2 s.
        var config = TestConfig.Of(("ApexPlayback:LeadInSeconds", "2"), ("ApexPlayback:TailSeconds", "2"));
        await new ApexPlaybackSettingsService(factory, config).RecomputeApexGroupsAsync();

        Assert.All(await service.GetApexesAsync(movieId), a => Assert.Null(a.GroupLeaderId));
    }

    [Fact]
    public async Task SceneWallAndPlaylist_TreatGroupedApexesAsOneUnit_IncludingWholeGroupFiltering()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, tagA, tagB, actorA, actorB) = await SeedMovieWithCastAndTagsAsync(factory);
        var sceneService = TestServices.MovieSceneService(factory);
        var apexService = TestServices.MovieApexService(factory);

        var a1 = (await apexService.AddApexAsync(movieId, 100, [tagA], [actorA])).ApexId!.Value;
        var a2 = (await apexService.AddApexAsync(movieId, 106, [tagB], [actorB], groupWithPrevious: true)).ApexId!.Value;
        await apexService.ToggleFavoriteAsync(a2);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await ClipActorSync.RefreshAsync(db, movieId, CancellationToken.None);
        }

        var wall = TestServices.SceneWallQueryService(factory, sceneService, apexService: apexService);

        // Unfiltered: collapses into 1 card with combined range, count, title, actors, tags, and favorite.
        var page = await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, page.TotalCount);
        var card = Assert.Single(page.Cards);
        Assert.Equal(a1, card.ApexId);
        Assert.Equal(2, card.ApexCount);
        Assert.Equal((95d, 111d), (card.StartSeconds, card.EndSeconds));
        Assert.Equal("2 apexes · Aika, Bea — Indoor, Outdoor", card.DisplayTitle);
        Assert.Equal(["Aika", "Bea"], card.Actors);
        Assert.Equal(["Indoor", "Outdoor"], card.Tags.Select(t => t.Name));
        Assert.True(card.IsFavorite);

        // Whole-group filtering: matching tagA returns the whole group; MatchAll across tagA + tagB matches the group.
        var byTagA = await wall.GetApexPageAsync(new SceneWallFilter(ApexTagIds: [tagA]), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, byTagA.TotalCount);
        Assert.Equal(2, Assert.Single(byTagA.Cards).ApexCount);

        var matchAll = await wall.GetApexPageAsync(new SceneWallFilter(ApexTagIds: [tagA, tagB], MatchAllApexTags: true), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, matchAll.TotalCount);
        Assert.Equal(a1, Assert.Single(matchAll.Cards).ApexId);

        // FavoritesOnly matches the group even though only the follower (a2) is favorited.
        var favs = await wall.GetApexPageAsync(new SceneWallFilter(FavoritesOnly: true), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, favs.TotalCount);
        Assert.Equal(a1, Assert.Single(favs.Cards).ApexId);

        // Playlist produces 1 merged clip with combined title and range.
        var playlist = await wall.GetPlaylistAsync(ClipKind.Apex, new SceneWallFilter(), SceneWallSort.ReleaseDate, 0);
        var clip = Assert.Single(playlist);
        Assert.Equal(a1, clip.Id);
        Assert.Equal((95d, 111d), (clip.StartSeconds, clip.EndSeconds));
        Assert.Equal("2 apexes · Aika, Bea — Indoor, Outdoor", clip.DisplayTitle);
    }

    [Fact]
    public async Task SceneWall_CardsCountAndPlaylistAgree_OnTheStoredGrouping()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var sceneService = TestServices.MovieSceneService(factory);
        var apexService = TestServices.MovieApexService(factory);
        var a1 = (await apexService.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await apexService.AddApexAsync(movieId, 300, [])).ApexId!.Value;

        // A stored grouping whose windows no longer overlap (as a changed window leaves it until the next
        // regrouping): every view still goes by it rather than re-checking the overlap itself.
        await using (var db = await factory.CreateDbContextAsync())
        {
            var follower = await db.MovieApexes.SingleAsync(a => a.Id == a2);
            follower.GroupWithPrevious = true;
            follower.GroupLeaderId = a1;
            await db.SaveChangesAsync();
            await ClipActorSync.RefreshAsync(db, movieId, CancellationToken.None);
        }

        var wall = TestServices.SceneWallQueryService(factory, sceneService, apexService: apexService);
        var page = await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, page.TotalCount);
        var card = Assert.Single(page.Cards);
        Assert.Equal((a1, 2), (card.ApexId, card.ApexCount));
        Assert.Equal((95d, 305d), (card.StartSeconds, card.EndSeconds));

        var clip = Assert.Single(await wall.GetPlaylistAsync(ClipKind.Apex, new SceneWallFilter(), SceneWallSort.ReleaseDate, 0));
        Assert.Equal((a1, 95d, 305d), (clip.Id, clip.StartSeconds, clip.EndSeconds));

        var movieApexes = await apexService.GetApexesAsync(movieId);
        var group = Assert.Single(ApexRanges.Group(movieApexes, 600));
        Assert.Equal((95d, 305d), (group.StartSeconds, group.EndSeconds));
    }

    [Fact]
    public async Task SetGroupWithPrevious_OnTheFirstApex_Fails()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);
        var first = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        await service.AddApexAsync(movieId, 106, []);

        var result = await service.SetGroupWithPreviousAsync(first, true);

        Assert.False(result.Success);
        Assert.False((await service.GetApexesAsync(movieId)).Single(a => a.Id == first).GroupWithPrevious);
    }

    [Fact]
    public async Task AddingAnApexAtTheSameTime_CanGroupWithTheExistingOne()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = TestServices.MovieApexService(factory);
        var first = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;

        var second = (await service.AddApexAsync(movieId, 100, [], groupWithPrevious: true)).ApexId!.Value;

        Assert.Equal(first, (await service.GetApexesAsync(movieId)).Single(a => a.Id == second).GroupLeaderId);
    }

    [Fact]
    public async Task SceneWall_ActorAndActorTagFilters_MatchAGroupByAnyMember()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, actorA, actorB) = await SeedMovieWithCastAndTagsAsync(factory);
        var sceneService = TestServices.MovieSceneService(factory);
        var apexService = TestServices.MovieApexService(factory);
        var a1 = (await apexService.AddApexAsync(movieId, 100, [], [actorA])).ApexId!.Value;
        var a2 = (await apexService.AddApexAsync(movieId, 106, [], [actorB], groupWithPrevious: true)).ApexId!.Value;
        int tall;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var tag = new Tag { Name = "Tall", IsActorTag = true };
            db.Tags.Add(tag);
            await db.SaveChangesAsync();
            tall = tag.Id;
            // Only the follower holds Bea, and only it tags her.
            db.ApexActorTags.Add(new ApexActorTag { ApexId = a2, MovieId = movieId, ActorId = actorB, TagId = tall });
            await db.SaveChangesAsync();
            await ClipActorSync.RefreshAsync(db, movieId, CancellationToken.None);
        }
        var wall = TestServices.SceneWallQueryService(factory, sceneService, apexService: apexService);

        foreach (var filter in new[] { new SceneWallFilter(ActorIds: [actorB]), new SceneWallFilter(ActorTagIds: [tall]) })
        {
            var page = await wall.GetApexPageAsync(filter, SceneWallSort.ReleaseDate, 0, 0, 10);
            Assert.Equal(1, page.TotalCount);
            var card = Assert.Single(page.Cards);
            Assert.Equal((a1, 2), (card.ApexId, card.ApexCount));
        }
    }
}
