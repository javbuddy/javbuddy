using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Playback;

/// <summary>What the watch history keeps of a movie or clip that is deleted, and that the most watched actors stay as they were.</summary>
public sealed class PlaybackDetailsTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly Actor one = new() { FirstName = "One" };
    private readonly Actor two = new() { FirstName = "Two" };
    private readonly Actor three = new() { FirstName = "Three" };
    private readonly Tag movieTag = new() { Name = "Night" };
    private readonly Tag clipTag = new() { Name = "Outdoor" };
    private readonly Movie movie = new()
    {
        Code = "KEP-001",
        MetaStudio = "Studio",
        MetaLabel = "Label",
        MetaSeries = "Series",
        MetaDirector = "Director",
        MetaReleaseDate = new DateTime(2019, 5, 1, 0, 0, 0, DateTimeKind.Utc),
        MediaDurationSeconds = 7200,
    };
    private readonly Scene scene = new() { StartSeconds = 0, EndSeconds = 600 };
    private readonly MovieHighlight highlight = new() { StartSeconds = 1000, EndSeconds = 1100 };
    private readonly MovieApex[] apexes = [new() { Seconds = 2000 }, new() { Seconds = 2003 }];

    public void Dispose() => factory.Dispose();

    // The scene is Two's, the highlight everyone's, and the apexes, played as one, Two's and Three's.
    private async Task SeedAsync()
    {
        foreach (var actor in new[] { one, two, three }) movie.MovieActors.Add(new MovieActor { Actor = actor });
        movie.MovieTags.Add(new MovieTag { Tag = movieTag });
        scene.SceneTags.Add(new SceneTag { Tag = clipTag });
        movie.Scenes.Add(scene);
        movie.Highlights.Add(highlight);
        foreach (var apex in apexes) movie.Apexes.Add(apex);
        await factory.AddAsync(movie);
        await factory.AddRangeAsync(
            new SceneActor { SceneId = scene.Id, MovieId = movie.Id, ActorId = two.Id });
        await factory.AddRangeAsync(
            new ApexActor { ApexId = apexes[0].Id, MovieId = movie.Id, ActorId = two.Id },
            new ApexActor { ApexId = apexes[1].Id, MovieId = movie.Id, ActorId = three.Id });
        var group = Played(PlaybackKind.Apex, 10);
        foreach (var apex in apexes) group.Apexes.Add(new MoviePlaybackApex { ApexId = apex.Id });
        var ofScene = Played(PlaybackKind.Scene, 200);
        ofScene.SceneId = scene.Id;
        var ofHighlight = Played(PlaybackKind.Highlight, 50);
        ofHighlight.HighlightId = highlight.Id;
        await factory.AddRangeAsync(Played(PlaybackKind.Movie, 1000), ofScene, ofHighlight, group);
        await using var db = await factory.CreateDbContextAsync();
        await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
    }

    private MoviePlayback Played(PlaybackKind kind, double seconds) => new()
    {
        MovieId = movie.Id,
        MovieCode = movie.Code,
        MovieSeconds = 7200,
        Kind = kind,
        StartedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
        SecondsPlayed = seconds,
        ClipSeconds = kind == PlaybackKind.Movie ? null : 20,
    };

    private async Task<string> ActorTotalsAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
        var stats = (await TestServices.LibraryStatisticsService(factory, StandIns.NoLocalLibrary()).GetWatchedAsync()).Actors;
        return string.Join(", ", stats.ByTime.Select(a => FormattableString.Invariant($"{a.Name} {a.Value:0}/{stats.ByPlays.Single(p => p.Name == a.Name).Value:0}")));
    }

    private const string Totals = "Two 1260/4, Three 1060/3, One 1050/2";

    private async Task<Dictionary<PlaybackKind, (string Actors, string Tags)>> KeptAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var kept = await db.MoviePlaybacks.AsNoTracking().AsSplitQuery()
            .Include(p => p.Actors).ThenInclude(a => a.Actor)
            .Include(p => p.Tags).ThenInclude(t => t.Tag)
            .ToListAsync();
        return kept.ToDictionary(
            p => p.Kind,
            p => (string.Join(" ", p.Actors.Select(a => a.Actor.FirstName).Order()), string.Join(" ", p.Tags.Select(t => t.Tag.Name).Order())));
    }

    [Fact]
    public async Task DeletingAMovie_KeepsWhatItHad_AndItsClipsTheirOwn()
    {
        await SeedAsync();
        var unidentified = new Actor { FirstName = "Unidentified", LastName = movie.Code, PlaceholderMovieId = movie.Id };
        await factory.AddAsync(unidentified);
        await factory.AddAsync(new MovieActor { MovieId = movie.Id, ActorId = unidentified.Id });
        Assert.Equal(Totals, await ActorTotalsAsync());

        Assert.True((await TestServices.MovieService(factory).DeleteAsync(movie.Id)).Success);

        var kept = await KeptAsync();
        Assert.Equal(("One Three Two", "Night"), kept[PlaybackKind.Movie]);
        Assert.Equal(("Two", "Outdoor"), kept[PlaybackKind.Scene]);
        Assert.Equal(("One Three Two", ""), kept[PlaybackKind.Highlight]);
        Assert.Equal(("Three Two", ""), kept[PlaybackKind.Apex]);
        await using var db = await factory.CreateDbContextAsync();
        Assert.All(
            await db.MoviePlaybacks.ToListAsync(),
            p => Assert.Equal((null, "Studio", "Label", "Series", "Director", 2019), (p.MovieId, p.MovieStudio, p.MovieLabel, p.MovieSeries, p.MovieDirector, p.MovieReleaseYear)));
        Assert.Equal(Totals, await ActorTotalsAsync());
    }

    [Fact]
    public async Task AMovieAddedAgain_GoesByItsNewCast_AndDeletedWithoutOne_ByTheOldOne()
    {
        await SeedAsync();
        await TestServices.MovieService(factory).DeleteAsync(movie.Id);
        async Task<int> AddAgainAsync(params MovieActor[] cast)
        {
            var again = new Movie { Code = "KEP-001" };
            foreach (var actor in cast) again.MovieActors.Add(actor);
            await factory.AddAsync(again);
            await using var db = await factory.CreateDbContextAsync();
            await PlaybackHistoryService.ReconnectAsync(db, again);
            return again.Id;
        }

        await TestServices.MovieService(factory).DeleteAsync(await AddAgainAsync());
        Assert.Equal(Totals, await ActorTotalsAsync());

        var id = await AddAgainAsync(new MovieActor { ActorId = one.Id });
        // The movie's 1000 seconds are One's alone; the clips are gone, and stay whose they were.
        const string corrected = "One 1050/2, Two 260/3, Three 60/2";
        Assert.Equal(corrected, await ActorTotalsAsync());
        await TestServices.MovieService(factory).DeleteAsync(id);
        Assert.Equal(corrected, await ActorTotalsAsync());
    }

    [Fact]
    public async Task DeletingClips_KeepsTheirActors_InsteadOfCountingThemForTheWholeCast()
    {
        await SeedAsync();

        await TestServices.MovieHighlightService(factory).DeleteHighlightAsync(highlight.Id);
        Assert.Equal(Totals, await ActorTotalsAsync());
        await TestServices.MovieSceneService(factory).DeleteSceneAsync(scene.Id);
        Assert.Equal(Totals, await ActorTotalsAsync());
        foreach (var apex in apexes)
        {
            Assert.True((await TestServices.MovieApexService(factory).DeleteApexAsync(apex.Id)).Success);
            Assert.Equal(Totals, await ActorTotalsAsync());
        }

        var kept = await KeptAsync();
        Assert.Equal(("Two", "Outdoor"), kept[PlaybackKind.Scene]);
        Assert.Equal(("", ""), kept[PlaybackKind.Movie]);
        await TestServices.MovieService(factory).DeleteAsync(movie.Id);
        Assert.Equal(Totals, await ActorTotalsAsync());
    }

    [Fact]
    public async Task AClipDeletedBeforeItsActorsWereSaved_StaysTheWholeCasts()
    {
        await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Scenes.ExecuteDeleteAsync();
            await db.Movies.ExecuteUpdateAsync(u => u.SetProperty(m => m.ClipActorsStale, true));
        }
        const string everyones = "Two 1260/4, Three 1260/4, One 1250/3";
        Assert.Equal(everyones, await ActorTotalsAsync());

        await TestServices.MovieService(factory).DeleteAsync(movie.Id);

        Assert.Equal(everyones, await ActorTotalsAsync());
    }

    [Fact]
    public async Task MergedActorsAndTags_AreFollowed_AndDeletedOnesDropped()
    {
        await SeedAsync();
        await TestServices.MovieService(factory).DeleteAsync(movie.Id);

        Assert.True((await TestServices.ActorMergeService(factory).MergeAsync(three.Id, two.Id)).Success);
        var tags = TestServices.TagService(factory, StandIns.NfoSync());
        Assert.True((await tags.MergeAsync(clipTag.Id, movieTag.Id)).Success);

        var kept = await KeptAsync();
        Assert.Equal(("One Two", "Night"), kept[PlaybackKind.Movie]);
        Assert.Equal(("Two", "Night"), kept[PlaybackKind.Scene]);
        Assert.Equal("Two 1260/4, One 1050/2", await ActorTotalsAsync());

        await TestServices.ActorService(factory).DeleteAsync(two.Id);
        Assert.True((await tags.DeleteAsync(movieTag.Id)).Success);

        // Not the whole cast's instead: nobody's.
        Assert.Equal(("", ""), (await KeptAsync())[PlaybackKind.Scene]);
        Assert.Equal("One 1050/2", await ActorTotalsAsync());
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1260, await db.MoviePlaybacks.SumAsync(p => p.SecondsPlayed));
    }
}
