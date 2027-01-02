using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Services.Mcp;

/// <summary>The three ways to ask over MCP what was watched (get_watch_history, list_movies' <c>watched</c> and the statistics
/// area <c>watched</c>) over the same data, and the refusals with <c>Mcp:AllowWatchHistory</c> off.</summary>
public sealed class McpWatchHistoryTests : IDisposable
{
    private const string Refused = "Not available: What was watched is not available here. It needs Mcp__AllowWatchHistory=true in Javbuddy's environment and a restart.";
    private const string Off = "Javbuddy's watch history is switched off, so nothing is being recorded now; this goes by what was recorded before.";

    private static readonly IConfiguration Allowed = TestConfig.Of(("Mcp:AllowWatchHistory", "true"));

    private readonly TestDbContextFactory factory = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
    private readonly IWatchHistorySettingsService settings = Substitute.For<IWatchHistorySettingsService>();
    private readonly IMovieDetailQueryService details = Substitute.For<IMovieDetailQueryService>();
    private readonly IActorService actors = Substitute.For<IActorService>();

    public McpWatchHistoryTests()
    {
        settings.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        details.ExistsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => c.Arg<int>() < 900_000);
        actors.ExistsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(c => c.Arg<int>() < 900_000);
    }

    public void Dispose() => factory.Dispose();

    private McpWatchHistoryTools History(IConfiguration? configuration = null, IPlaybackHistoryService? history = null) =>
        new(history ?? new PlaybackHistoryService(factory, settings, new LibraryStatisticsCache(time), time), settings, details, actors, configuration ?? Allowed);

    private McpMovieTools Movies(IConfiguration configuration, IMovieGridQueryService? grid = null) => new(
        Substitute.For<ISearchService>(), Substitute.For<ILibraryCodeStatusService>(), Substitute.For<ILibraryCodeMatcher>(), Substitute.For<IMovieLookupService>(),
        details, grid ?? TestServices.MovieGridQueryService(factory), Substitute.For<IMovieClipService>(), Substitute.For<ISceneWallQueryService>(),
        Substitute.For<INfoSyncService>(), Substitute.For<IMovieCleanupService>(), Substitute.For<ITagService>(), actors, settings, configuration);

    private McpStatisticsTools Statistics(IConfiguration configuration)
    {
        var cache = new LibraryStatisticsCache(time);
        return new(TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time, cache), cache, Substitute.For<IDiskSpaceService>(), settings, configuration);
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.True(result.IsError is not true, Text(result));
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    /// <summary>Every item, by pages of two with the same total.</summary>
    private static async Task<List<JsonElement>> AllAsync(Func<int, int, Task<CallToolResult>> page)
    {
        var items = new List<JsonElement>();
        int total;
        do
        {
            var result = Structured(await page(items.Count, 2));
            total = result.GetProperty("total").GetInt32();
            var found = result.GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(Math.Min(2, total - items.Count), found.Count);
            items.AddRange(found);
        }
        while (items.Count < total);
        return items;
    }

    private static int? MovieId(JsonElement item) => item.GetProperty("movieId").ValueKind == JsonValueKind.Null ? null : item.GetProperty("movieId").GetInt32();

    private static MoviePlayback Played(Movie? movie, int day, double seconds, PlaybackKind kind = PlaybackKind.Movie, string code = "GONE-001") => new()
    {
        MovieId = movie?.Id,
        MovieCode = movie?.Code ?? code,
        MovieTitle = "Kept",
        MovieSeconds = 7200,
        Kind = kind,
        ClipSeconds = kind == PlaybackKind.Movie ? null : 60,
        StartedAt = new DateTime(2026, 12, day, 12, 0, 0, DateTimeKind.Utc),
        SecondsPlayed = seconds,
    };

    [Fact]
    public async Task TheFilter_TheHistory_AndTheStatistics_AgreeOverTheSameData()
    {
        static Movie WithFile(string code) => new() { Code = code, Status = MovieStatus.Got, LocalFileSizeBytes = 1 };
        var (twice, onlyAClip, tooShort, never) = (WithFile("WAT-001"), WithFile("WAT-002"), WithFile("WAT-003"), WithFile("WAT-004"));
        // Its file is gone, or it was never there and it was played from elsewhere.
        var wanted = new Movie { Code = "WAT-005" };
        await factory.AddRangeAsync(twice, onlyAClip, tooShort, never, wanted);
        await factory.AddRangeAsync(
            Played(twice, 1, 1000), Played(twice, 2, 2000), Played(twice, 3, 30, PlaybackKind.Highlight), Played(twice, 3, 10),
            Played(onlyAClip, 4, 60, PlaybackKind.Scene), Played(tooShort, 5, 100), Played(wanted, 6, 600),
            Played(null, 7, 700), Played(null, 8, 50, PlaybackKind.Scene), Played(null, 9, 900, code: "BACK-001"));
        // Deleted once, and added again.
        var back = WithFile("BACK-001");
        await factory.AddAsync(back);
        await using (var db = await factory.CreateDbContextAsync()) await PlaybackHistoryService.ReconnectAsync(db, back);

        var plays = await AllAsync((skip, take) => History().GetWatchHistory(skip: skip, take: take));
        var watched = await AllAsync((skip, take) => Movies(Allowed).ListMovies(watched: true, sort: McpMovieSort.Code, skip: skip, take: take));
        var unwatched = await AllAsync((skip, take) => Movies(Allowed).ListMovies(watched: false, sort: McpMovieSort.Code, skip: skip, take: take));
        var stats = Structured(await Statistics(Allowed).GetLibraryStatistics(McpStatisticsArea.Watched)).GetProperty("watched");

        // The filter finds the movies the history has plays of, and the others.
        Assert.Equal(["BACK-001", "WAT-001", "WAT-002", "WAT-005"], watched.Select(m => m.GetProperty("code").GetString()));
        Assert.Equal(["WAT-003", "WAT-004"], unwatched.Select(m => m.GetProperty("code").GetString()));
        Assert.Equal(plays.Select(MovieId).OfType<int>().Distinct().Order(), watched.Select(m => m.GetProperty("id").GetInt32()).Order());
        // The statistics count the same plays, and time that was too short for one as well.
        static bool IsMovie(JsonElement play) => play.GetProperty("kind").GetString() == "movie";
        Assert.Equal((5, 3), (stats.GetProperty("moviePlays").GetInt32(), stats.GetProperty("clipPlays").GetInt32()));
        Assert.Equal((plays.Count(IsMovie), plays.Count(p => !IsMovie(p))), (stats.GetProperty("moviePlays").GetInt32(), stats.GetProperty("clipPlays").GetInt32()));
        Assert.Equal(
            plays.Where(IsMovie).GroupBy(p => (p.GetProperty("code").GetString(), MovieId(p))).Select(g => (g.Key, g.Count())).Order(),
            stats.GetProperty("topMoviesByPlays").EnumerateArray()
                .Select(m => ((m.GetProperty("code").GetString(), m.GetProperty("id").ValueKind == JsonValueKind.Null ? (int?)null : m.GetProperty("id").GetInt32()), m.GetProperty("plays").GetInt32())).Order());
        Assert.Equal(plays.Sum(p => p.GetProperty("secondsWatched").GetDouble()) + 10 + 100, stats.GetProperty("secondsWatched").GetDouble());
        // As on the page, moviesWatched is about the movies with a file, and a clip isn't the movie. So these two of the four aren't in it.
        Assert.Equal((5, 2), (stats.GetProperty("moviesWithFile").GetInt32(), stats.GetProperty("moviesWatched").GetInt32()));
        Assert.Equal(
            [onlyAClip.Id, wanted.Id],
            watched.Select(m => m.GetProperty("id").GetInt32()).Except(plays.Where(p => IsMovie(p) && MovieId(p) != wanted.Id).Select(MovieId).OfType<int>()).Order());
    }

    [Fact]
    public async Task ThePlaysOfADeletedMovie_ComeWithItsCode_AndNoId()
    {
        await factory.AddAsync(Played(null, 1, 700));

        var result = await History().GetWatchHistory();

        Assert.Equal("1 of 1 play (from 0).", Text(result));
        Assert.Equal(
            """{"items":[{"code":"GONE-001","title":"Kept","movieId":null,"kind":"movie","startedAt":"2026-12-01T12:00:00Z","secondsWatched":700}],"total":1,"skip":0,"take":25}""",
            Structured(result).GetRawText());
    }

    [Fact]
    public async Task TheStatistics_HaveWhatTheWatchedTabShows_WithAtMostTenOfEach()
    {
        var movies = Enumerable.Range(1, 12).Select(i => new Movie { Code = $"TOP-{i:D3}", LocalFileSizeBytes = 1, Scenes = { new Scene { StartSeconds = 60, EndSeconds = 160, Title = $"Scene {i}" } } }).ToArray();
        await factory.AddRangeAsync(movies);
        foreach (var (movie, i) in movies.Select((m, i) => (m, i)))
        {
            var clip = Played(movie, 10, 60, PlaybackKind.Scene);
            clip.SceneId = movie.Scenes.Single().Id;
            await factory.AddRangeAsync(Played(movie, 1 + i, 1000 + i), clip);
        }
        await factory.AddAsync(Played(null, 15, 5000));
        var page = await TestServices.LibraryStatisticsService(factory, Substitute.For<ITestLocalLibrary>(), time).GetWatchedAsync();

        var result = await Statistics(Allowed).GetLibraryStatistics(McpStatisticsArea.Watched);

        var watched = Structured(result).GetProperty("watched");
        Assert.Equal(["area", "computedAt", "watched"], Structured(result).EnumerateObject().Select(p => p.Name));
        Assert.Equal("13 movie plays and 12 clip plays, 5 hours. 12 of 12 movies with a file played, not counting movies with only a clip played.", Text(result));
        Assert.Equal((page.Seconds, page.ClipSeconds), (watched.GetProperty("secondsWatched").GetDouble(), watched.GetProperty("secondsInClips").GetDouble()));
        Assert.Equal("2026-12-01T12:00:00Z", watched.GetProperty("recordedSince").GetString());
        foreach (var list in new[] { "topMoviesByPlays", "topMoviesByTime", "topScenes" }) Assert.Equal(10, watched.GetProperty(list).GetArrayLength());
        foreach (var list in new[] { "topHighlights", "topApexes", "topActorsByPlays", "topActorsByTime" }) Assert.Equal(0, watched.GetProperty(list).GetArrayLength());
        Assert.Equal("""{"id":null,"code":"GONE-001","secondsWatched":5000}""", watched.GetProperty("topMoviesByTime")[0].GetRawText());
        Assert.Equal($$"""{"id":{{movies[11].Id}},"code":"TOP-012","secondsWatched":1071}""", watched.GetProperty("topMoviesByTime")[1].GetRawText());
        Assert.Equal(
            $$"""{"id":{{movies[0].Scenes.Single().Id}},"movieId":{{movies[0].Id}},"code":"TOP-001","title":"Scene 1","startSeconds":60,"plays":1}""",
            watched.GetProperty("topScenes")[0].GetRawText());
    }

    [Fact]
    public async Task TheStatisticsSummary_SaysThatAClipIsNotTheMovie_AlsoForOneMovie()
    {
        var movie = new Movie { Code = "WAT-001", LocalFileSizeBytes = 1 };
        await factory.AddAsync(movie);
        await factory.AddAsync(Played(movie, 1, 60, PlaybackKind.Scene));

        var result = await Statistics(Allowed).GetLibraryStatistics(McpStatisticsArea.Watched);

        Assert.Equal("0 movie plays and 1 clip play, 0 hours. 0 of 1 movie with a file played, not counting movies with only a clip played.", Text(result));
    }

    /// <summary>Refused before anything is read: no service is asked, whatever else is wrong with the call.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task WithTheSettingOff_AllThreeAreRefused_AndNothingIsRead(string? setting)
    {
        // The destructive setting doesn't bring it.
        var configuration = TestConfig.Of(("Mcp:AllowWatchHistory", setting), ("Mcp:AllowDestructive", "true"));
        var grid = Substitute.For<IMovieGridQueryService>();
        var statistics = Substitute.For<ILibraryStatisticsService>();
        var history = Substitute.For<IPlaybackHistoryService>();

        var results = new[]
        {
            await History(configuration, history).GetWatchHistory(),
            await History(configuration, history).GetWatchHistory(from: "yesterday", movieId: 987654, actorId: 987655, take: 0),
            await Movies(configuration, grid).ListMovies(watched: true),
            await Movies(configuration, grid).ListMovies(watched: false, actorName: "Nobody", take: 0),
            await new McpStatisticsTools(statistics, new LibraryStatisticsCache(time), Substitute.For<IDiskSpaceService>(), settings, configuration).GetLibraryStatistics(McpStatisticsArea.Watched),
        };

        Assert.All(results, r =>
        {
            Assert.True(r.IsError);
            Assert.Equal(Refused, Text(r));
            Assert.Null(r.StructuredContent);
            Assert.Single(r.Content);
        });
        Assert.Empty(grid.ReceivedCalls());
        Assert.Empty(statistics.ReceivedCalls());
        Assert.Empty(history.ReceivedCalls());
        Assert.Empty(details.ReceivedCalls());
        Assert.Empty(actors.ReceivedCalls());
        // Not even whether it is being recorded.
        Assert.Empty(settings.ReceivedCalls());
    }

    /// <summary>appsettings.json is read again when it changes, without a restart.</summary>
    [Fact]
    public async Task SwitchedOffWhileRunning_AllThreeCloseAtOnce()
    {
        var movie = new Movie { Code = "RUN-001", LocalFileSizeBytes = 1 };
        await factory.AddAsync(movie);
        await factory.AddAsync(Played(movie, 1, 700));
        var configuration = TestConfig.Of(("Mcp:AllowWatchHistory", "true"));
        var (history, movies, statistics) = (History(configuration), Movies(configuration), Statistics(configuration));

        Assert.All(await AskAsync(), r => Assert.True(r.IsError is not true, Text(r)));
        configuration["Mcp:AllowWatchHistory"] = "false";
        Assert.All(await AskAsync(), r => Assert.Equal((true, Refused), (r.IsError, Text(r))));

        async Task<CallToolResult[]> AskAsync() =>
            [await history.GetWatchHistory(), await movies.ListMovies(watched: true), await statistics.GetLibraryStatistics(McpStatisticsArea.Watched)];
    }

    [Fact]
    public async Task WhileNothingIsRecorded_EachResultSaysSo_AndHasWhatWasRecorded()
    {
        var movie = new Movie { Code = "OFF-001", LocalFileSizeBytes = 1 };
        await factory.AddRangeAsync(movie, new Movie { Code = "OFF-002" }, new Movie { Code = "OFF-003" });
        await factory.AddAsync(Played(movie, 1, 700));
        settings.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(false);

        var history = await History().GetWatchHistory();
        var list = await Movies(Allowed).ListMovies(watched: true);
        var others = await Movies(Allowed).ListMovies(watched: false);
        var statistics = await Statistics(Allowed).GetLibraryStatistics(McpStatisticsArea.Watched);

        foreach (var result in new[] { history, list, others, statistics })
        {
            Assert.EndsWith($" {Off}", Text(result));
            Assert.Equal(Off, Structured(result).GetProperty("watchHistoryNote").GetString());
        }
        Assert.Equal((1, 1, 2, 1), (Structured(history).GetProperty("total").GetInt32(), Structured(list).GetProperty("total").GetInt32(), Structured(others).GetProperty("total").GetInt32(),
            Structured(statistics).GetProperty("watched").GetProperty("moviePlays").GetInt32()));
        // Only what is about the watch history says it.
        Assert.Equal("3 of 3 movies (from 0).", Text(await Movies(Allowed).ListMovies()));
        Assert.False(Structured(await Movies(Allowed).ListMovies()).TryGetProperty("watchHistoryNote", out _));
        Assert.DoesNotContain(Off, Text(await Statistics(Allowed).GetLibraryStatistics(McpStatisticsArea.Overview)));
    }

    [Fact]
    public async Task WrongArguments_AreNamedTogether()
    {
        Assert.Equal(
            "Invalid arguments: from must be a date in the form yyyy-mm-dd, such as 2024-05-01. No movie has the id 987654. No actor has the id 987655. (arguments: from, movieId, actorId)",
            Text(await History().GetWatchHistory(from: "yesterday", movieId: 987654, actorId: 987655)));
        // Nothing else is wrong.
        Assert.Equal("Not found: No movie has the id 987654. No actor has the id 987655.", Text(await History().GetWatchHistory(movieId: 987654, actorId: 987655)));
        Assert.Equal("Invalid arguments: to must not be before from. (arguments: to)", Text(await History().GetWatchHistory(from: "2026-12-02", to: "2026-12-01")));
        Assert.Equal("Invalid arguments: skip must be 0 or more. (arguments: skip)", Text(await History().GetWatchHistory(skip: -1)));
        Assert.Equal("Invalid arguments: take must be between 1 and 100. (arguments: take)", Text(await History().GetWatchHistory(take: 101)));
        // Blank is left out, as for list_movies.
        Assert.Equal("0 of 0 plays (from 0).", Text(await History().GetWatchHistory(from: " ", to: "")));
    }
}
