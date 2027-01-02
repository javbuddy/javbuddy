using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary><c>Mcp__AllowWatchHistory</c> over the real app: what each combination of the two settings offers, that nothing
/// tells what was watched without it, and that the JSON API never does.</summary>
public sealed class McpWatchHistoryEndpointsTests
{
    private sealed class SettingsAppFactory(bool destructive, bool watchHistory) : McpToolsAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Mcp:AllowDestructive", destructive ? "true" : "false");
            builder.UseSetting("Mcp:AllowWatchHistory", watchHistory ? "true" : "false");
            // It brings the clips' actors up to date in the background, so an answer could depend on how far it is. On
            // PostgreSQL a save that deadlocks with it is also run again, which skips ids.
            builder.ConfigureTestServices(services =>
                services.Remove(services.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ClipActorRefreshWorker))));
        }
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static IDbContextFactory<AppDbContext> Db(ApiAppFactory app) => app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EachSetting_AddsItsOwnToolsOnly(bool destructive, bool watchHistory)
    {
        using var app = new SettingsAppFactory(destructive, watchHistory);
        await using var client = await app.ConnectMcpAsync();

        var tools = await client.ListToolsAsync(cancellationToken: CancellationToken.None);

        var expected = McpEndpointsTests.ExpectedTools.AsEnumerable();
        if (destructive) expected = expected.Concat(McpEndpointsTests.ExpectedDestructiveTools);
        if (watchHistory) expected = expected.Concat(McpEndpointsTests.ExpectedWatchHistoryTools);
        McpEndpointsTests.AssertTools(expected.ToDictionary(), tools);
        // The arguments are in the schema with each setting, and name the one they need.
        Assert.Contains("Mcp__AllowWatchHistory=true", tools.Single(t => t.Name == "list_movies").JsonSchema.GetProperty("properties").GetProperty("watched").GetProperty("description").GetString());
        Assert.Contains("Mcp__AllowWatchHistory=true", tools.Single(t => t.Name == "get_library_statistics").JsonSchema.GetProperty("properties").GetProperty("area").GetProperty("description").GetString());

        // A call answers, or is refused, by the setting too.
        foreach (var (tool, argument, value) in new (string, string, object)[] { ("list_movies", "watched", true), ("list_movies", "watched", false), ("get_library_statistics", "area", "WATCHED") })
        {
            var result = await CallAsync(client, tool, new() { [argument] = value });
            Assert.Equal(!watchHistory, result.IsError is true);
            if (!watchHistory) Assert.Contains("Mcp__AllowWatchHistory=true", Text(result));
        }
    }

    /// <summary>The same calls before and after everything was played: with the setting off no answer is another one.</summary>
    [Fact]
    public async Task WithTheSettingOff_NoToolsAnswerChangesWithWhatWasPlayed()
    {
        using var app = new SettingsAppFactory(destructive: true, watchHistory: false);
        var actor = await Db(app).AddAsync(new Actor { FirstName = "Sample", LastName = "Actor" });
        var movies = new List<Movie>();
        foreach (var i in Enumerable.Range(1, 3))
        {
            movies.Add(await Db(app).AddAsync(new Movie
            {
                Code = $"LEAK-{i:D3}",
                Status = MovieStatus.Got,
                LocalFileSizeBytes = i,
                MediaDurationSeconds = 7200,
                MovieActors = { new MovieActor { ActorId = actor.Id } },
                Scenes = { new Scene { StartSeconds = 0, EndSeconds = 60 } },
            }));
        }
        await Db(app).AddAsync(new DeletedMovie { Code = "LEAK-009", NormalizedCode = "LEAK009" });
        await using var client = await app.ConnectMcpAsync();
        List<(string Tool, Dictionary<string, object?> Args)> calls =
        [
            ("search_library", new() { ["query"] = "LEAK" }),
            ("check_codes", new() { ["codes"] = new[] { "LEAK-001", "LEAK-009" } }),
            ("get_movie", new() { ["movieId"] = movies[1].Id }),
            ("get_movie_clips", new() { ["movieId"] = movies[1].Id }),
            ("get_movie_nfo_status", new() { ["movieId"] = movies[1].Id }),
            ("find_clips", new() { ["kind"] = "scene" }),
            ("list_filter_options", new() { ["kind"] = "studio" }),
            ("list_cleanup_queue", []),
            ("list_cleanup_queue", new() { ["order"] = "oldest" }),
            ("list_cleanup_queue", new() { ["actorId"] = actor.Id, ["unreviewedOnly"] = true }),
            ("list_actors", []),
            ("get_actor", new() { ["actorId"] = actor.Id }),
            ("list_tags", []),
            ("list_actor_tags", []),
            ("list_tag_rules", []),
            ("get_deleted_movies", []),
            ("get_download_history", []),
            ("get_queue_status", []),
            ("list_movies", new() { ["watched"] = true }),
            ("list_movies", new() { ["watched"] = false }),
            ("get_watch_history", []),
            .. new[] { "overview", "storage", "library", "actors", "scenes", "watched" }.Select(area => ("get_library_statistics", new Dictionary<string, object?> { ["area"] = area })),
            .. new[] { "added", "code", "size", "bitrate", "status", "release", "runtime", "favorites", "scenes", "highlights", "apexes", "cast" }
                .Select(sort => ("list_movies", new Dictionary<string, object?> { ["sort"] = sort })),
        ];

        var before = await AnswersAsync();
        await Db(app).AddRangeAsync(movies.SelectMany((m, i) => new[]
        {
            new MoviePlayback { MovieId = m.Id, MovieCode = m.Code, MovieSeconds = 7200, StartedAt = DateTime.UtcNow.AddDays(-i), SecondsPlayed = 7000 - i },
            new MoviePlayback { MovieId = m.Id, MovieCode = m.Code, Kind = PlaybackKind.Scene, SceneId = m.Scenes.Single().Id, ClipSeconds = 60, StartedAt = DateTime.UtcNow, SecondsPlayed = 60 },
        }).Append(new MoviePlayback { MovieCode = "LEAK-009", StartedAt = DateTime.UtcNow, SecondsPlayed = 900 }).ToArray());
        var after = await AnswersAsync();

        Assert.Equal(before, after);

        async Task<List<string>> AnswersAsync()
        {
            // The statistics are kept for 5 minutes, and say when they were computed.
            var cache = app.Services.GetRequiredService<LibraryStatisticsCache>();
            await cache.Overview.ResetAsync(CancellationToken.None);
            await cache.Storage.ResetAsync(CancellationToken.None);
            await cache.Library.ResetAsync(CancellationToken.None);
            await cache.Actors.ResetAsync(CancellationToken.None);
            await cache.Scenes.ResetAsync(CancellationToken.None);
            await cache.ResetWatchedAsync(CancellationToken.None);
            var answers = new List<string>();
            foreach (var (tool, args) in calls)
            {
                string answer;
                try
                {
                    answer = string.Join("\n", (await CallAsync(client, tool, args)).Content.OfType<TextContentBlock>().Select(t => t.Text));
                }
                catch (ModelContextProtocol.McpException unknown)
                {
                    // A tool that isn't offered.
                    Assert.Equal("get_watch_history", tool);
                    answer = unknown.Message;
                }
                answers.Add($"{tool} {JsonSerializer.Serialize(args)}: {Regex.Replace(answer, "\"computedAt\":\"[^\"]+\"", "")}");
            }
            return answers;
        }
    }

    /// <summary>The same changes to the same library, once with plays of everything in it and once without: deleting a movie and
    /// adding it again, merging and deleting actors and tags, adding a deleted actor again, and a rescan that imports a movie deleted before. All of these
    /// touch the plays, and no answer tells.</summary>
    [Fact]
    public async Task WithTheSettingOff_NoChangesAnswerTellsWhatWasPlayed()
    {
        var unplayed = await AnswersToChangesAsync(played: false);
        var played = await AnswersToChangesAsync(played: true);

        // One by one, so that a failure shows where the answers differ.
        Assert.Equal(unplayed.Count, played.Count);
        foreach (var (without, with) in unplayed.Zip(played)) Assert.Equal(without, with);
    }

    private static async Task<List<string>> AnswersToChangesAsync(bool played)
    {
        using var library = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(library.AddMovieFolder("WRITE-003"), "WRITE-003.mp4"), "video");
        using var app = new SettingsAppFactory(destructive: true, watchHistory: false);
        app.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        app.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(c =>
            new JavinizerScrapeResult(true, new MovieViewDto { Id = c.Arg<string>(), Title = "Scraped Title", Maker = "Scraped Studio" }, null));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IConnectionSettingsSaveService>().SaveLocalLibraryAsync(new LocalLibrarySettings { RootPaths = library.Path });
        }

        // One at a time, so that both libraries have the same ids.
        var actors = new List<Actor>();
        foreach (var name in new[] { "Kept", "Merged", "Deleted" }) actors.Add(await Db(app).AddAsync(new Actor { FirstName = name, LastName = "Actor" }));
        var tags = new List<Tag>();
        foreach (var name in new[] { "Kept", "Merged", "Ignored", "Deleted" }) tags.Add(await Db(app).AddAsync(new Tag { Name = $"{name} tag" }));
        var movies = new List<Movie>();
        foreach (var code in new[] { "WRITE-001", "WRITE-002" })
        {
            var movie = new Movie
            {
                Code = code,
                Status = MovieStatus.Got,
                LocalFileSizeBytes = 1,
                MediaDurationSeconds = 7200,
                MetaActresses = "Actor Kept, Actor Merged, Actor Deleted",
                Scenes = { new Scene { StartSeconds = 0, EndSeconds = 60 } },
                Highlights = { new MovieHighlight { StartSeconds = 10, EndSeconds = 20 } },
            };
            foreach (var actor in actors) movie.MovieActors.Add(new MovieActor { ActorId = actor.Id });
            foreach (var tag in tags) movie.MovieTags.Add(new MovieTag { TagId = tag.Id });
            movies.Add(await Db(app).AddAsync(movie));
        }
        await Db(app).AddAsync(new DeletedMovie { Code = "WRITE-003", NormalizedCode = "WRITE003" });
        if (played) await PlayEverythingAsync();

        await using var client = await app.ConnectMcpAsync();
        var answers = new List<string>();
        await AskAsync("rescan_movie", new() { ["movieId"] = movies[1].Id });
        await AskAsync("merge_actors", new() { ["sourceActorId"] = actors[1].Id, ["targetActorId"] = actors[0].Id });
        await AskAsync("merge_tags", new() { ["sourceTagIds"] = new[] { tags[1].Id }, ["targetTagId"] = tags[0].Id, ["createReplacementRule"] = true });
        await AskAsync("delete_movie", new() { ["movieId"] = movies[0].Id });
        await AskAsync("get_deleted_movies", []);
        await AskAsync("add_movie", new() { ["code"] = "WRITE-001" });
        await AskAsync("delete_actor", new() { ["actorId"] = actors[2].Id });
        await AskAsync("add_actor", new() { ["firstName"] = "Deleted", ["lastName"] = "Actor" });
        Assert.Contains("1 movie was newly linked.", answers[^1]);
        await AskAsync("ignore_tags", new() { ["tagIds"] = new[] { tags[2].Id } });
        await AskAsync("delete_tag", new() { ["tagId"] = tags[3].Id });
        await AskAsync("list_tag_rules", []);
        foreach (var rule in JsonDocument.Parse(answers[^1][answers[^1].IndexOf('{')..]).RootElement.GetProperty("items").EnumerateArray().ToList())
        {
            await AskAsync("remove_tag_rule", new() { ["kind"] = rule.GetProperty("kind").GetString(), ["ruleId"] = rule.GetProperty("ruleId").GetInt32() });
        }
        Assert.Contains("Removed the rule that replaced Merged tag with Kept tag.", answers[^1]);
        // How far the run already is, is up to chance, so only its result is compared.
        Assert.Equal("Queued Library Rescan.", Text(await CallAsync(client, "run_task", new() { ["slug"] = "library-rescan" })));
        await app.Services.GetRequiredService<ScheduledTaskRunTracker>().WaitUntilIdleAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(60));
        await AskAsync("list_tasks", new() { ["slug"] = "library-rescan" });
        Assert.Contains("1 new movie(s) imported", answers[^1]);
        await AskAsync("list_movies", new() { ["sort"] = "code" });
        await AskAsync("get_movie", new() { ["movieId"] = await IdAsync("WRITE-001") });
        await AskAsync("get_movie", new() { ["movieId"] = await IdAsync("WRITE-003") });
        await AskAsync("get_actor", new() { ["actorId"] = actors[0].Id });
        await AskAsync("list_actors", []);
        await AskAsync("list_tags", []);
        await AskAsync("get_deleted_movies", []);
        foreach (var area in new[] { "overview", "library", "actors", "scenes" }) await AskAsync("get_library_statistics", new() { ["area"] = area });
        await AssertThePlaysWereTouchedAsync();
        return answers;

        async Task AskAsync(string tool, Dictionary<string, object?> args)
        {
            var result = await CallAsync(client, tool, args);
            var answer = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
            Assert.True(result.IsError is not true, answer);
            // When something was done, and how long it took.
            answer = Regex.Replace(answer, "\"[0-9]{4}-[0-9]{2}-[0-9]{2}T[^\"]*\"", "\"(time)\"");
            answer = Regex.Replace(answer, "\"lastDurationSeconds\":[0-9.E-]+", "");
            answers.Add($"{tool}: {answer}");
        }

        async Task<int> IdAsync(string code)
        {
            await using var db = await Db(app).CreateDbContextAsync();
            return await db.Movies.Where(m => m.Code == code).Select(m => m.Id).SingleAsync();
        }

        async Task PlayEverythingAsync()
        {
            var plays = new List<MoviePlayback>();
            foreach (var movie in movies)
            {
                plays.Add(Played(movie.Code, PlaybackKind.Movie, movie.Id));
                plays.Add(Played(movie.Code, PlaybackKind.Scene, movie.Id));
                plays[^1].SceneId = movie.Scenes.Single().Id;
                plays.Add(Played(movie.Code, PlaybackKind.Highlight, movie.Id));
                plays[^1].HighlightId = movie.Highlights.Single().Id;
            }
            // Of the movie deleted before, with what was saved of it.
            foreach (var kind in new[] { PlaybackKind.Movie, PlaybackKind.Scene })
            {
                var play = Played("WRITE-003", kind, movieId: null);
                play.ClipDetailsKept = kind == PlaybackKind.Scene;
                foreach (var actor in actors) play.Actors.Add(new MoviePlaybackActor { ActorId = actor.Id });
                foreach (var tag in tags) play.Tags.Add(new MoviePlaybackTag { TagId = tag.Id });
                plays.Add(play);
            }
            await Db(app).AddRangeAsync(plays);
        }

        static MoviePlayback Played(string code, PlaybackKind kind, int? movieId) => new()
        {
            MovieId = movieId,
            MovieCode = code,
            MovieTitle = "When played",
            MovieSeconds = 7200,
            Kind = kind,
            ClipSeconds = kind == PlaybackKind.Movie ? null : 60,
            StartedAt = DateTime.UtcNow.AddDays(-1),
            SecondsPlayed = kind == PlaybackKind.Movie ? 4000 : 60,
        };

        // Else the comparison would say nothing.
        async Task AssertThePlaysWereTouchedAsync()
        {
            await using var db = await Db(app).CreateDbContextAsync();
            var plays = await db.MoviePlaybacks.Select(p => new { p.MovieCode, Current = p.Movie!.Code }).ToListAsync();
            Assert.Equal(played ? 8 : 0, plays.Count);
            Assert.All(plays, p => Assert.Equal(p.MovieCode, p.Current));
            Assert.Equal(played ? [actors[0].Id] : [], await db.MoviePlaybackActors.Select(a => a.ActorId).Distinct().ToListAsync());
            Assert.Equal(played ? [tags[0].Id] : [], await db.MoviePlaybackTags.Select(t => t.TagId).Distinct().ToListAsync());
        }
    }

    /// <summary>As when appsettings.json is edited while the app runs: the tool is still registered, and refuses.</summary>
    [Fact]
    public async Task SwitchedOffWhileRunning_TheServerRefusesAllThree()
    {
        using var app = new SettingsAppFactory(destructive: false, watchHistory: true);
        await Db(app).AddAsync(new MoviePlayback { MovieCode = "HIST-001", StartedAt = DateTime.UtcNow, SecondsPlayed = 900 });
        await using var client = await app.ConnectMcpAsync();
        (string Tool, Dictionary<string, object?> Args)[] calls =
            [("get_watch_history", []), ("list_movies", new() { ["watched"] = true }), ("get_library_statistics", new() { ["area"] = "watched" })];
        foreach (var (tool, args) in calls) Assert.True((await CallAsync(client, tool, args)).IsError is not true, tool);

        app.Services.GetRequiredService<IConfiguration>()["Mcp:AllowWatchHistory"] = "false";

        foreach (var (tool, args) in calls)
        {
            var refused = await CallAsync(client, tool, args);
            Assert.True(refused.IsError, tool);
            Assert.StartsWith("Not available: What was watched is not available here.", Text(refused));
        }
    }

    [Fact]
    public async Task WithTheSettingOn_TheHistoryComesThroughTheServer()
    {
        using var app = new SettingsAppFactory(destructive: false, watchHistory: true);
        var movie = await Db(app).AddAsync(new Movie { Code = "HIST-001", MetaTitle = "Title" });
        await Db(app).AddRangeAsync(
            new MoviePlayback { MovieId = movie.Id, MovieCode = "HIST-001", StartedAt = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc), SecondsPlayed = 900 },
            new MoviePlayback { MovieCode = "HIST-002", MovieTitle = "Gone", StartedAt = new DateTime(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc), SecondsPlayed = 800 });
        await using var client = await app.ConnectMcpAsync();

        var all = await CallAsync(client, "get_watch_history", []);
        var ofMovie = await CallAsync(client, "get_watch_history", new() { ["movieId"] = movie.Id, ["to"] = "2026-12-02", ["take"] = 1 });

        Assert.Equal("2 of 2 plays (from 0).", Text(all));
        Assert.Equal(["HIST-002", "HIST-001"], Assert.IsType<JsonElement>(all.StructuredContent).GetProperty("items").EnumerateArray().Select(p => p.GetProperty("code").GetString()));
        Assert.Equal("1 of 1 play (from 0).", Text(ofMovie));
    }

    /// <summary>With every setting on, the JSON API is what it is without: no route takes or gives anything about it.</summary>
    [Fact]
    public async Task TheJsonApi_NeverHasIt()
    {
        using var app = new SettingsAppFactory(destructive: true, watchHistory: true);
        using var plain = new ApiAppFactory();
        var movie = await Db(app).AddAsync(new Movie { Code = "REST-001", Status = MovieStatus.Got });
        await Db(app).AddRangeAsync(new Movie { Code = "REST-002" }, new MoviePlayback { MovieId = movie.Id, MovieCode = "REST-001", StartedAt = DateTime.UtcNow, SecondsPlayed = 900 });
        var http = app.CreateApiClient();

        Assert.Equal(await plain.CreateClient().GetStringAsync("/api/v1/openapi.json"), await app.CreateClient().GetStringAsync("/api/v1/openapi.json"));
        var problem = await (await http.GetAsync("/api/v1/statistics/watched")).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal("No statistics area has the name \"watched\". The areas are overview, storage, library, actors, scenes.", problem.GetProperty("detail").GetString());
        // A query parameter no route has is ignored: both movies, with each value.
        foreach (var name in new[] { "watched", "movieOrClipPlayed" })
        {
            foreach (var value in new[] { "true", "false" })
            {
                Assert.Equal(2, (await (await http.GetAsync($"/api/v1/movies?{name}={value}")).JsonAsync()).GetProperty("total").GetInt32());
            }
            // A field no body has is refused.
            foreach (var route in new[] { "/api/v1/movies/query", "/api/v1/nfo/push" })
            {
                var body = new { filter = new Dictionary<string, object> { [name] = true } };
                Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(route, body)).StatusCode);
            }
        }
    }
}
