using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Playback;

/// <summary><see cref="IPlaybackHistoryService.ListPlaysAsync"/>: what counts as a play, in which order, and whose it
/// is.</summary>
public sealed class PlayListTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => factory.Dispose();

    private PlaybackHistoryService Service() => new(
        factory, new WatchHistorySettingsService(factory, TestConfig.Empty, new WatchHistoryEnabledCache()), new LibraryStatisticsCache(time), time);

    private static DateTime At(int day, int hour = 12, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private static MoviePlayback Played(Movie? movie, DateTime at, double seconds, PlaybackKind kind = PlaybackKind.Movie, string code = "GONE-001") => new()
    {
        MovieId = movie?.Id,
        MovieCode = movie?.Code ?? code,
        MovieTitle = "Title when played",
        MovieSeconds = 7200,
        Kind = kind,
        ClipSeconds = kind == PlaybackKind.Movie ? null : 60,
        StartedAt = at,
        SecondsPlayed = seconds,
    };

    private async Task<PlayPage> ListAsync(PlayFilter? filter = null, int skip = 0, int take = 100) => await Service().ListPlaysAsync(filter ?? new(), skip, take);

    [Fact]
    public async Task List_HasThePlaysOfMoviesAndClips_NewestFirst_WithoutWhatWasTooShort()
    {
        var movie = new Movie { Code = "AAA-001", Title = "Given", MetaTitle = "Current title" };
        await factory.AddAsync(movie);
        await factory.AddRangeAsync(
            Played(movie, At(1), 300), Played(movie, At(2), 299),
            Played(movie, At(3), 30, PlaybackKind.Scene), Played(movie, At(4), 29, PlaybackKind.Highlight),
            Played(movie, At(5), 60, PlaybackKind.Highlight), Played(movie, At(6), 31, PlaybackKind.Apex),
            Played(null, At(7), 4000));

        var page = await ListAsync();

        Assert.Equal(5, page.Total);
        Assert.Equal(
            [
                new("GONE-001", "Title when played", null, PlaybackKind.Movie, At(7), 4000),
                new("AAA-001", "Current title", movie.Id, PlaybackKind.Apex, At(6), 31),
                new("AAA-001", "Current title", movie.Id, PlaybackKind.Highlight, At(5), 60),
                new("AAA-001", "Current title", movie.Id, PlaybackKind.Scene, At(3), 30),
                new("AAA-001", "Current title", movie.Id, PlaybackKind.Movie, At(1), 300),
            ],
            page.Plays);
    }

    [Fact]
    public async Task Pages_HaveEveryPlayOnce_AlsoThoseStartedAtTheSameTime()
    {
        // One at a time, so that their ids go up.
        foreach (var i in Enumerable.Range(1, 7)) await factory.AddAsync(Played(null, At(3), 1000 + i));

        var pages = new List<PlayPage>();
        for (var skip = 0; skip < 9; skip += 3) pages.Add(await ListAsync(skip: skip, take: 3));

        Assert.All(pages, p => Assert.Equal(7, p.Total));
        Assert.Equal([3, 3, 1], pages.Select(p => p.Plays.Count));
        Assert.Equal(Enumerable.Range(1, 7).Reverse().Select(i => 1000.0 + i), pages.SelectMany(p => p.Plays).Select(p => p.Seconds));
        Assert.Equal((7, 0), ((await ListAsync(skip: 50)).Total, (await ListAsync(skip: 50)).Plays.Count));
    }

    /// <summary>The server is two hours ahead: its 3 December starts at 22:00 UTC on the 2nd.</summary>
    [Theory]
    [InlineData("2026-12-03", "2026-12-03", "303,302")]
    [InlineData("2026-12-03", null, "304,303,302")]
    [InlineData(null, "2026-12-02", "301")]
    [InlineData("2026-12-02", "2026-12-04", "304,303,302,301")]
    [InlineData("2027-01-01", null, "")]
    [InlineData("0001-01-01", "9999-12-31", "304,303,302,301")]
    [InlineData("0001-01-02", "9999-12-30", "304,303,302,301")]
    [InlineData("9999-12-31", null, "")]
    [InlineData(null, "0001-01-01", "")]
    public async Task Days_AreTheServers_AndBothIncluded(string? from, string? to, string expected)
    {
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(2), null, null));
        await factory.AddRangeAsync(
            Played(null, At(2, 21, 59), 301), Played(null, At(2, 22), 302), Played(null, At(3, 21, 59), 303), Played(null, At(3, 22), 304));

        var page = await ListAsync(new PlayFilter(Day(from), Day(to)));

        Assert.Equal(expected, string.Join(",", page.Plays.Select(p => p.Seconds)));
        Assert.Equal(page.Plays.Count, page.Total);

        static DateOnly? Day(string? text) => text is null ? null : DateOnly.ParseExact(text, "yyyy-MM-dd");
    }

    /// <summary>A day runs from its first midnight to the next day's, whatever the clocks do in between: each day has the plays
    /// that were on it by the server's clock, and none is missing or in two days.</summary>
    [Theory]
    // Back from 01:00 to 00:00 at 01:00 UTC: the 25th has two midnights, and 25 hours.
    [InlineData("Atlantic/Azores", "2026-10-25", "2026-10-25T00:00Z", "2026-10-26T01:00Z")]
    // Forward from 00:00 to 01:00 at 01:00 UTC: the 29th has no midnight, and 23 hours.
    [InlineData("Atlantic/Azores", "2026-03-29", "2026-03-29T01:00Z", "2026-03-30T00:00Z")]
    // An hour that isn't midnight, each way.
    [InlineData("Europe/Berlin", "2026-10-25", "2026-10-24T22:00Z", "2026-10-25T23:00Z")]
    [InlineData("Europe/Berlin", "2026-03-29", "2026-03-28T23:00Z", "2026-03-29T22:00Z")]
    public async Task ADayOnWhichTheClocksChange_HasAllItsPlays(string zone, string day, string start, string end)
    {
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById(zone));
        var (from, to, date) = (Utc(start), Utc(end), DateOnly.Parse(day, CultureInfo.InvariantCulture));
        await factory.AddRangeAsync(
            Played(null, from.AddMinutes(-1), 301), Played(null, from, 302), Played(null, from.AddMinutes(30), 303),
            Played(null, to.AddMinutes(-1), 304), Played(null, to, 305));

        Assert.Equal([304, 303, 302], await SecondsAsync(new(date, date)));
        Assert.Equal([305, 304, 303, 302], await SecondsAsync(new(From: date)));
        Assert.Equal([304, 303, 302, 301], await SecondsAsync(new(To: date)));
        Assert.Equal([301], await SecondsAsync(new(To: date.AddDays(-1))));
        Assert.Equal([305], await SecondsAsync(new(From: date.AddDays(1))));

        async Task<IEnumerable<double>> SecondsAsync(PlayFilter filter) => (await ListAsync(filter)).Plays.Select(p => p.Seconds);
        static DateTime Utc(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
    }

    /// <summary>The clocks in Havana go back from 01:00 to 00:00 on 1 November 2026, so that month has two midnights to start
    /// at.</summary>
    [Fact]
    public async Task AMonthThatStartsTwice_IsTheWatchedTabsMonth()
    {
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("America/Havana"));
        await factory.AddRangeAsync(
            Played(null, new DateTime(2026, 11, 1, 3, 59, 0, DateTimeKind.Utc), 301), Played(null, new DateTime(2026, 11, 1, 4, 30, 0, DateTimeKind.Utc), 302),
            Played(null, new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc), 303));
        var statistics = TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time);

        var october = await ListAsync(new PlayFilter(To: new DateOnly(2026, 10, 31)));
        var november = await ListAsync(new PlayFilter(new DateOnly(2026, 11, 1)));
        var months = (await statistics.GetWatchedAsync()).PerMonth;

        Assert.Equal([301], october.Plays.Select(p => p.Seconds));
        Assert.Equal([303, 302], november.Plays.Select(p => p.Seconds));
        Assert.Equal((301.0, 605.0), (months.Single(m => m.Month == new DateTime(2026, 10, 1)).Seconds, months.Single(m => m.Month == new DateTime(2026, 11, 1)).Seconds));
        Assert.Equal((1, 2), ((await statistics.GetWatchedMonthAsync(new DateTime(2026, 10, 1))).Plays, (await statistics.GetWatchedMonthAsync(new DateTime(2026, 11, 1))).Plays));
    }

    [Fact]
    public async Task AMonthOfIt_IsTheWatchedTabsMonth()
    {
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("behind", TimeSpan.FromHours(-5), null, null));
        await factory.AddRangeAsync(
            Played(null, At(1, 4, 59), 400), Played(null, At(1, 5), 500), Played(null, At(31, 23), 600),
            Played(null, new DateTime(2027, 1, 1, 4, 59, 0, DateTimeKind.Utc), 700), Played(null, new DateTime(2027, 1, 1, 5, 0, 0, DateTimeKind.Utc), 800));
        var month = await TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time).GetWatchedMonthAsync(new DateTime(2026, 12, 1));

        var page = await ListAsync(new PlayFilter(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)));

        Assert.Equal([700, 600, 500], page.Plays.Select(p => p.Seconds));
        Assert.Equal((month.Plays, month.Seconds), (page.Total, page.Plays.Sum(p => p.Seconds)));
    }

    /// <summary>For each actor the history has as many plays as the statistics count for them, whatever was played: a movie, a
    /// clip with actors of its own, a group of apexes, and movies and clips deleted since.</summary>
    [Fact]
    public async Task AnActorsPlays_AreThoseTheStatisticsCount()
    {
        var actors = Enumerable.Range(1, 4).Select(i => new Actor { FirstName = $"Actor{i}" }).ToArray();
        await factory.AddRangeAsync(actors);
        var movie = new Movie { Code = "ACT-001", MediaDurationSeconds = 7200 };
        foreach (var actor in actors.Take(3)) movie.MovieActors.Add(new MovieActor { ActorId = actor.Id });
        var scene = new Scene { StartSeconds = 0, EndSeconds = 600 };
        movie.Scenes.Add(scene);
        var highlight = new MovieHighlight { StartSeconds = 10, EndSeconds = 70 };
        movie.Highlights.Add(highlight);
        var apexes = new[] { new MovieApex { Seconds = 700 }, new MovieApex { Seconds = 705 } };
        foreach (var apex in apexes) movie.Apexes.Add(apex);
        var other = new Movie { Code = "ACT-002" };
        await factory.AddRangeAsync(movie, other);
        await TestServices.MovieSceneService(factory).SetSceneActorsAsync(scene.Id, [actors[1].Id]);
        await factory.AddRangeAsync(apexes.Select(a => new ApexActor { ApexId = a.Id, MovieId = movie.Id, ActorId = actors[2].Id }).ToArray());
        await using (var db = await factory.CreateDbContextAsync())
        {
            await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
        }
        var ofScene = Played(movie, At(1), 101, PlaybackKind.Scene);
        ofScene.SceneId = scene.Id;
        var ofHighlight = Played(movie, At(2), 102, PlaybackKind.Highlight);
        ofHighlight.HighlightId = highlight.Id;
        var ofGroup = Played(movie, At(3), 103, PlaybackKind.Apex);
        foreach (var apex in apexes) ofGroup.Apexes.Add(new MoviePlaybackApex { ApexId = apex.Id });
        // Deleted after its actors were saved, before that was done, and with nobody in it.
        var deletedScene = Played(movie, At(4), 104, PlaybackKind.Scene);
        deletedScene.ClipDetailsKept = true;
        deletedScene.Actors.Add(new MoviePlaybackActor { ActorId = actors[0].Id });
        var deletedLongAgo = Played(movie, At(5), 105, PlaybackKind.Scene);
        var deletedOfNobody = Played(movie, At(6), 106, PlaybackKind.Scene);
        deletedOfNobody.ClipDetailsKept = true;
        var deletedMovie = Played(null, At(7), 1007);
        deletedMovie.Actors.Add(new MoviePlaybackActor { ActorId = actors[3].Id });
        // Added again since: what the library says goes, not who was saved.
        var addedAgain = Played(movie, At(8), 1008);
        addedAgain.Actors.Add(new MoviePlaybackActor { ActorId = actors[3].Id });
        await factory.AddRangeAsync(ofScene, ofHighlight, ofGroup, deletedScene, deletedLongAgo, deletedOfNobody, deletedMovie, addedAgain, Played(other, At(9), 1009));

        var stats = await TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time).GetWatchedAsync();
        var plays = new Dictionary<int, string>();
        foreach (var actor in actors)
        {
            var page = await ListAsync(new PlayFilter(ActorId: actor.Id));
            plays[actor.Id] = string.Join(",", page.Plays.Select(p => p.Seconds));
            Assert.Equal(page.Plays.Count, page.Total);
            Assert.Equal(stats.Actors.ByPlays.Single(a => a.Id == actor.Id).Value, page.Total);
        }

        // The highlight is within the scene, so the actor of that is the one in it.
        Assert.Equal(["1008,105,104", "1008,105,102,101", "1008,105,103", "1007"], actors.Select(a => plays[a.Id]));
        // Everything has to hold at once.
        Assert.Equal(1008, Assert.Single((await ListAsync(new PlayFilter(From: new DateOnly(2026, 12, 8), MovieId: movie.Id, ActorId: actors[0].Id))).Plays).Seconds);
        Assert.Equal(0, (await ListAsync(new PlayFilter(MovieId: other.Id, ActorId: actors[0].Id))).Total);
        Assert.Equal(7, (await ListAsync(new PlayFilter(MovieId: movie.Id))).Total);
    }

    [Fact]
    public async Task ADeletedMoviesPlays_KeepItsCode_AndAreItsOwnAgainOnceItIsAddedAgain()
    {
        await factory.AddAsync(Played(null, At(1), 400, code: "BACK-001"));
        Assert.Equal(("BACK-001", null), (await OnlyPlayAsync()) is var gone ? (gone.Code, gone.MovieId) : default);

        var again = new Movie { Code = "BACK-001", MetaTitle = "Back" };
        await factory.AddAsync(again);
        await using (var db = await factory.CreateDbContextAsync()) await PlaybackHistoryService.ReconnectAsync(db, again);

        Assert.Equal(("BACK-001", "Back", again.Id), (await OnlyPlayAsync()) is var back ? (back.Code, back.Title, back.MovieId) : default);

        async Task<Play> OnlyPlayAsync() => Assert.Single((await ListAsync()).Plays);
    }

    [Fact]
    public async Task ItGoesOnWhileTheWatchHistoryIsOff()
    {
        await factory.AddAsync(Played(null, At(1), 400));
        var off = new WatchHistorySettingsService(factory, TestConfig.Of(("WatchHistory:Enabled", "false")), new WatchHistoryEnabledCache());

        Assert.Equal(1, (await new PlaybackHistoryService(factory, off, new LibraryStatisticsCache(time), time).ListPlaysAsync(new(), 0, 10)).Total);
    }

    [Fact]
    public async Task TheGridsFilter_CombinesWithTheOthers()
    {
        var movies = new[] { "AAA-001", "AAA-002", "BBB-001", "BBB-002" }.Select((code, i) => new Movie { Code = code, IsFavorite = i % 2 == 0, MetaStudio = code[..3] }).ToArray();
        await factory.AddRangeAsync(movies);
        await factory.AddRangeAsync(Played(movies[0], At(1), 400), Played(movies[0], At(2), 400), Played(movies[1], At(1), 40, PlaybackKind.Scene), Played(movies[2], At(1), 20), Played(null, At(1), 900));
        var grid = TestServices.MovieGridQueryService(factory);

        Assert.Equal("AAA-001,AAA-002", await CodesAsync(new(MovieOrClipPlayed: true)));
        Assert.Equal("BBB-001,BBB-002", await CodesAsync(new(MovieOrClipPlayed: false)));
        Assert.Equal("AAA-001", await CodesAsync(new(MovieOrClipPlayed: true, Features: [MovieFeatureFilterOption.Favorites])));
        Assert.Equal("BBB-002", await CodesAsync(new(MovieOrClipPlayed: false, NonFavoritesOnly: true, Studios: ["BBB"])));

        async Task<string> CodesAsync(MovieGridFilter filter)
        {
            var found = new List<Movie>();
            var total = await grid.CountAsync(filter);
            // A page of one at a time.
            while (found.Count < total) found.AddRange(await grid.GetRangeAsync(filter, new MovieGridSort("code", false, 1), found.Count, 1));
            return string.Join(",", found.Select(m => m.Code));
        }
    }
}
