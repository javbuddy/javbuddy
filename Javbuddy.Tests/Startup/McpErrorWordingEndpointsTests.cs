using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>What the MCP tools' errors say, over the real app with every tool there is: only the tool's own argument names and
/// no REST route, advice that works when it is followed, names as they were sent, and no server path whichever service an
/// error comes from.</summary>
public sealed partial class McpErrorWordingEndpointsTests : IClassFixture<McpAllSettingsAppFactory>
{
    private const int Unknown = 987654;

    private static int sequence;

    private readonly McpAllSettingsAppFactory factory;

    public McpErrorWordingEndpointsTests(McpAllSettingsAppFactory factory)
    {
        this.factory = factory;
        factory.ResetDownloadClients();
        factory.Javinizer.ScrapeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, "No such release.", JavinizerScrapeFailure.NotFound));
    }

    /// <summary>A code no other test uses; the class shares one app and database.</summary>
    private static string NextCode() => $"MCPW-{Interlocked.Increment(ref sequence) + 100}";

    private Task<McpClient> ConnectAsync() => factory.ConnectMcpAsync();

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().AddAsync(entity);
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        return await read(db);
    }

    private static async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> args) =>
        await client.CallToolAsync(tool, args, cancellationToken: CancellationToken.None);

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;

    private static async Task<string> RefusedAsync(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var result = await CallAsync(client, tool, args);
        Assert.True(result.IsError, $"{tool} wasn't refused: {Text(result)}");
        return Text(result);
    }

    private static async Task<JsonElement> WorksAsync(McpClient client, string tool, Dictionary<string, object?> args)
    {
        var result = await CallAsync(client, tool, args);
        Assert.True(result.IsError is not true, $"{tool} {JsonSerializer.Serialize(args)}: {Text(result)}");
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    // ---- every tool, every argument ----

    [GeneratedRegex(@"\b(GET|POST|PUT|PATCH|DELETE) /|/api/|(?<!\w)/[a-z]+(/|\b)")]
    private static partial Regex RestRoute();

    [GeneratedRegex(@"\b[a-z]+[A-Z]\w*")]
    private static partial Regex CamelCaseName();

    // "skip must be …", "query is required.": the word such a sentence starts with is an argument.
    [GeneratedRegex(@"(?:^|[.:] )([a-z]\w*) (?:must|is required|can)\b")]
    private static partial Regex ArgumentInASentence();

    private static object?[] WrongValues(JsonElement schema)
    {
        static string TypeOf(JsonElement s) => s.GetProperty("type") is { ValueKind: JsonValueKind.Array } types
            ? types.EnumerateArray().Select(t => t.GetString()!).First(t => t != "null")
            : s.GetProperty("type").GetString()!;

        if (schema.TryGetProperty("enum", out _)) return ["no such name"];
        return TypeOf(schema) switch
        {
            "string" => ["", " ", "no such thing", "01/05/2024", new string('x', 301)],
            "integer" => [-1, 0, 100_000, Unknown],
            "boolean" => [true, false],
            "array" when TypeOf(schema.GetProperty("items")) == "integer" => [Array.Empty<int>(), new[] { Unknown }, Enumerable.Range(Unknown, 501).ToArray()],
            "array" => [Array.Empty<string>(), new string?[] { null }, Enumerable.Repeat("x", 501).ToArray()],
            var type => throw new InvalidOperationException($"Nothing here for {type}; add some."),
        };
    }

    /// <summary>Calls every tool with each argument left out, wrong and with all the others too, and reads every error. A
    /// shared operation's field the tool doesn't have, a REST route, or a null to send (which a tool takes as left out)
    /// means an entry is missing in <see cref="McpErrorWording"/>.</summary>
    [Fact]
    public async Task NoError_NamesAnArgumentTheToolDoesNotHave_OrARestRoute_OrOffersNull()
    {
        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        await using var client = await ConnectAsync();
        var errors = new HashSet<string>();
        var wrong = new List<string>();

        foreach (var tool in await client.ListToolsAsync(cancellationToken: CancellationToken.None))
        {
            if (!tool.JsonSchema.TryGetProperty("properties", out var properties)) continue;

            var movie = new Movie { Code = NextCode(), Status = MovieStatus.Got, MovieFiles = { new MovieFile { FileName = "a.mp4", IsPrimary = true } } };
            await SeedAsync(movie);
            var actor = await SeedAsync(new Actor { FirstName = NextCode() });
            var tag = await SeedAsync(new Tag { Name = NextCode() });
            var valid = new Dictionary<string, object?>
            {
                ["movieId"] = movie.Id,
                ["movieIds"] = new[] { movie.Id },
                ["fileId"] = movie.MovieFiles.Single().Id,
                ["actorId"] = actor.Id,
                ["tagId"] = tag.Id,
                ["tagIds"] = new[] { tag.Id },
                ["firstName"] = NextCode(),
                ["kind"] = tool.Name switch { "list_filter_options" => "studio", "list_tag_rules" or "remove_tag_rule" => "ignored", _ => "scene" },
                ["area"] = "overview",
                ["status"] = "got",
                ["isFavorite"] = true,
                ["action"] = "snooze",
                ["fields"] = new[] { "title" },
            };
            var required = tool.JsonSchema.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(n => n.GetString()!).ToList() : [];
            Dictionary<string, object?> Required() => required.ToDictionary(n => n, n => valid.GetValueOrDefault(n) ?? WrongValues(properties.GetProperty(n))[^1]);

            List<Dictionary<string, object?>> calls = [Required(), []];
            foreach (var argument in properties.EnumerateObject())
            {
                foreach (var value in WrongValues(argument.Value))
                {
                    calls.Add(new(Required()) { [argument.Name] = value });
                }
            }
            for (var i = 0; i < 2; i++)
            {
                calls.Add(properties.EnumerateObject().ToDictionary(a => a.Name, a => WrongValues(a.Value)[i % WrongValues(a.Value).Length]));
            }

            var own = properties.EnumerateObject().Select(p => p.Name).ToHashSet();
            foreach (var call in calls)
            {
                var result = await CallAsync(client, tool.Name, call);
                if (result.IsError is not true) continue;

                var text = Text(result);
                errors.Add(text);
                // What was sent comes back in some of them, and a conflict ends with the id of what has the name.
                var wording = Regex.Replace(text.Replace("01/05/2024", "…", StringComparison.Ordinal), @"^(Conflict: .*) \((actorId|tagId|albumId) \d+\)$", "$1");
                var list = Regex.Match(wording, @"arguments: ([\w, ]+)\)$") is { Success: true } match ? match.Groups[1].Value.Split(", ") : [];
                if (RestRoute().IsMatch(wording)
                    || Regex.IsMatch(wording, @"\bnull\b|An error occurred")
                    || !list.All(own.Contains)
                    || !CamelCaseName().Matches(wording).All(m => own.Contains(m.Value) || m.Value == "qBittorrent" || IsAValue(m.Value))
                    || !ArgumentInASentence().Matches(wording).All(m => own.Contains(m.Groups[1].Value)))
                {
                    wrong.Add($"{tool.Name}: {text}");
                }
            }

            // The values the schema lists are camelCase too.
            bool IsAValue(string word) => tool.JsonSchema.GetRawText().Contains($"\"{word}\"", StringComparison.Ordinal);
        }

        Assert.Empty(wrong.Distinct());
        Assert.True(errors.Count > 80, $"Only {errors.Count} different errors were seen.");
    }

    [Fact]
    public async Task ArgumentNames_AreOfToolsThatExist_ThatHaveTheArgument_AndNotTheField()
    {
        await using var client = await ConnectAsync();
        var tools = (await client.ListToolsAsync(cancellationToken: CancellationToken.None)).ToDictionary(t => t.Name, t => t.JsonSchema.GetProperty("properties"));

        foreach (var (tool, names) in McpErrorWording.ArgumentNames)
        {
            foreach (var (field, argument) in names)
            {
                Assert.True(tools[tool].TryGetProperty(argument, out _), $"{tool} has no {argument}");
                Assert.False(tools[tool].TryGetProperty(field, out _), $"{tool} has {field}");
            }
        }
    }

    // ---- advice that works ----

    /// <summary>Gets each error that tells the caller what to send instead, sends that to the same tool, and expects it to
    /// work. Every text in <see cref="McpErrorWording"/> must come up.</summary>
    [Fact]
    public async Task WhatAnErrorRecommends_Works()
    {
        var code = NextCode();
        var file = new MovieFile { FileName = $"{code}.mp4", IsPrimary = true };
        var movie = await SeedAsync(new Movie { Code = code, Status = MovieStatus.Got, MetaReleaseDate = new DateTime(2020, 1, 1), MovieFiles = { file } });
        var actor = await SeedAsync(new Actor { FirstName = NextCode(), BirthDate = new DateTime(1990, 1, 1) });
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(code, Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(true, new MovieViewDto { Id = code, Title = "Scraped" }, null));
        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new ReleaseResourceDto { Title = $"{code} 1080p", Indexer = "Nyaa", Seeders = 9, MagnetUrl = "magnet:?xt=urn:btih:mcpword" }], null));
        var torrents = new QBittorrentTorrentsResult(true,
            [new QBittorrentTorrentDto { Hash = "mcpwordhash", Name = $"{code}.mp4", Progress = 1, State = "stalledUP", Size = 100, AddedOn = 1 }]);
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(torrents);
        factory.QBittorrent.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true));
        await using var client = await ConnectAsync();
        var seen = new List<string>();

        async Task<string> WrongAsync(string tool, Dictionary<string, object?> args, string says)
        {
            var text = await RefusedAsync(client, tool, args);
            Assert.Contains(says, text);
            seen.Add(text);
            return text;
        }

        // The release date.
        Dictionary<string, object?> Metadata(string date) => new() { ["movieId"] = movie.Id, ["releaseDate"] = date };
        await WrongAsync("update_movie_metadata", Metadata("01/05/2024"), "releaseDate must be a date, such as \"2024-05-01\"; an empty string clears it.");
        await WorksAsync(client, "update_movie_metadata", Metadata("2024-05-01"));
        Assert.Equal(new DateTime(2024, 5, 1), await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaReleaseDate).SingleAsync()));
        await WorksAsync(client, "update_movie_metadata", Metadata(""));
        Assert.Null(await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.MetaReleaseDate).SingleAsync()));

        // An actor's profile.
        Dictionary<string, object?> Actor(string argument, object? value) => new() { ["actorId"] = actor.Id, [argument] = value };
        await WrongAsync("update_actor", Actor("birthDate", "16-08-1993"), "birthDate must be a date, such as \"1993-08-16\"; an empty string clears it.");
        await WorksAsync(client, "update_actor", Actor("birthDate", "1993-08-16"));
        await WorksAsync(client, "update_actor", Actor("birthDate", ""));
        Assert.Null(await ReadAsync(db => db.Actors.Where(a => a.Id == actor.Id).Select(a => a.BirthDate).SingleAsync()));
        foreach (var argument in new[] { "heightCm", "bustCm", "waistCm", "hipsCm" })
        {
            await WrongAsync("update_actor", Actor(argument, 0), $"{argument} must be a whole number of centimeters from 1 to 300; it can't be cleared here.");
            await WorksAsync(client, "update_actor", Actor(argument, 1));
            await WorksAsync(client, "update_actor", Actor(argument, 300));
        }
        await WrongAsync("update_actor", Actor("cupSize", "Z"), "Cup size must be one of A-K.");
        await WorksAsync(client, "update_actor", Actor("cupSize", "A"));
        await WorksAsync(client, "update_actor", Actor("cupSize", "K"));

        // A version's VR format.
        Dictionary<string, object?> Version(string argument, object? value) => new() { ["movieId"] = movie.Id, ["fileId"] = file.Id, [argument] = value };
        await WrongAsync("set_movie_version", Version("vrType", "cube"), "vrType must be \"flat\" (flat video) or one of: VR180 SBS, ");
        await WorksAsync(client, "set_movie_version", Version("vrType", "flat"));
        foreach (var format in VrFormat.All)
        {
            await WorksAsync(client, "set_movie_version", Version("vrType", format));
        }
        await WrongAsync("set_movie_version", Version("isPrimary", false), "isPrimary can only be true");
        await WorksAsync(client, "set_movie_version", Version("isPrimary", true));

        // Codes, pages and times.
        await WrongAsync("check_codes", new() { ["codes"] = Array.Empty<string>() }, "codes must hold between 1 and 500 codes, each of them text.");
        await WrongAsync("check_codes", new() { ["codes"] = new string?[] { null } }, "codes must hold between 1 and 500 codes, each of them text.");
        await WorksAsync(client, "check_codes", new() { ["codes"] = new[] { code } });
        await WorksAsync(client, "check_codes", new() { ["codes"] = Enumerable.Repeat(code, 500).ToArray() });
        await WrongAsync("add_movie", new() { ["code"] = "hello world" }, "Send one like VLVO-135.");
        await WorksAsync(client, "add_movie", new() { ["code"] = "VLVO-135" });
        await WrongAsync("search_library", new() { ["query"] = " " }, "query is required. (arguments: query)");
        await WorksAsync(client, "search_library", new() { ["query"] = code });
        await WrongAsync("list_movies", new() { ["take"] = 0 }, "take must be between 1 and 100.");
        await WorksAsync(client, "list_movies", new() { ["take"] = 1 });
        await WorksAsync(client, "list_movies", new() { ["take"] = 100 });
        await WrongAsync("get_download_history", new() { ["since"] = "yesterday" }, "e.g. 2024-05-01T12:00:00Z.");
        await WorksAsync(client, "get_download_history", new() { ["since"] = "2024-05-01T12:00:00Z" });

        // A fetch.
        Dictionary<string, object?> Apply(string? fetchId) => new() { ["fetchId"] = fetchId, ["fields"] = new[] { "title" } };
        await WrongAsync("apply_movie_metadata", Apply(" "), "fetchId is required: the one fetch_movie_metadata returned.");
        await WrongAsync("apply_movie_metadata", Apply("0123456789abcdef"), "Fetch again with fetch_movie_metadata.");
        var fetch = await WorksAsync(client, "fetch_movie_metadata", new() { ["movieId"] = movie.Id });
        await WorksAsync(client, "apply_movie_metadata", Apply(fetch.GetProperty("fetchId").GetString()));

        // A release.
        Dictionary<string, object?> Grab(int movieId, string? releaseId) => new() { ["movieId"] = movieId, ["releaseId"] = releaseId };
        await WrongAsync("grab_release", Grab(movie.Id, " "), "releaseId is required: one search_releases returned.");
        await WrongAsync("grab_release", Grab(movie.Id, "0123456789abcdef"), "Search again with search_releases.");
        var search = await WorksAsync(client, "search_releases", new() { ["movieId"] = movie.Id });
        var releaseId = search.GetProperty("releases")[0].GetProperty("releaseId").GetString();
        var other = await SeedAsync(new Movie { Code = NextCode() });
        var othersText = await WrongAsync("grab_release", Grab(other.Id, releaseId), $"It only works with movieId {movie.Id}.");
        Assert.DoesNotContain("again", othersText);
        await WorksAsync(client, "grab_release", Grab(movie.Id, releaseId));
        var used = await WrongAsync("grab_release", Grab(movie.Id, releaseId), "already grabbed. Check get_download_queue");
        Assert.DoesNotContain("again", used);
        var queue = await WorksAsync(client, "get_download_queue", []);
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), i => i.GetProperty("movieId").GetInt32() == movie.Id);

        // A torrent.
        await WrongAsync("take_over_torrent", new() { ["hash"] = "", ["code"] = code }, "hash is required: the torrent's hash, as list_client_torrents lists it.");
        var listed = await WorksAsync(client, "list_client_torrents", []);
        await WorksAsync(client, "take_over_torrent", new() { ["hash"] = listed.GetProperty("items")[0].GetProperty("hash").GetString(), ["code"] = code });

        // An actor by a name several have.
        var shared = NextCode().Replace("-", "", StringComparison.Ordinal);
        var first = await SeedAsync(new Actor { FirstName = $"{shared}a" });
        var second = await SeedAsync(new Actor { FirstName = $"{shared}b" });
        var several = await WrongAsync("list_movies", new() { ["actorName"] = shared }, "Send the right one's id as actorId instead. (arguments: actorName)");
        Assert.Contains($"(id {first.Id})", several);
        await WorksAsync(client, "list_movies", new() { ["actorId"] = first.Id });

        // A tag awaiting review.
        var tag = await SeedAsync(new Tag { Name = NextCode(), NeedsReview = true });
        await WrongAsync("tag_movie", new() { ["movieId"] = movie.Id, ["tagName"] = tag.Name }, "Approve it first (approve_tags)");
        await WorksAsync(client, "approve_tags", new() { ["tagIds"] = new[] { tag.Id } });
        await WorksAsync(client, "tag_movie", new() { ["movieId"] = movie.Id, ["tagName"] = tag.Name });

        // An actor tag's name.
        var actorTag = await SeedAsync(new Tag { Name = NextCode(), IsActorTag = true });
        await WrongAsync("create_tag", new() { ["name"] = actorTag.Name }, $"An actor tag named \"{actorTag.Name}\" already exists. list_actor_tags has it. No other tag can have the same name, so use another one. (tagId {actorTag.Id})");
        await WrongAsync("update_tag", new() { ["tagId"] = tag.Id, ["name"] = actorTag.Name }, $"An actor tag named \"{actorTag.Name}\" already exists. list_actor_tags has it.");
        var actorTags = await WorksAsync(client, "list_actor_tags", new() { ["query"] = actorTag.Name });
        Assert.Equal(actorTag.Id, Assert.Single(actorTags.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
        await WorksAsync(client, "create_tag", new() { ["name"] = NextCode() });

        // An unidentified performer.
        var performer = await SeedAsync(new Actor { FirstName = "Unidentified 1", LastName = code, PlaceholderMovieId = movie.Id });
        await SeedAsync(new MovieActor { MovieId = movie.Id, ActorId = performer.Id });
        await WrongAsync("unlink_actor", new() { ["movieId"] = movie.Id, ["actorId"] = performer.Id }, "use delete_actor (offered only with Mcp__AllowDestructive=true).");
        await WorksAsync(client, "delete_actor", new() { ["actorId"] = performer.Id });
        Assert.False(await ReadAsync(db => db.MovieActors.AnyAsync(a => a.ActorId == performer.Id)));

        // The same person twice.
        var clash = await WrongAsync("add_actor_alias", new() { ["actorId"] = first.Id, ["name"] = second.DisplayName }, "If these are the same person, use merge_actors instead");
        Assert.DoesNotContain("Merge tool", clash);
        Assert.EndsWith($"(actorId {second.Id})", clash);
        await WorksAsync(client, "merge_actors", new() { ["sourceActorId"] = second.Id, ["targetActorId"] = first.Id });

        Assert.All(McpErrorWording.Texts.Values.Concat(McpErrorWording.Endings.Values), text => Assert.Contains(seen, s => s.Contains(text, StringComparison.Ordinal)));
    }

    /// <summary>Everything a grab needs; the release's magnet link is the movie's code.</summary>
    private async Task<(Movie Movie, Func<Task<string?>> SearchAsync)> GivenAReleaseAsync(McpClient client)
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true,
            [new ReleaseResourceDto { Title = $"{movie.Code} 1080p", Indexer = "Nyaa", MagnetUrl = $"magnet:?xt=urn:btih:{movie.Code}" }], null));
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        return (movie, async () => (await WorksAsync(client, "search_releases", new() { ["movieId"] = movie.Id })).GetProperty("releases")[0].GetProperty("releaseId").GetString());
    }

    [Fact]
    public async Task AReleaseBeingGrabbed_IsNotCalledGrabbed_AndItsIdWorksAgainWhenThatGrabFails()
    {
        await using var client = await ConnectAsync();
        var (movie, searchAsync) = await GivenAReleaseAsync(client);
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<OperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.QBittorrent.AddMagnetAsync(movie.Code, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            _ =>
            {
                sending.SetResult();
                return answer.Task;
            },
            _ => Task.FromResult(new OperationResult(true)));
        var grab = new Dictionary<string, object?> { ["movieId"] = movie.Id, ["releaseId"] = await searchAsync() };

        var first = CallAsync(client, "grab_release", grab);
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var meanwhile = await RefusedAsync(client, "grab_release", grab);
        answer.SetResult(new OperationResult(false, "qBittorrent said no"));

        Assert.Equal("Conflict: That release is being grabbed right now. Check get_download_queue for its download; if it isn't there, try again.", meanwhile);
        Assert.Contains("qBittorrent said no", Text(await first));
        Assert.DoesNotContain((await WorksAsync(client, "get_download_queue", [])).GetProperty("items").EnumerateArray(), i => i.GetProperty("movieId").GetInt32() == movie.Id);
        await WorksAsync(client, "grab_release", grab);
        Assert.Equal("Conflict: That release was already grabbed. Check get_download_queue for its download.", await RefusedAsync(client, "grab_release", grab));
    }

    [Fact]
    public async Task AGrabThatBrokeOff_IsNotCalledGrabbed_AndANewSearchGivesAnIdThatWorks()
    {
        await using var client = await ConnectAsync();
        var (movie, searchAsync) = await GivenAReleaseAsync(client);
        factory.QBittorrent.AddMagnetAsync(movie.Code, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            _ => throw new InvalidOperationException("broke off"),
            _ => Task.FromResult(new OperationResult(true)));
        var nothing = new QBittorrentTorrentsResult(true, []);
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(nothing);
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(nothing);
        var grab = new Dictionary<string, object?> { ["movieId"] = movie.Id, ["releaseId"] = await searchAsync() };

        await RefusedAsync(client, "grab_release", grab);
        var again = await RefusedAsync(client, "grab_release", grab);

        Assert.Equal(
            "Conflict: The grab of that release broke off after it began, so it isn't known whether qBittorrent has it. Look for it with get_download_queue and list_client_torrents; if neither has it, search again with search_releases.",
            again);
        await WorksAsync(client, "get_download_queue", []);
        await WorksAsync(client, "list_client_torrents", []);
        await WorksAsync(client, "grab_release", new() { ["movieId"] = movie.Id, ["releaseId"] = await searchAsync() });
    }

    // ---- actor tags ----

    /// <summary>Every argument that takes the ids of movie tags, found by its name. The filters of list_movies and find_clips take
    /// an actor tag too.</summary>
    [Fact]
    public async Task AnActorTag_IsExplained_ByEveryToolThatTakesMovieTags_AndNothingChanges()
    {
        var movie = await SeedAsync(new Movie { Code = NextCode(), Status = MovieStatus.Missing });
        var own = await SeedAsync(new Tag { Name = NextCode() });
        var target = await SeedAsync(new Tag { Name = NextCode() });
        await SeedAsync(new MovieTag { MovieId = movie.Id, TagId = own.Id, IsExplicit = true });
        var glasses = await SeedAsync(new Tag { Name = $"/Glasses {NextCode()}", IsActorTag = true });
        await using var client = await ConnectAsync();
        var valid = new Dictionary<string, object?> { ["movieId"] = movie.Id, ["movieIds"] = new[] { movie.Id }, ["name"] = NextCode(), ["tagId"] = own.Id, ["sourceTagIds"] = new[] { own.Id }, ["targetTagId"] = target.Id };
        var checkedArguments = new List<string>();

        foreach (var tool in await client.ListToolsAsync(cancellationToken: CancellationToken.None))
        {
            if (tool.Name is "list_movies" or "find_clips" || !tool.JsonSchema.TryGetProperty("properties", out var properties)) continue;
            var required = tool.JsonSchema.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(n => n.GetString()!).ToList() : [];
            foreach (var argument in properties.EnumerateObject().Select(p => p.Name).Where(n => Regex.IsMatch(n, "^(tagIds?|[a-z]+TagIds?)$")))
            {
                var args = required.ToDictionary(n => n, n => valid.GetValueOrDefault(n));
                args[argument] = argument.EndsWith('s') ? new[] { own.Id, glasses.Id } : glasses.Id;
                if (tool.Name == "bulk_update_movies") args["status"] = "got";
                checkedArguments.Add($"{tool.Name}.{argument}");

                Assert.Equal(
                    (argument, $"Refused: {glasses.Id} is an actor tag ({glasses.Name}); these tools only change movie tags."),
                    (argument, await RefusedAsync(client, tool.Name, args)));
            }
        }

        Assert.Equal(
            [
                "approve_tags.tagIds", "bulk_update_movies.addTagIds", "bulk_update_movies.removeTagIds", "create_tag.parentTagId", "delete_tag.tagId",
                "ignore_tags.tagIds", "merge_tags.sourceTagIds", "merge_tags.targetTagId", "tag_movie.tagId", "untag_movie.tagId", "update_tag.parentTagId",
                "update_tag.tagId",
            ],
            checkedArguments.Order(StringComparer.Ordinal));
        Assert.Equal(MovieStatus.Missing, await ReadAsync(db => db.Movies.Where(m => m.Id == movie.Id).Select(m => m.Status).SingleAsync()));
        Assert.Equal([own.Id], await ReadAsync(db => db.MovieTags.Where(t => t.MovieId == movie.Id).Select(t => t.TagId).ToListAsync()));
        Assert.Equal(3, await ReadAsync(db => db.Tags.CountAsync(t => t.Id == own.Id || t.Id == target.Id || t.Id == glasses.Id)));
        Assert.Null(await ReadAsync(db => db.Tags.Where(t => t.Id == own.Id).Select(t => t.ParentTagId).SingleAsync()));
    }

    [Fact]
    public async Task ABadReleaseDate_IsNamed_WithTheFormADateTakes()
    {
        await using var client = await ConnectAsync();

        Assert.Contains("releasedTo must be a date in the form yyyy-mm-dd, such as 2024-05-01.", await RefusedAsync(client, "list_movies", new() { ["releasedTo"] = "05/01/2024" }));
        Assert.Contains("releasedFrom must be a date in the form yyyy-mm-dd, such as 2024-05-01.", await RefusedAsync(client, "list_movies", new() { ["releasedFrom"] = "2024-02-30" }));
        Assert.Contains("releasedTo must not be before releasedFrom.", await RefusedAsync(client, "list_movies", new() { ["releasedFrom"] = "2024-05-02", ["releasedTo"] = "2024-05-01" }));
        await WorksAsync(client, "list_movies", new() { ["releasedFrom"] = "2024-05-01", ["releasedTo"] = "2024-05-01" });
    }

    // ---- names as they are ----

    [Fact]
    public async Task Names_AreShownAsSent_AlsoWhenTheyLookLikeAPath_ButOnOneLine()
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        var tag = await SeedAsync(new Tag { Name = $"/Rock/{NextCode()}" });
        var waiting = await SeedAsync(new Tag { Name = $"/New/{NextCode()}", NeedsReview = true });
        var actor = await SeedAsync(new Actor { FirstName = $"/A/{NextCode()}" });
        var other = await SeedAsync(new Actor { FirstName = NextCode() });
        await SeedAsync(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
        await using var client = await ConnectAsync();

        Assert.Contains("No tag is named \"/Rock/Pop\".", await RefusedAsync(client, "tag_movie", new() { ["movieId"] = movie.Id, ["tagName"] = "/Rock/Pop" }));
        Assert.Contains("No tag is named \"/Rock/Pop\".", await RefusedAsync(client, "list_movies", new() { ["tagName"] = "/Rock/Pop" }));
        Assert.Contains("No movie has the studio \"/Rock/Pop\".", await RefusedAsync(client, "list_movies", new() { ["studio"] = "/Rock/Pop" }));
        Assert.Contains("No actor matches \"/A/B\".", await RefusedAsync(client, "get_actor", new() { ["name"] = "/A/B" }));
        Assert.Contains("no movie matching /A/B.", await RefusedAsync(client, "get_movie", new() { ["code"] = "/A/B" }));
        Assert.Contains("the slug \"/a/b\"", await RefusedAsync(client, "run_task", new() { ["slug"] = "/a/b" }));
        Assert.Contains($"The tag \"{waiting.Name}\" is awaiting review.", await RefusedAsync(client, "tag_movie", new() { ["movieId"] = movie.Id, ["tagId"] = waiting.Id }));
        Assert.Contains($"A tag named \"{tag.Name}\" already exists. (tagId {tag.Id})", await RefusedAsync(client, "create_tag", new() { ["name"] = tag.Name }));
        Assert.Contains($"\"{actor.DisplayName}\" is already on this movie.", await RefusedAsync(client, "link_actor", new() { ["movieId"] = movie.Id, ["actorId"] = actor.Id }));
        Assert.Contains($"\"{actor.DisplayName}\" is already the primary name", await RefusedAsync(client, "add_actor_alias", new() { ["actorId"] = other.Id, ["name"] = actor.DisplayName }));

        Assert.Contains("No tag is named \"a b\".", await RefusedAsync(client, "tag_movie", new() { ["movieId"] = movie.Id, ["tagName"] = "a\nb" }));
        Assert.Contains("No actor matches \"a [2Jb\".", await RefusedAsync(client, "get_actor", new() { ["name"] = "a\u001b[2Jb" }));
    }

    // ---- no server path ----

    private const string Folder = "/srv/media library/Secret Folder";

    /// <summary>The services' failures, each naming a server path with spaces in it, as an exception or a service does (in
    /// quotes), and one without.</summary>
    private const string PathError = $"Access to the path '{Folder}/x.mp4' is denied; see /srv/logs/secret.log and \"D:\\Media\\Secret Folder\\x.nfo\"";

    private static void AssertNoPath(string text)
    {
        Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/srv", text);
        Assert.Contains("…", text);
    }

    [Fact]
    public async Task AConnectedServicesError_HasNoServerPath_OverMcpAndRest()
    {
        var movie = await SeedAsync(new Movie { Code = NextCode() });
        var row = await SeedAsync(new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, Hash = "mcppathhash", Status = TorrentDownloadStatus.Error, ErrorMessage = PathError });
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(movie.Code, Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, PathError));
        factory.Prowlarr.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://prowlarr.test");
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            new ProwlarrSearchResult(true, [new ReleaseResourceDto { Title = "x", Indexer = "Nyaa", MagnetUrl = "magnet:?xt=urn:btih:mcppath" }], null));
        factory.QBittorrent.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://qbittorrent.test");
        factory.QBittorrent.AddMagnetAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(false, PathError));
        factory.QBittorrent.DeleteTorrentAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new QBittorrentDeleteResult(false, PathError));
        var failed = new QBittorrentTorrentsResult(false, [], PathError);
        factory.QBittorrent.GetAllTorrentsAsync(Arg.Any<CancellationToken>()).Returns(failed);
        factory.QBittorrent.GetTorrentsAsync(Arg.Any<CancellationToken>()).Returns(failed);
        factory.QBittorrent.GetTorrentsByHashAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(failed);
        await using var client = await ConnectAsync();
        using var rest = factory.CreateClient();
        rest.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        async Task<string> RestAsync(HttpMethod method, string route, object? body = null)
        {
            using var request = new HttpRequestMessage(method, $"/api/v1{route}") { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await rest.SendAsync(request);
            // Read as JSON, since it escapes quotes and "…".
            return string.Join("\n", Strings(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement));
        }

        async Task<string?> ReleaseIdAsync() => (await WorksAsync(client, "search_releases", new() { ["movieId"] = movie.Id })).GetProperty("releases")[0].GetProperty("releaseId").GetString();

        // javinizer-go.
        AssertNoPath(await RefusedAsync(client, "fetch_movie_metadata", new() { ["movieId"] = movie.Id }));
        AssertNoPath(await RestAsync(HttpMethod.Post, $"/movies/{movie.Id}/metadata/javinizer/fetch"));
        // qBittorrent.
        AssertNoPath(await RefusedAsync(client, "grab_release", new() { ["movieId"] = movie.Id, ["releaseId"] = await ReleaseIdAsync() }));
        AssertNoPath(await RestAsync(HttpMethod.Post, $"/movies/{movie.Id}/grab", new { releaseId = await ReleaseIdAsync() }));
        AssertNoPath(await RefusedAsync(client, "list_client_torrents", []));
        AssertNoPath(await RestAsync(HttpMethod.Get, "/torrents"));
        AssertNoPath(await RefusedAsync(client, "take_over_torrent", new() { ["hash"] = "mcppathhash2", ["code"] = movie.Code }));
        AssertNoPath(await RestAsync(HttpMethod.Post, "/torrents/mcppathhash2/takeover", new { code = movie.Code }));
        AssertNoPath(await RefusedAsync(client, "remove_download", new() { ["downloadIds"] = new[] { row.Id } }));
        // Prowlarr.
        factory.Prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(false, null, PathError));
        AssertNoPath(await RefusedAsync(client, "search_releases", new() { ["movieId"] = movie.Id }));
        AssertNoPath(await RestAsync(HttpMethod.Post, $"/movies/{movie.Id}/releases/search"));
        // An error stored with a download.
        AssertNoPath(string.Join("\n", Strings(await WorksAsync(client, "get_download_queue", []))));
        AssertNoPath(await RestAsync(HttpMethod.Get, "/queue"));
    }

    [Fact]
    public async Task ALookupThatFails_ShowsTheCodeAsSent_ButNoServerPath_OverMcpAndRest()
    {
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        // Text that looks like a path is only looked up when it's the code of a movie the library has.
        await SeedAsync(new Movie { Code = "/A/B" });
        factory.Javinizer.ScrapeAsync("/A/B", Arg.Any<CancellationToken>()).Returns(new JavinizerScrapeResult(false, null, PathError));
        await using var client = await ConnectAsync();
        using var rest = factory.CreateClient();
        rest.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);

        var tool = await RefusedAsync(client, "lookup_movie", new() { ["code"] = "/A/B" });
        using var response = await rest.GetAsync("/api/v1/movies/lookup?code=%2FA%2FB");
        var detail = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString()!;

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("r18.dev doesn't know /A/B, and javinizer-go failed: Access to the path '…' is denied; see … and \"…\"", detail);
        Assert.EndsWith(detail, tool);
    }

    private static IEnumerable<string> Strings(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => value.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => value.EnumerateObject().SelectMany(p => Strings(p.Value)),
        _ => [],
    };

    /// <summary>The services whose failures can't be had over the app here, through the shared operations the tools call.</summary>
    [Fact]
    public async Task AFileOrDownloadError_HasNoServerPath_OverMcpAndRest()
    {
        var details = Substitute.For<IMovieDetailQueryService>();
        details.ExistsAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        details.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Movie { Id = 1, Code = "ABP-1" });
        var movies = Substitute.For<IMovieService>();
        movies.DeleteAsync(1, Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(false, PathError));
        movies.UpdateMetadataAsync(default, default!, default, default, default).ReturnsForAnyArgs(new OperationResult(false, PathError));
        movies.UpdateFileAsync(default, default, default!, default).ReturnsForAnyArgs(new OperationResult(false, PathError));
        var rescan = Substitute.For<IMovieRescanService>();
        rescan.RescanAsync(1, Arg.Any<CancellationToken>()).Returns(new MovieRescanResult(false, PathError));
        var actors = Substitute.For<IActorService>();
        actors.ExistsAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        actors.GetByIdAsync(1, Arg.Any<CancellationToken>()).Returns(new Actor { Id = 1 });
        var photos = Substitute.For<IActorPhotoService>();
        var images = Substitute.For<IActorImageCacheService>();
        images.DownloadImageFromUrlAsync(default!, default).ReturnsForAnyArgs(new ActorImageDownloadResult(false, ErrorMessage: PathError));

        ApiError?[] errors =
        [
            (await ApiMovieWriteOperations.DeleteAsync(1, true, movies, details, default)).Error,
            (await ApiMovieWriteOperations.PatchMetadataAsync(new Movie { Id = 1, Code = "ABP-1" }, McpMappers.ToBody(new Dictionary<string, string?> { ["studio"] = "S" }), false, movies, details, default)).Error,
            (await ApiMovieWriteOperations.PatchFileAsync(1, 1, JsonSerializer.SerializeToElement(new { isPrimary = true }), movies, details, default)).Error,
            (await ApiMovieWriteOperations.RescanAsync(1, rescan, details, default)).Error,
            (await ApiActorPhotoOperations.AddPhotoFromUrlAsync(1, "https://pics.example/a.png", null, actors, photos, images, default)).Error,
            (await ApiActorPhotoOperations.SetPortraitAsync(1, "https://pics.example/a.png", null, actors, photos, images, default)).Error,
        ];

        Assert.All(errors, error =>
        {
            AssertNoPath(error!.Message);
            AssertNoPath(Text(McpToolResults.Error(error)));
        });
    }
}
