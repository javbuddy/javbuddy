using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.Services.Scenes;

public class ApexGroupingTests
{
    private static async Task<(int MovieId, int TagA, int TagB, int ActorA, int ActorB)> SeedMovieWithCastAndTagsAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var movie = new Movie { Code = "GRP-001", Title = "Group Test", MediaDurationSeconds = 600, LocalFileSizeBytes = 1024 };
        var tagA = new Tag { Name = "Creampie" };
        var tagB = new Tag { Name = "Squirt" };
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
    public async Task SetGroupWithPrevious_GroupsOverlappingApexes_AndAutoSplitsOnMoveOrDelete()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var service = new MovieApexService(factory);

        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 106, [], groupWithPrevious: true)).ApexId!.Value;
        var a3 = (await service.AddApexAsync(movieId, 112, [], groupWithPrevious: true)).ApexId!.Value;

        var grouped = await service.GetApexesAsync(movieId);
        Assert.Equal([(a1, false, (int?)null), (a2, true, a1), (a3, true, a1)],
            grouped.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));

        // Deleting the leader promotes a2 to leader while keeping a3 grouped with it.
        await service.DeleteApexAsync(a1);
        var afterDelete = await service.GetApexesAsync(movieId);
        Assert.Equal([(a2, false, (int?)null), (a3, true, a2)],
            afterDelete.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));

        // Moving a3 past overlap clears its grouping automatically.
        await service.UpdateApexAsync(a3, 200, []);
        var afterMove = await service.GetApexesAsync(movieId);
        Assert.Equal([(a2, false, (int?)null), (a3, false, (int?)null)],
            afterMove.Select(a => (a.Id, a.GroupWithPrevious, a.GroupLeaderId)));
    }

    [Fact]
    public async Task ShrinkingDefaultPlaybackWindow_SplitsGroupsThatNoLongerOverlap()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, _, _, _, _) = await SeedMovieWithCastAndTagsAsync(factory);
        var config = new ConfigurationBuilder().Build();
        var settings = new ApexPlaybackSettingsService(factory, config);
        var service = new MovieApexService(factory, playbackSettings: settings);

        // Default is 5s/5s: 100 [95,105] and 109 [104,114] overlap.
        var a1 = (await service.AddApexAsync(movieId, 100, [])).ApexId!.Value;
        var a2 = (await service.AddApexAsync(movieId, 109, [], groupWithPrevious: true)).ApexId!.Value;
        Assert.Equal(a1, (await service.GetApexesAsync(movieId))[1].GroupLeaderId);

        // Shrink default to 2s/2s: 100 [98,102] and 109 [107,111] no longer overlap.
        var error = await settings.SaveAsync(new ApexPlaybackSettings { LeadInSeconds = 2, TailSeconds = 2 });
        Assert.Null(error);

        var apexes = await service.GetApexesAsync(movieId);
        Assert.All(apexes, a =>
        {
            Assert.False(a.GroupWithPrevious);
            Assert.Null(a.GroupLeaderId);
        });
    }

    [Fact]
    public async Task SceneWallAndPlaylist_TreatGroupedApexesAsOneUnit_IncludingOptionAFiltering()
    {
        using var factory = new TestDbContextFactory();
        var (movieId, tagA, tagB, actorA, actorB) = await SeedMovieWithCastAndTagsAsync(factory);
        var sceneService = new MovieSceneService(factory);
        var apexService = new MovieApexService(factory);

        var a1 = (await apexService.AddApexAsync(movieId, 100, [tagA], [actorA])).ApexId!.Value;
        var a2 = (await apexService.AddApexAsync(movieId, 106, [tagB], [actorB], groupWithPrevious: true)).ApexId!.Value;
        await apexService.ToggleFavoriteAsync(a2);

        await using (var db = await factory.CreateDbContextAsync())
        {
            await ClipActorSync.RefreshAsync(db, movieId, CancellationToken.None);
        }

        var wall = new SceneWallQueryService(factory, sceneService, apexService: apexService);

        // Unfiltered: collapses into 1 card with combined range, count, title, actors, tags, and favorite.
        var page = await wall.GetApexPageAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0, 0, 10);
        Assert.Equal(1, page.TotalCount);
        var card = Assert.Single(page.Cards);
        Assert.Equal(a1, card.ApexId);
        Assert.Equal(2, card.ApexCount);
        Assert.Equal((95d, 111d), (card.StartSeconds, card.EndSeconds));
        Assert.Equal("2 apexes · Aika, Bea — Creampie, Squirt", card.DisplayTitle);
        Assert.Equal(["Aika", "Bea"], card.Actors);
        Assert.Equal(["Creampie", "Squirt"], card.Tags.Select(t => t.Name));
        Assert.True(card.IsFavorite);

        // Option A filtering: matching tagA returns the whole group; MatchAll across tagA + tagB matches the group.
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
        var playlist = await wall.GetApexPlaylistAsync(new SceneWallFilter(), SceneWallSort.ReleaseDate, 0);
        var clip = Assert.Single(playlist);
        Assert.Equal(a1, clip.Id);
        Assert.Equal((95d, 111d), (clip.StartSeconds, clip.EndSeconds));
        Assert.Equal("2 apexes · Aika, Bea — Creampie, Squirt", clip.DisplayTitle);
    }
}
